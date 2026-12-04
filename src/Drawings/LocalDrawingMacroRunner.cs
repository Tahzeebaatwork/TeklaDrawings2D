using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Tekla.Structures.Drawing;
using Tekla.Structures.Model.Operations;
using TSModel = Tekla.Structures.Model;
using TSUI = Tekla.Structures.Model.UI;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// Runs local Paisley macros for WALL / COLUMN / BEAM only.
    /// Walls and columns: PG1 (hardware), PG2 (rebar placing), PG3 (rebar table).
    /// Beams: BM_SET (PG1–3 + fabricator). Never hollowcore / insulation / formliner.
    /// Single-part / assembly / GA sheets use local attribute files via the Drawing API.
    /// </summary>
    public class LocalDrawingMacroRunner
    {
        public const string Pg1Hardware = "SP_M.CU_PG1_11X17.cs";
        public const string Pg2Placing = "SP_M.CU_PG2_11X17.cs";
        public const string Pg3Table = "SP_M.CU_PG3_11X17.cs";
        public const string BeamSet = "SP_M.BM_SET_11x17.cs";
        /// <summary>Open API attribute used for Document Manager sheet -2 (sections/3D).</summary>
        public const string SectionsProps = "SP_M.CU_HARDWARE_PROPS_11X17";
        public const string SectionsDrawingName = "CU SECTIONS 3D";

        private static readonly string[] ForbiddenMacros =
        {
            "SP_M.HC Piece Ticket.cs",
            "SP_M.CU_INS_11x17.cs",
            "SP_M.CU_FORMLINER_11x17 v1.cs",
            "SP_M.CU_SET_11x17.cs",
            "tah.cs",
            "te.cs",
        };

        private readonly TSModel.Model _model;
        private readonly DrawingHandler _handler;
        private readonly string _outputRoot;
        private readonly string _logPath;
        private bool _oneAtATime;

        public LocalDrawingMacroRunner(TSModel.Model model, string outputRoot = null)
        {
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _handler = new DrawingHandler();
            _outputRoot = outputRoot;
            _logPath = string.IsNullOrWhiteSpace(outputRoot)
                ? null
                : Path.Combine(outputRoot, "macros.log");
        }

        public const int MacroBatchSize = 20;

        public void Run()
        {
            RunMacros();
        }

        /// <summary>Local Paisley macros (PG1–3 / BM_SET) then floor GA. No 40-piece cap.</summary>
        /// <summary>1..5 recreates only that sheet (5 = Overflow). Zero runs the full pack. BBS/table is always created last.</summary>
        public int OnlySheet { get; set; }

        public void RunMacros(string markFilter = null, bool smoke = false, bool selectedOnly = false)
        {
            _oneAtATime = smoke || selectedOnly;
            CloseEditor("RunMacros start");
            CopyBundledMacrosToModel();
            LogSessionHeader(selectedOnly ? "selected" : (smoke ? "smoke" : "full"), markFilter);
            int sessionBefore = CountDrawings();
            MacroLog("session drawings before macros=" + sessionBefore);
            var groups = CollectMembers(markFilter, selectedOnly: selectedOnly);
            MacroLog("WALL=" + groups.Walls.Count +
                " COLUMN=" + groups.Columns.Count +
                " BEAM=" + groups.Beams.Count +
                (string.IsNullOrWhiteSpace(markFilter) ? "" : " mark=" + markFilter) +
                (selectedOnly ? " selected=yes" : "") +
                " (precast only; hollowcore/insulation/formliner skipped)");

            if (selectedOnly && groups.Marks.Count == 0)
            {
                MacroLog("FAIL selected: no precast WALL/COLUMN/BEAM in the Tekla selection");
                return;
            }

            if (OnlySheet >= 1 && OnlySheet <= 6)
            {
                var onlyParts = groups.Walls.Concat(groups.Columns).ToList();
                if (onlyParts.Count == 0) onlyParts = groups.Walls;
                string onlyLabel = "only-sheet " + OnlySheet;
                if (OnlySheet == 1) RunMacroInBatches(onlyParts, Pg1Hardware, onlyLabel);
                else if (OnlySheet == 2) RunMacroInBatches(onlyParts, Pg2Placing, onlyLabel);
                else if (OnlySheet == 3) CreateSectionsSheets(onlyParts, onlyLabel);
                else if (OnlySheet == 5) CreateOverflowSheets(onlyParts, onlyLabel);
                else if (OnlySheet == 6) CreateHardwareDetailSheets(onlyParts, onlyLabel);
                else CreateTableSheets(onlyParts, onlyLabel); // sheet 4 = BBS/table always last role
                MacroLog("only-sheet " + OnlySheet + ": drawings " + sessionBefore + " → " + CountDrawings());
                return;
            }

            if (smoke && !selectedOnly)
            {
                var walls = groups.Walls;
                if (walls.Count == 0)
                {
                    MacroLog("FAIL smoke: no WALL matching " + markFilter);
                    return;
                }
                // Booklet per piece plan: Hardware, [Hardware details], Placing, [Sections], BBS last.
                CreateCastUnitBooklets(walls, "smoke ");
                MacroLog("smoke: skipped beams and floor GA");
                MacroLog("session drawings " + sessionBefore + " → " + CountDrawings() + " after smoke macros");
                return;
            }

            var wallsAndColumns = groups.Walls.Concat(groups.Columns).ToList();
            CreateCastUnitBooklets(wallsAndColumns, "");
            RunMacroInBatches(groups.Beams, BeamSet, "beam hardware+placing+table+fabricator");

            if (!selectedOnly)
            {
                var all = wallsAndColumns.Concat(groups.Beams).ToList();
                CreateFloorGa(all);
            }
            else
                MacroLog("selected: skipped floor GA");

            MacroLog("session drawings " + sessionBefore + " → " + CountDrawings() + " after macros");
        }

        /// <summary>
        /// --create-only: creates one wall's raw pages (hardware, placing, BBS) and stops. No cleanup, PDF, macro
        /// copying or saving. Each page is checked before the next one starts, so a failed page cannot shift the
        /// later page numbers. Returns 0 only when every page is right.
        /// </summary>
        public int CreateOnly(string piece)
        {
            int Stop(string why)
            {
                MacroLog("create-only STOP: " + why);
                return 2;
            }

            piece = (piece ?? "").Trim();
            if (piece.Length == 0) return Stop("--mark is required. Nothing was created.");
            if (!_handler.GetConnectionStatus()) return Stop("no connection to Tekla drawings. Nothing was created.");
            // CloseEditor discards whatever is open, so never start over a page someone is editing.
            if (_handler.IsAnyDrawingOpen()) return Stop("a drawing is open in Tekla. Close it first. Nothing was created.");
            try
            {
                if (!Operation.IsNumberingUpToDateAll())
                    return Stop("numbering is not up to date. Do not renumber yet; report this message. Nothing was created.");
            }
            catch (Exception ex)
            {
                return Stop("numbering could not be checked (" + ex.Message + "). Nothing was created.");
            }

            List<ListedSheet> before = ListSheets();
            List<ListedSheet> existing = CreateOnlyRules.SheetsOf(before, piece);
            if (existing.Count > 0)
                return Stop(piece + " already has drawings: " + string.Join(", ", existing.Select(s => s.Mark + " '" + s.Name + "'"))
                    + ". Nothing was created.");

            MemberGroups groups = CollectMembers(piece);
            List<TSModel.Part> walls = groups.Walls
                .Where(p => string.Equals(CivilDrawingSupport.PieceMark(p, null), piece, StringComparison.OrdinalIgnoreCase)).ToList();
            if (walls.Count != 1)
                return Stop("found " + walls.Count + " walls with mark " + piece + ", expected 1. Nothing was created.");
            BookletPlan plan = BookletPlanner.For(_model, walls[0]);
            if (plan == null) return Stop("no page plan for " + piece + ". Nothing was created.");
            MacroLog("create-only plan " + plan.Describe());
            if (!plan.Pages.SequenceEqual(new[] { SheetRole.Hardware, SheetRole.Placing, SheetRole.BbsTable }))
                return Stop("this wall needs a sections or hardware details page, which is not ready yet. Nothing was created.");

            _oneAtATime = true;
            var steps = new Action[]
            {
                () => RunMacroInBatches(walls, Pg1Hardware, "create-only hardware"),
                () => RunMacroInBatches(walls, Pg2Placing, "create-only placing"),
                () => CreateTableSheets(walls, "create-only table")
            };
            for (int page = 1; page <= steps.Length; page++)
            {
                try
                {
                    steps[page - 1]();
                }
                catch (Exception ex)
                {
                    Fail("create-only page " + page, ex);
                    return Stop("page " + page + " failed. Do not run again and do not save the model.");
                }
                List<string> problems = CreateOnlyRules.Check(before, ListSheets(), piece, page);
                foreach (string problem in problems) MacroLog("create-only page " + page + " PROBLEM " + problem);
                if (problems.Count > 0)
                    return Stop("page " + page + " is not right. Do not run again and do not save the model.");
                MacroLog("create-only page " + page + " of " + steps.Length + " OK");
            }
            foreach (ListedSheet sheet in CreateOnlyRules.SheetsOf(ListSheets(), piece))
                MacroLog("create-only created " + sheet.Mark + " '" + sheet.Name + "'");
            MacroLog("create-only RESULT PASS. Cleanup did not run. The model is NOT saved yet.");
            return 0;
        }

        /// <summary>Every listed drawing. Read errors are thrown: a half-read list must not look complete.</summary>
        private List<ListedSheet> ListSheets()
        {
            var list = new List<ListedSheet>();
            DrawingEnumerator en = _handler.GetDrawings();
            while (en.MoveNext())
            {
                Drawing d = en.Current;
                if (d != null) list.Add(new ListedSheet { Mark = d.Mark ?? "", Name = d.Name ?? "" });
            }
            return list;
        }

        /// <summary>PG1–3 / BM_SET only for assemblies whose piece mark is in <paramref name="missingMarks"/>. No floor GA.</summary>
        public void RunMacrosForMissing(HashSet<string> missingMarks)
        {
            if (missingMarks == null || missingMarks.Count == 0)
            {
                MacroLog("no missing marks — skip leftover macros");
                return;
            }
            _oneAtATime = true;
            CloseEditor("leftover start");
            CopyBundledMacrosToModel();
            LogSessionHeader("leftover", null);
            var groups = CollectMembers(null, missingMarks);
            MacroLog("leftover WALL=" + groups.Walls.Count +
                " COLUMN=" + groups.Columns.Count +
                " BEAM=" + groups.Beams.Count +
                " missingMarks=" + missingMarks.Count);
            var wallsAndColumns = groups.Walls.Concat(groups.Columns).ToList();
            CreateCastUnitBooklets(wallsAndColumns, "leftover ");
            RunMacroInBatches(groups.Beams, BeamSet, "leftover beam set");
        }

        /// <summary>
        /// Direct Open API: CastUnitDrawing.Insert with the same SP_M attribute files, then floor GA. No RunMacro.
        /// Returns the sheets this call created, so the caller can extract only those and
        /// never pick up macro-made sheets that share the same piece mark.
        /// </summary>
        public List<Drawing> RunOpenApi(string markFilter = null, bool selectedOnly = false)
        {
            CloseEditor("OpenAPI start");
            int before = CountDrawings();
            MacroLog("OpenAPI drawings before insert=" + before);
            var groups = CollectMembers(markFilter, selectedOnly: selectedOnly);
            MacroLog("OpenAPI WALL=" + groups.Walls.Count +
                " COLUMN=" + groups.Columns.Count +
                " BEAM=" + groups.Beams.Count +
                (string.IsNullOrWhiteSpace(markFilter) ? "" : " mark=" + markFilter) +
                (selectedOnly ? " selected=yes" : "") +
                " (precast only; hollowcore/insulation/formliner skipped)");

            var created = new List<Drawing>();
            // Macro sheets already occupy W10-67 - 1/2/3/4. Allow parallel Open API sheets
            // (next free sheet numbers) without deleting the macro set.
            string previousCloningCheck = AllowDuplicateSheets();
            try
            {
                var wallsAndColumns = groups.Walls.Concat(groups.Columns).ToList();
                // Sheet sequence follows each piece's booklet plan (3, 4 or 5 pages), BBS last.
                var plans = PlanBooklets(wallsAndColumns);
                foreach (var group in wallsAndColumns.GroupBy(p => PlanKey(plans, p)))
                {
                    var attrs = new List<string>();
                    var names = new List<string>();
                    BookletPlan sample = PlanOf(plans, group.First());
                    foreach (SheetRole role in sample.Pages)
                    {
                        attrs.Add(AttributesForRole(role));
                        names.Add(NameForRole(role));
                    }
                    MacroLog("OpenAPI booklet group " + group.Key + " n=" + group.Count()
                        + " sheets=" + string.Join(",", sample.Pages));
                    InsertCastUnitOpenApi(group.ToList(), attrs.ToArray(), created, names.ToArray());
                }
                BookletPlanner.WriteSidecar(_outputRoot);
                InsertCastUnitOpenApi(groups.Beams, AttributesForMacro(BeamSet), created);

                bool singlePiece = !string.IsNullOrWhiteSpace(markFilter);
                if (!selectedOnly && !singlePiece)
                {
                    var all = wallsAndColumns.Concat(groups.Beams).ToList();
                    CreateFloorGa(all);
                }
                else
                    MacroLog("OpenAPI: skipped floor GA (" + (singlePiece ? "mark=" + markFilter : "selected") + ")");
            }
            finally
            {
                RestoreCloningCheck(previousCloningCheck);
            }

            int after = CountDrawings();
            MacroLog("OpenAPI drawings " + before + " → " + after +
                " (delta=" + (after - before) + ", tracked sheets=" + created.Count + ")");
            return created;
        }

        public MemberGroups CollectMembers(string markFilter = null, HashSet<string> onlyMarks = null, bool selectedOnly = false)
        {
            var g = new MemberGroups();
            var seenAsm = new HashSet<int>();
            try
            {
                if (selectedOnly)
                {
                    CollectFromTeklaSelection(g, seenAsm, markFilter, onlyMarks);
                    MacroLog("selected assemblies=" + seenAsm.Count + " marks=" + string.Join(",", g.Marks.OrderBy(m => m)));
                    return g;
                }

                var en = _model.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(TSModel.Assembly) });
                while (en != null && en.MoveNext())
                    TryAddMember(en.Current as TSModel.Assembly, g, seenAsm, markFilter, onlyMarks);
            }
            catch (Exception ex)
            {
                Fail("collect members", ex);
            }
            return g;
        }

        private void CollectFromTeklaSelection(MemberGroups g, HashSet<int> seenAsm, string markFilter, HashSet<string> onlyMarks)
        {
            var selector = new TSUI.ModelObjectSelector();
            var selected = selector.GetSelectedObjects();
            int n = 0;
            while (selected != null && selected.MoveNext())
            {
                n++;
                var asm = selected.Current as TSModel.Assembly;
                if (asm == null)
                {
                    var part = selected.Current as TSModel.Part;
                    if (part == null) continue;
                    try { asm = part.GetAssembly(); } catch { continue; }
                }
                TryAddMember(asm, g, seenAsm, markFilter, onlyMarks);
            }
            MacroLog("Tekla selection objects=" + n);
        }

        private void TryAddMember(TSModel.Assembly asm, MemberGroups g, HashSet<int> seenAsm, string markFilter, HashSet<string> onlyMarks)
        {
            if (asm == null) return;
            int aid = 0;
            try { aid = asm.Identifier.ID; } catch { }
            if (aid != 0 && !seenAsm.Add(aid)) return;
            if (!CivilDrawingSupport.IsPrecastAssembly(asm)) return;
            TSModel.Part main;
            try { main = asm.GetMainPart() as TSModel.Part; }
            catch { return; }
            if (main == null) return;
            if (CivilDrawingSupport.IsExcludedPrecast(main)) return;
            string piece = CivilDrawingSupport.PieceMark(main, null);
            if (!CivilDrawingSupport.MarksMatch(piece, markFilter)) return;
            if (onlyMarks != null && onlyMarks.Count > 0 && !ContainsMark(onlyMarks, piece)) return;
            string kind = CivilDrawingSupport.MemberKind(main);
            if (kind == "WALL") g.Walls.Add(main);
            else if (kind == "COLUMN") g.Columns.Add(main);
            else if (kind == "BEAM") g.Beams.Add(main);
            else return;
            g.Marks.Add(piece);
        }

        private static bool ContainsMark(HashSet<string> set, string piece)
        {
            if (set == null || string.IsNullOrWhiteSpace(piece)) return false;
            if (set.Contains(piece)) return true;
            string a = CivilDrawingSupport.StripMark(piece);
            foreach (var m in set)
            {
                if (a.Equals(CivilDrawingSupport.StripMark(m), StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void RunMacroInBatches(List<TSModel.Part> parts, string macroFile, string label)
        {
            if (parts == null || parts.Count == 0)
            {
                MacroLog("skip " + label + " — no parts");
                return;
            }

            // Pre-flight 3D solid geometry validation: guard against solkExtremaInGlobal fatal kernel aborts
            var validParts = new List<TSModel.Part>();
            foreach (var part in parts)
            {
                if (part == null) continue;
                string mark = CivilDrawingSupport.PieceMark(part, null);
                if (!CivilDrawingSupport.ValidatePartGeometry(part, out string reason))
                {
                    MacroLog($"[GeometryGuard] SKIP corrupt part mark={mark} id={part.Identifier.ID}: {reason}");
                    Fail($"{label} corrupt geometry ({mark})", new InvalidOperationException(reason));
                    continue;
                }
                validParts.Add(part);
            }

            if (validParts.Count == 0)
            {
                MacroLog("skip " + label + " — all parts failed 3D geometry validation");
                return;
            }

            int size = _oneAtATime ? 1 : MacroBatchSize;
            int batches = (validParts.Count + size - 1) / size;
            using (StageTimer.Start(MacroStage(macroFile), 0))
            using (StageTimer.Beat macroBeat = StageTimer.Begin(MacroStage(macroFile), validParts.Count))
            for (int i = 0; i < validParts.Count; i += size)
            {
                macroBeat.Item(Math.Min(i + size, validParts.Count), validParts.Count);
                var slice = validParts.Skip(i).Take(size).ToList();
                int batch = (i / size) + 1;
                MacroLog(label + " batch " + batch + "/" + batches + " n=" + slice.Count);
                RunMacroOnSelection(slice, macroFile, label + " batch " + batch);
                CloseEditor("between batches");
            }
        }

        private static string MacroStage(string macroFile)
        {
            if (string.Equals(macroFile, Pg1Hardware, StringComparison.OrdinalIgnoreCase)) return "macro-PG1";
            if (string.Equals(macroFile, Pg2Placing, StringComparison.OrdinalIgnoreCase)) return "macro-PG2";
            if (string.Equals(macroFile, Pg3Table, StringComparison.OrdinalIgnoreCase)) return "macro-PG3";
            if (string.Equals(macroFile, BeamSet, StringComparison.OrdinalIgnoreCase)) return "macro-BM_SET";
            return "macro";
        }

        private void RunMacroOnSelection(List<TSModel.Part> parts, string macroFile, string label)
        {
            if (parts == null || parts.Count == 0)
            {
                MacroLog("skip " + label + " — no parts");
                return;
            }
            if (ForbiddenMacros.Any(f => string.Equals(f, macroFile, StringComparison.OrdinalIgnoreCase)))
            {
                MacroLog("refused forbidden macro " + macroFile);
                return;
            }

            string marks = string.Join(",", parts.Select(p => CivilDrawingSupport.PieceMark(p, null)).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct());
            CloseEditor("before " + label);
            if (!SelectParts(parts))
            {
                var miss = new InvalidOperationException("could not select " + parts.Count + " parts for " + label + " marks=" + marks);
                Fail(label + " select", miss);
                return;
            }

            int before = CountDrawings();
            MacroLog("RunMacro " + macroFile + " (" + label + ", n=" + parts.Count + ", marks=" + marks + ", drawingsBefore=" + before + ")");
            bool started = TryRunMacro(macroFile);
            if (!started)
            {
                var fail = new InvalidOperationException(
                    "RunMacro could not start " + macroFile + " — blank-template Insert fallback disabled. marks=" + marks);
                Fail(label + " RunMacro start", fail);
                return;
            }

            int after = WaitUntilDrawingsIncrease(before, macroFile);
            CloseEditor("after " + macroFile);
            after = CountDrawings();
            MacroLog("drawings " + before + " → " + after + " after " + macroFile + " fallbackInsert=no");
            if (after <= before)
            {
                var fail = new InvalidOperationException(
                    "RunMacro started but 0 new sheets for " + macroFile +
                    " (AKIT template likely loaded; CreateCastUnitDrawing did not commit). marks=" + marks);
                Fail(label + " 0 new sheets", fail);
            }
        }

        private static string[] AttributesForMacro(string macroFile)
        {
            if (string.Equals(macroFile, Pg1Hardware, StringComparison.OrdinalIgnoreCase))
                return new[] { "SP_M.CU_HARDWARE_PROPS_11X17" };
            if (string.Equals(macroFile, Pg2Placing, StringComparison.OrdinalIgnoreCase))
                return new[] { "SP_M.CU_REINFORCING_PLACING_PROPS_11X17" };
            if (string.Equals(macroFile, Pg3Table, StringComparison.OrdinalIgnoreCase))
                return new[] { "SP_M.CU_REINFORCING_TABLE_PROPS_11X17" };
            if (string.Equals(macroFile, BeamSet, StringComparison.OrdinalIgnoreCase))
                return new[]
                {
                    "SP_M.CU_HARDWARE_PROPS_11X17",
                    "SP_M.CU_REINFORCING_PLACING_PROPS_11X17",
                    "SP_M.CU_REINFORCING_TABLE_PROPS_11X17",
                    "SP_M_Beam_PG4_11x17",
                };
            return new string[0];
        }

        private static int StartSheetForMacro(string macroFile)
        {
            // PG macros: 1 hardware, 2 placing, 3 table. Sections Open API uses next free (≥4).
            if (string.Equals(macroFile, Pg2Placing, StringComparison.OrdinalIgnoreCase)) return 2;
            if (string.Equals(macroFile, Pg3Table, StringComparison.OrdinalIgnoreCase)) return 3;
            return 1;
        }

        /// <summary>
        /// Creates each piece's booklet in engineer page order. Sheet numbers follow creation order:
        /// Hardware (-1), [Hardware details], Placing, [Sections], BBS table (last).
        /// </summary>
        private void CreateCastUnitBooklets(List<TSModel.Part> parts, string labelPrefix)
        {
            if (parts == null || parts.Count == 0)
            {
                MacroLog("skip " + labelPrefix + "cast-unit booklets — no parts");
                return;
            }
            var plans = PlanBooklets(parts);
            var detailParts = parts.Where(p => PlanOf(plans, p).HardwareDetailPage).ToList();
            var sectionParts = parts.Where(p => !PlanOf(plans, p).RebarCombined).ToList();
            MacroLog(labelPrefix + "booklets: n=" + parts.Count
                + " hardwareDetailPages=" + detailParts.Count
                + " sectionsPages=" + sectionParts.Count
                + " combinedRebar(3-page style)=" + (parts.Count - sectionParts.Count));
            RunMacroInBatches(parts, Pg1Hardware, labelPrefix + "hardware CU");
            CreateHardwareDetailSheets(detailParts, labelPrefix + "hardware details CU");
            RunMacroInBatches(parts, Pg2Placing, labelPrefix + "rebar placing CU");
            CreateSectionsSheets(sectionParts, labelPrefix + "sections CU");
            CreateTableSheets(parts, labelPrefix + "rebar table CU"); // BBS last
            BookletPlanner.WriteSidecar(_outputRoot);
        }

        private Dictionary<int, BookletPlan> PlanBooklets(List<TSModel.Part> parts)
        {
            var plans = new Dictionary<int, BookletPlan>();
            foreach (var part in parts ?? new List<TSModel.Part>())
            {
                if (part == null) continue;
                int id = 0;
                try { id = part.Identifier.ID; } catch { }
                if (plans.ContainsKey(id)) continue;
                BookletPlan plan = null;
                try { plan = BookletPlanner.For(_model, part); }
                catch (Exception ex) { Fail("booklet plan", ex); }
                if (plan == null) plan = BookletPlanner.Classify(null);
                plans[id] = plan;
                MacroLog("booklet " + plan.Describe());
            }
            return plans;
        }

        private static BookletPlan PlanOf(Dictionary<int, BookletPlan> plans, TSModel.Part part)
        {
            int id = 0;
            try { id = part.Identifier.ID; } catch { }
            return plans != null && plans.TryGetValue(id, out var p) && p != null ? p : BookletPlanner.Classify(null);
        }

        private static string PlanKey(Dictionary<int, BookletPlan> plans, TSModel.Part part)
        {
            return string.Join("/", PlanOf(plans, part).Pages);
        }

        private static string AttributesForRole(SheetRole role)
        {
            switch (role)
            {
                case SheetRole.Hardware: return AttributesForMacro(Pg1Hardware)[0];
                case SheetRole.Placing: return AttributesForMacro(Pg2Placing)[0];
                case SheetRole.BbsTable: return TableProps;
                // Details and sections both start from hardware props (3D + section views); post-processing trims them.
                default: return SectionsProps;
            }
        }

        private static string NameForRole(SheetRole role)
        {
            switch (role)
            {
                case SheetRole.Hardware: return "CU HARDWARE";
                case SheetRole.HardwareDetail: return SheetRoleMap.HardwareDetailDrawingName;
                case SheetRole.Placing: return "REINFORCING PLACING";
                case SheetRole.Sections: return SectionsDrawingName;
                case SheetRole.BbsTable: return TableDrawingName;
                default: return null;
            }
        }

        private bool PieceHasHardwareDetailSheet(TSModel.Part part)
        {
            string piece = CivilDrawingSupport.PieceMark(part, null);
            if (string.IsNullOrWhiteSpace(piece)) return false;
            try
            {
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    var d = en.Current as Drawing;
                    if (d == null) continue;
                    string mark = "";
                    string name = "";
                    try { mark = d.Mark ?? ""; } catch { }
                    try { name = d.Name ?? ""; } catch { }
                    if (!CivilDrawingSupport.MarksMatch(CivilDrawingSupport.StripMark(mark), piece)
                        && !CivilDrawingSupport.MarksMatch(piece, CivilDrawingSupport.StripMark(mark)))
                        continue;
                    if (name.IndexOf(SheetRoleMap.HardwareDetailDrawingName, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch (Exception ex)
            {
                MacroLog("hardware details lookup: " + ex.Message);
            }
            return false;
        }

        /// <summary>
        /// Hardware details sheet (W10-47 page 2): 3D, hardware sections, details, plan. Created right after
        /// PG1 so it takes the next sheet number before the placing sheet.
        /// </summary>
        private void CreateHardwareDetailSheets(List<TSModel.Part> parts, string label)
        {
            if (parts == null || parts.Count == 0) return;
            var pending = new List<TSModel.Part>();
            foreach (var part in parts)
            {
                if (part == null) continue;
                if (PieceHasHardwareDetailSheet(part))
                    MacroLog(label + ": reuse existing hardware details sheet for " + CivilDrawingSupport.PieceMark(part, null));
                else
                    pending.Add(part);
            }
            if (pending.Count == 0) return;
            CloseEditor("before hardware details OpenAPI insert");
            int before = CountDrawings();
            MacroLog(label + ": Open API hardware details sheet (props=" + SectionsProps + ")");
            var created = new List<Drawing>();
            string previousCloningCheck = AllowDuplicateSheets();
            try
            {
                InsertCastUnitOpenApi(pending, new[] { SectionsProps }, created,
                    new[] { SheetRoleMap.HardwareDetailDrawingName });
            }
            catch (Exception ex)
            {
                Fail(label + " InsertCastUnitOpenApi", ex);
            }
            finally
            {
                RestoreCloningCheck(previousCloningCheck);
            }
            int after = CountDrawings();
            MacroLog(label + ": drawings " + before + " → " + after + " created=" + created.Count);
        }

        /// <summary>
        /// Create Document Manager Sections sheet (typically -4) after PG1–3 so Tekla UI has 4 base sheets.
        /// Uses hardware props for 3D/section views, then renames to <see cref="SectionsDrawingName"/>.
        /// </summary>
        private bool PieceHasSectionsSheet(TSModel.Part part)
        {
            string piece = CivilDrawingSupport.PieceMark(part, null);
            if (string.IsNullOrWhiteSpace(piece)) return false;
            try
            {
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    var d = en.Current as Drawing;
                    if (d == null) continue;
                    string mark = "";
                    string name = "";
                    try { mark = d.Mark ?? ""; } catch { }
                    try { name = d.Name ?? ""; } catch { }
                    if (!CivilDrawingSupport.MarksMatch(CivilDrawingSupport.StripMark(mark), piece)
                        && !CivilDrawingSupport.MarksMatch(piece, CivilDrawingSupport.StripMark(mark)))
                        continue;
                    if (name.IndexOf("SECTIONS 3D", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (SheetRoleMap.Resolve(mark, name) == SheetRole.Sections)
                        return true;
                }
            }
            catch (Exception ex)
            {
                MacroLog("sections lookup: " + ex.Message);
            }
            return false;
        }

        public const string TableProps = "SP_M.CU_REINFORCING_TABLE_PROPS_11X17";
        public const string TableDrawingName = "WETCAST REINF. TABLE";
        public const string OverflowDrawingName = "CU PLACING OVERFLOW";

        private bool PieceHasOverflowSheet(TSModel.Part part)
        {
            string piece = CivilDrawingSupport.PieceMark(part, null);
            if (string.IsNullOrWhiteSpace(piece)) return false;
            try
            {
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    var d = en.Current as Drawing;
                    if (d == null) continue;
                    string mark = "";
                    string name = "";
                    try { mark = d.Mark ?? ""; } catch { }
                    try { name = d.Name ?? ""; } catch { }
                    if (!CivilDrawingSupport.MarksMatch(CivilDrawingSupport.StripMark(mark), piece)
                        && !CivilDrawingSupport.MarksMatch(piece, CivilDrawingSupport.StripMark(mark)))
                        continue;
                    if (name.IndexOf("OVERFLOW", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (SheetRoleMap.Resolve(mark, name) == SheetRole.Overflow)
                        return true;
                }
            }
            catch (Exception ex)
            {
                MacroLog("overflow lookup: " + ex.Message);
            }
            return false;
        }

        /// <summary>
        /// Middle Overflow sheet (-5) between Sections and BBS when Page 3 cannot hold leftovers.
        /// BBS/table remains BookletRank last.
        /// </summary>
        public Drawing EnsureOverflowSheet(TSModel.Part part)
        {
            if (part == null) return null;
            if (PieceHasOverflowSheet(part))
            {
                MacroLog("overflow: reuse existing for " + CivilDrawingSupport.PieceMark(part, null));
                return FindOverflowDrawing(part);
            }
            CreateOverflowSheets(new List<TSModel.Part> { part }, "overflow on-demand");
            return FindOverflowDrawing(part);
        }

        private Drawing FindOverflowDrawing(TSModel.Part part)
        {
            string piece = CivilDrawingSupport.PieceMark(part, null);
            if (string.IsNullOrWhiteSpace(piece)) return null;
            try
            {
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    var d = en.Current as Drawing;
                    if (d == null) continue;
                    string mark = "";
                    string name = "";
                    try { mark = d.Mark ?? ""; } catch { }
                    try { name = d.Name ?? ""; } catch { }
                    if (!CivilDrawingSupport.MarksMatch(CivilDrawingSupport.StripMark(mark), piece)
                        && !CivilDrawingSupport.MarksMatch(piece, CivilDrawingSupport.StripMark(mark)))
                        continue;
                    if (SheetRoleMap.Resolve(mark, name) == SheetRole.Overflow
                        || name.IndexOf("OVERFLOW", StringComparison.OrdinalIgnoreCase) >= 0)
                        return d;
                }
            }
            catch { }
            return null;
        }

        private void CreateOverflowSheets(List<TSModel.Part> parts, string label)
        {
            if (parts == null || parts.Count == 0) return;
            var pending = new List<TSModel.Part>();
            foreach (var part in parts)
            {
                if (part == null) continue;
                if (PieceHasOverflowSheet(part))
                    MacroLog(label + ": reuse existing overflow sheet for " + CivilDrawingSupport.PieceMark(part, null));
                else
                    pending.Add(part);
            }
            if (pending.Count == 0) return;
            CloseEditor("before overflow OpenAPI insert");
            int before = CountDrawings();
            MacroLog(label + ": Open API overflow sheet (props=" + SectionsProps + ")");
            var created = new List<Drawing>();
            string previousCloningCheck = AllowDuplicateSheets();
            try
            {
                InsertCastUnitOpenApi(pending, new[] { SectionsProps }, created);
            }
            catch (Exception ex)
            {
                Fail(label + " InsertCastUnitOpenApi", ex);
            }
            finally
            {
                RestoreCloningCheck(previousCloningCheck);
            }
            foreach (Drawing d in created)
            {
                try
                {
                    d.Name = OverflowDrawingName;
                    d.Modify();
                    MacroLog(label + ": renamed " + (d.Mark ?? "") + " → Name='" + OverflowDrawingName + "'");
                }
                catch (Exception ex)
                {
                    MacroLog(label + ": rename failed: " + ex.Message);
                }
            }
            int after = CountDrawings();
            MacroLog(label + ": drawings " + before + " → " + after + " created=" + created.Count);
        }

        private bool PieceHasTableSheet(TSModel.Part part)
        {
            string piece = CivilDrawingSupport.PieceMark(part, null);
            if (string.IsNullOrWhiteSpace(piece)) return false;
            try
            {
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    var d = en.Current as Drawing;
                    if (d == null) continue;
                    string mark = "";
                    string name = "";
                    try { mark = d.Mark ?? ""; } catch { }
                    try { name = d.Name ?? ""; } catch { }
                    if (!CivilDrawingSupport.MarksMatch(CivilDrawingSupport.StripMark(mark), piece)
                        && !CivilDrawingSupport.MarksMatch(piece, CivilDrawingSupport.StripMark(mark)))
                        continue;
                    if (name.IndexOf("TABLE", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("BBS", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                    if (SheetRoleMap.Resolve(mark, name) == SheetRole.BbsTable)
                        return true;
                }
            }
            catch (Exception ex)
            {
                MacroLog("table lookup: " + ex.Message);
            }
            return false;
        }

        private void CreateTableSheets(List<TSModel.Part> parts, string label)
        {
            if (parts == null || parts.Count == 0) return;
            var pending = new List<TSModel.Part>();
            foreach (var part in parts)
            {
                if (part == null) continue;
                if (PieceHasTableSheet(part))
                    MacroLog(label + ": reuse existing table sheet for " + CivilDrawingSupport.PieceMark(part, null));
                else
                    pending.Add(part);
            }
            if (pending.Count == 0) return;
            parts = pending;
            CloseEditor("before table OpenAPI insert");
            int before = CountDrawings();
            MacroLog(label + ": Open API table sheet (props=" + TableProps + ")");
            var created = new List<Drawing>();
            string previousCloningCheck = AllowDuplicateSheets();
            try
            {
                InsertCastUnitOpenApi(parts, new[] { TableProps }, created);
            }
            catch (Exception ex)
            {
                Fail(label + " InsertCastUnitOpenApi", ex);
            }
            finally
            {
                RestoreCloningCheck(previousCloningCheck);
            }
            foreach (Drawing d in created)
            {
                try
                {
                    d.Name = TableDrawingName;
                    d.Modify();
                    MacroLog(label + ": renamed " + (d.Mark ?? "") + " → Name='" + TableDrawingName + "'");
                }
                catch (Exception ex)
                {
                    MacroLog(label + ": rename failed: " + ex.Message);
                }
            }
            int after = CountDrawings();
            MacroLog(label + ": drawings " + before + " → " + after + " created=" + created.Count);
        }

        private void CreateSectionsSheets(List<TSModel.Part> parts, string label)
        {
            if (parts == null || parts.Count == 0) return;
            var pending = new List<TSModel.Part>();
            foreach (var part in parts)
            {
                if (part == null) continue;
                if (PieceHasSectionsSheet(part))
                    MacroLog(label + ": reuse existing sections sheet for " + CivilDrawingSupport.PieceMark(part, null));
                else
                    pending.Add(part);
            }
            if (pending.Count == 0) return;
            parts = pending;
            CloseEditor("before sections OpenAPI insert");
            int before = CountDrawings();
            MacroLog(label + ": Open API sections sheet (props=" + SectionsProps + ")");
            var created = new List<Drawing>();
            string previousCloningCheck = AllowDuplicateSheets();
            try
            {
                InsertCastUnitOpenApi(parts, new[] { SectionsProps }, created);
            }
            catch (Exception ex)
            {
                Fail(label + " InsertCastUnitOpenApi", ex);
            }
            finally
            {
                RestoreCloningCheck(previousCloningCheck);
            }
            foreach (Drawing d in created)
            {
                try
                {
                    d.Name = SectionsDrawingName;
                    d.Modify();
                    MacroLog(label + ": renamed " + (d.Mark ?? "") + " → Name='" + SectionsDrawingName + "'");
                }
                catch (Exception ex)
                {
                    MacroLog(label + ": rename failed: " + ex.Message);
                }
            }
            int after = CountDrawings();
            MacroLog(label + ": drawings " + before + " → " + after + " created=" + created.Count);
        }

        private void InsertCastUnitWithAttributes(List<TSModel.Part> parts, string[] attributes, int startSheet = 1,
            List<Drawing> created = null)
        {
            if (parts == null || attributes == null || attributes.Length == 0) return;
            var seen = new HashSet<int>();
            int n = 0;
            foreach (var part in parts)
            {
                if (part == null) continue;
                if (!CivilDrawingSupport.ValidatePartGeometry(part, out string geomErr))
                {
                    string m = CivilDrawingSupport.PieceMark(part, null);
                    MacroLog($"[GeometryGuard] OpenAPI skip corrupt part mark={m} id={part.Identifier.ID}: {geomErr}");
                    continue;
                }
                TSModel.Assembly asm = null;
                try { asm = part.GetAssembly(); } catch { continue; }
                if (asm == null) continue;
                int aid = 0;
                try { aid = asm.Identifier.ID; } catch { }
                if (aid == 0 || !seen.Add(aid)) continue;
                int sheet = startSheet < 1 ? 1 : startSheet;
                foreach (var attr in attributes)
                {
                    try
                    {
                        var d = new CastUnitDrawing(asm.Identifier, sheet, attr);
                        if (d.Insert())
                        {
                            n++;
                            if (created != null) created.Add(d);
                            if (n % 25 == 0)
                                MacroLog("OpenAPI CastUnit Insert created=" + n + " last=" + attr + " sheet=" + sheet);
                        }
                    }
                    catch (Exception ex)
                    {
                        Fail("OpenAPI CastUnit " + attr + " id=" + aid + " sheet=" + sheet, ex);
                    }
                    sheet++;
                }
            }
            MacroLog("OpenAPI CastUnit Insert created=" + n + " attributes=" + string.Join(",", attributes ?? new string[0]));
        }

        /// <summary>
        /// Insert cast-unit sheets starting at the next free sheet number for each assembly,
        /// so macro sheets (1/2/3) stay untouched and Open API gets 4/5/6.
        /// </summary>
        private void InsertCastUnitOpenApi(List<TSModel.Part> parts, string[] attributes, List<Drawing> created, string[] names = null)
        {
            if (parts == null || attributes == null || attributes.Length == 0) return;
            var seen = new HashSet<int>();
            int n = 0;
            foreach (var part in parts)
            {
                if (part == null) continue;
                if (!CivilDrawingSupport.ValidatePartGeometry(part, out string geomErr))
                {
                    string m = CivilDrawingSupport.PieceMark(part, null);
                    MacroLog($"[GeometryGuard] OpenAPI skip corrupt part mark={m} id={part.Identifier.ID}: {geomErr}");
                    continue;
                }
                TSModel.Assembly asm = null;
                try { asm = part.GetAssembly(); } catch { continue; }
                if (asm == null) continue;
                int aid = 0;
                try { aid = asm.Identifier.ID; } catch { }
                if (aid == 0 || !seen.Add(aid)) continue;

                int sheet = NextFreeSheetNumber(asm.Identifier);
                MacroLog("OpenAPI next free sheet for id=" + aid + " → " + sheet);
                for (int ai = 0; ai < attributes.Length; ai++)
                {
                    string attr = attributes[ai];
                    string sheetName = names != null && ai < names.Length ? names[ai] : null;
                    for (int insAttempt = 0; insAttempt < 3; insAttempt++)
                    {
                        try
                        {
                            var d = new CastUnitDrawing(asm.Identifier, sheet, attr);
                            if (d.Insert())
                            {
                                n++;
                                if (created != null) created.Add(d);
                                MacroLog("OpenAPI CastUnit Insert OK attr=" + attr + " sheet=" + sheet
                                    + (string.IsNullOrEmpty(sheetName) ? "" : " name='" + sheetName + "'"));
                                if (!string.IsNullOrEmpty(sheetName))
                                {
                                    try { d.Name = sheetName; d.Modify(); }
                                    catch (Exception ex) { MacroLog("OpenAPI rename failed: " + ex.Message); }
                                }
                                break;
                            }
                            else
                            {
                                MacroLog("OpenAPI CastUnit Insert FALSE attr=" + attr + " sheet=" + sheet + " id=" + aid);
                                break;
                            }
                        }
                        catch (Exception ex) when (ex.Message.Contains("Drawing cannot be inserted when another drawing is active"))
                        {
                            MacroLog("OpenAPI CastUnit retry " + (insAttempt + 1) + "/3 waiting for active drawing to close...");
                            CloseEditor("retry after CannotInsertDrawingException");
                            Thread.Sleep(500);
                        }
                        catch (Exception ex)
                        {
                            Fail("OpenAPI CastUnit " + attr + " id=" + aid + " sheet=" + sheet, ex);
                            break;
                        }
                    }
                    sheet++;
                }
            }
            MacroLog("OpenAPI CastUnit Insert created=" + n + " attributes=" + string.Join(",", attributes ?? new string[0]));
        }

        private int NextFreeSheetNumber(Tekla.Structures.Identifier assemblyId)
        {
            int max = 0;
            try
            {
                int targetId = assemblyId != null ? assemblyId.ID : 0;
                if (targetId == 0) return 1;
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    var cu = en.Current as CastUnitDrawing;
                    if (cu == null) continue;
                    try
                    {
                        var cuid = cu.CastUnitIdentifier;
                        if (cuid == null || cuid.ID != targetId) continue;
                        if (cu.SheetNumber > max) max = cu.SheetNumber;
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                Fail("NextFreeSheetNumber", ex);
            }
            return max + 1;
        }

        /// <summary>
        /// Temporarily allow a second set of drawings for an assembly that already has macro sheets.
        /// Returns the previous string value so RestoreCloningCheck can put it back.
        /// </summary>
        private string AllowDuplicateSheets()
        {
            const string opt = "XS_DRAWING_CLONING_IGNORE_CHECK";
            string previous = null;
            try
            {
                Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption(opt, ref previous);
                MacroLog("OpenAPI " + opt + " was=" + (previous ?? "(null)"));
            }
            catch (Exception ex)
            {
                MacroLog("OpenAPI get " + opt + " failed: " + ex.Message);
            }

            try
            {
                // Public SetAdvancedOption is not exposed; ModelInternal.Operation is.
                bool ok = Tekla.Structures.ModelInternal.Operation.dotSetAdvancedOption(opt, true);
                MacroLog("OpenAPI set " + opt + "=TRUE ok=" + ok);
            }
            catch (Exception ex)
            {
                MacroLog("OpenAPI set " + opt + " failed: " + ex.Message);
            }
            return previous;
        }

        private void RestoreCloningCheck(string previous)
        {
            const string opt = "XS_DRAWING_CLONING_IGNORE_CHECK";
            try
            {
                if (previous == null)
                    return;
                bool asBool;
                if (bool.TryParse(previous, out asBool))
                    Tekla.Structures.ModelInternal.Operation.dotSetAdvancedOption(opt, asBool);
                else
                    Tekla.Structures.ModelInternal.Operation.dotSetAdvancedOption(opt, previous);
                MacroLog("OpenAPI restored " + opt + "=" + previous);
            }
            catch (Exception ex)
            {
                MacroLog("OpenAPI restore " + opt + " failed: " + ex.Message);
            }
        }

        public int CountDrawings()
        {
            int n = 0;
            try
            {
                var en = _handler.GetDrawings();
                while (en != null && en.MoveNext()) n++;
            }
            catch (Exception ex)
            {
                MacroLog("CountDrawings: " + ex.GetType().Name + ": " + ex.Message);
            }
            return n;
        }

        private bool TryRunMacro(string macroFile)
        {
            string modelDir = "";
            try { modelDir = _model.GetInfo()?.ModelPath ?? ""; } catch { }
            var attempts = new List<string>
            {
                macroFile,
                Path.Combine(modelDir, "macros", "modeling", macroFile),
                Path.Combine("modeling", macroFile),
                @"..\modeling\" + macroFile,
            };

            // Dynamic macro directories from XS_MACRO_DIRECTORY and XS_FIRM
            try
            {
                string xsMacroDir = "";
                Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XS_MACRO_DIRECTORY", ref xsMacroDir);
                string xsDataDir = "";
                Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XSDATADIR", ref xsDataDir);

                if (!string.IsNullOrWhiteSpace(xsMacroDir))
                {
                    var splitDirs = xsMacroDir.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var rawDir in splitDirs)
                    {
                        string dir = rawDir.Trim();
                        if (string.IsNullOrEmpty(dir)) continue;

                        if (!string.IsNullOrEmpty(xsDataDir) && dir.IndexOf("%XSDATADIR%", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            string normData = xsDataDir.TrimEnd('\\', '/');
                            dir = dir.Replace("%XSDATADIR%\\", normData + "\\")
                                     .Replace("%XSDATADIR%", normData + "\\");
                        }
                        dir = Environment.ExpandEnvironmentVariables(dir);

                        var subCandidates = new[]
                        {
                            Path.Combine(dir, "modeling", macroFile),
                            Path.Combine(dir, "drawings", macroFile),
                            Path.Combine(dir, macroFile)
                        };
                        foreach (var sc in subCandidates)
                        {
                            if (File.Exists(sc) && !attempts.Contains(sc))
                            {
                                attempts.Add(sc);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MacroLog("Dynamic macro path expansion note: " + ex.Message);
            }

            foreach (var path in attempts)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                try
                {
                    MacroLog("trying " + path);
                    bool ok = Operation.RunMacro(path);
                    MacroLog("RunMacro bool=" + ok + " path=" + path);
                    if (ok)
                    {
                        MacroLog("started " + path);
                        return true;
                    }
                }
                catch (Exception ex)
                {
                    Fail("RunMacro '" + path + "'", ex);
                }
            }
            MacroLog("RunMacro bool=false after " + attempts.Count + " paths");
            return false;
        }

        private bool SelectParts(List<TSModel.Part> parts)
        {
            var list = new ArrayList();
            var seen = new HashSet<int>();
            foreach (var part in parts)
            {
                if (part == null) continue;
                try
                {
                    var asm = part.GetAssembly();
                    if (asm != null)
                    {
                        int id = asm.Identifier.ID;
                        if (id != 0 && !seen.Add(id)) continue;
                        list.Add(asm);
                        continue;
                    }
                }
                catch { }
                try
                {
                    int id = part.Identifier.ID;
                    if (id != 0 && !seen.Add(id)) continue;
                    list.Add(part);
                }
                catch { }
            }
            if (list.Count == 0) return false;
            try
            {
                var ui = new TSUI.ModelObjectSelector();
                bool ok = ui.Select(list);
                MacroLog("Select n=" + list.Count + " ok=" + ok);
                try
                {
                    _model.CommitChanges();
                    MacroLog("CommitChanges after select");
                }
                catch (Exception ex)
                {
                    Fail("CommitChanges after select", ex);
                }
                Thread.Sleep(400);
                return ok;
            }
            catch (Exception ex)
            {
                Fail("Select", ex);
                return false;
            }
        }

        /// <summary>
        /// Wait until drawing count increases (CreateCastUnitDrawing committed),
        /// not merely until IsMacroRunning() is false (AKIT script end).
        /// </summary>
        private int WaitUntilDrawingsIncrease(int before, string name)
        {
            const int slice = 1000;
            const int maxMs = 5 * 60 * 1000;
            const int idleAfterScriptSec = 20;
            int waited = 0;
            int idle = 0;
            while (waited < maxMs)
            {
                bool running = false;
                try { running = Operation.IsMacroRunning(); } catch { }
                int now = CountDrawings();
                if (waited == 0 || waited % 15000 == 0)
                    MacroLog("wait " + name + " t=" + (waited / 1000) + "s IsMacroRunning=" + running + " drawings=" + now + " (need > " + before + ")");
                if (now > before)
                {
                    Thread.Sleep(1500);
                    CloseEditor("new sheet from " + name);
                    int settled = CountDrawings();
                    MacroLog("drawing-count delta " + before + " → " + settled + " after " + (waited / 1000) + "s");
                    return settled;
                }
                if (running) idle = 0;
                else idle++;
                if (!running && idle >= idleAfterScriptSec)
                {
                    MacroLog("script ended with no drawing-count increase after " + idle + "s idle (" + name + ")");
                    break;
                }
                Thread.Sleep(slice);
                waited += slice;
            }
            int after = CountDrawings();
            MacroLog("timeout waiting for drawing-count increase on " + name +
                " after " + (waited / 1000) + "s drawings=" + after);
            return after;
        }

        private void CloseEditor(string reason)
        {
            try
            {
                for (int attempt = 0; attempt < 25; attempt++)
                {
                    Drawing active = null;
                    try { active = _handler.GetActiveDrawing(); } catch { }
                    if (active == null)
                    {
                        if (attempt > 0)
                            MacroLog("CloseActiveDrawing (" + reason + ") confirmed closed after " + (attempt * 200) + "ms");
                        return;
                    }
                    try { _handler.CloseActiveDrawing(false); } catch { }
                    Thread.Sleep(200);
                }
                Drawing stillActive = null;
                try { stillActive = _handler.GetActiveDrawing(); } catch { }
                if (stillActive != null)
                {
                    MacroLog("CloseActiveDrawing (" + reason + "): ERROR active drawing could not be closed after 5s");
                    throw new TimeoutException("Active drawing could not be closed after 5s timeout (" + reason + ")");
                }
            }
            catch (TimeoutException) { throw; }
            catch (Exception ex)
            {
                MacroLog("CloseActiveDrawing (" + reason + "): " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private void CreateFloorGa(List<TSModel.Part> parts)
        {
            try
            {
                int n = new GaDrawingBuilder(_model).CreateMissingFloorPlans(parts);
                MacroLog("GA floor plans (EXP_GA_STD): " + n);
            }
            catch (Exception ex)
            {
                Fail("GA create", ex);
            }
        }

        private void CopyBundledMacrosToModel()
        {
            string modelDir = "";
            try { modelDir = _model.GetInfo()?.ModelPath ?? ""; } catch { }
            if (string.IsNullOrWhiteSpace(modelDir) || !Directory.Exists(modelDir))
                return;
            string dest = Path.Combine(modelDir, "macros", "modeling");
            try { Directory.CreateDirectory(dest); } catch { return; }

            string src = FindBundledMacros();
            if (string.IsNullOrEmpty(src) || !Directory.Exists(src))
            {
                MacroLog("bundled LocalMacros not found");
                return;
            }
            MacroLog("bundled macros src=" + src + " dest=" + dest);
            foreach (var file in Directory.GetFiles(src, "*.cs"))
            {
                string name = Path.GetFileName(file);
                string target = Path.Combine(dest, name);
                try
                {
                    File.Copy(file, target, true);
                    MacroLog("synced " + name + " → " + dest);
                }
                catch (Exception ex)
                {
                    Fail("copy " + name, ex);
                }
            }

            // Also synchronize with Firm macro folder if configured
            try
            {
                string firmDir = "";
                Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XS_FIRM", ref firmDir);
                if (!string.IsNullOrWhiteSpace(firmDir) && Directory.Exists(firmDir))
                {
                    string firmDest = Path.Combine(firmDir, "macros", "modeling");
                    Directory.CreateDirectory(firmDest);
                    foreach (var file in Directory.GetFiles(src, "*.cs"))
                    {
                        string name = Path.GetFileName(file);
                        string firmTarget = Path.Combine(firmDest, name);
                        File.Copy(file, firmTarget, true);
                    }
                    MacroLog("synced bundled macros → firm: " + firmDest);
                }
            }
            catch (Exception ex)
            {
                MacroLog("Firm macro sync note: " + ex.Message);
            }
        }

        private static string FindBundledMacros()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory ?? ".";
            var candidates = new[]
            {
                Path.Combine(baseDir, "LocalMacros"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "src", "LocalMacros")),
                Path.Combine(Directory.GetCurrentDirectory(), "src", "LocalMacros"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "LocalMacros")),
                Path.Combine(Directory.GetCurrentDirectory(), "LocalMacros"),
            };
            foreach (var c in candidates)
                if (Directory.Exists(c)) return c;
            return "";
        }

        private void LogSessionHeader(string mode, string markFilter)
        {
            string modelPath = "";
            string modelName = "";
            try
            {
                var info = _model.GetInfo();
                modelPath = info != null ? (info.ModelPath ?? "") : "";
                modelName = info != null ? (info.ModelName ?? "") : "";
            }
            catch { }
            string teklaLogs = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Trimble", "TeklaStructures", "2026.0", "logs");
            MacroLog("=== session mode=" + mode +
                (string.IsNullOrWhiteSpace(markFilter) ? "" : " mark=" + markFilter) + " ===");
            MacroLog("model=" + modelName + " path=" + modelPath);
            MacroLog("macros.log=" + (_logPath ?? "(none)"));
            MacroLog("if AKIT dies inside Tekla, check " + teklaLogs + " and the Tekla session log");
        }

        private void Fail(string context, Exception ex)
        {
            string type = ex != null ? ex.GetType().FullName : "Exception";
            string msg = ex != null ? (ex.Message ?? "") : "";
            string stack = ex != null ? (ex.StackTrace ?? "") : "";
            if (string.IsNullOrEmpty(stack))
                stack = Environment.StackTrace;
            MacroLog("FAIL [" + context + "] " + type + ": " + msg);
            if (!string.IsNullOrEmpty(stack))
                MacroLog(stack);
            if (!string.IsNullOrWhiteSpace(_outputRoot))
                CivilDrawingSupport.LogError(_outputRoot, context, ex);
        }

        private void MacroLog(string msg)
        {
            Console.WriteLine("[Macros] " + msg);
            if (string.IsNullOrWhiteSpace(_logPath)) return;
            try
            {
                string dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                File.AppendAllText(_logPath,
                    DateTime.Now.ToString("s") + " " + msg + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch { }
        }

        public class MemberGroups
        {
            public List<TSModel.Part> Walls { get; set; } = new List<TSModel.Part>();
            public List<TSModel.Part> Columns { get; set; } = new List<TSModel.Part>();
            public List<TSModel.Part> Beams { get; set; } = new List<TSModel.Part>();
            public HashSet<string> Marks { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
