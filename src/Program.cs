// Program.cs — 3D Tekla → Ground Truth DB → 2D drawings / PDFs
// ─────────────────────────────────────────────────────────────────
// Flowchart:
//   3D Tekla Model
//     → ModelReader.cs (Connect + Retry)
//     → Extract Data (Mark, Type, Profile, Material, Floor, Dimensions, Weight, GUID)
//         → Ground Truth DB (JSON + CSV)
//     → DrawingGenerator.cs (DrawingHandler API)
//         → Generated 2D Drawings (Single-Part / Assembly / Cast Unit)
//         → FloorWiseDrawingExtractor (FLOOR/Z groups → PDF + 2D JSON)
//         → Exported 2D PDFs
//
// CLI:
//   dotnet run
//   dotnet run -- --extract
//   dotnet run -- --drawings
//   dotnet run -- --drawings --kind single
//   dotnet run -- --drawings --kind assembly
//   dotnet run -- --drawings --kind cast
//   dotnet run -- --inventory
//   dotnet run -- --civil-drawings              (Tekla selection only)
//   dotnet run -- --civil-drawings --all        (full model; crash risk)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Tekla.Structures.Model;
using TeklaExtractor.Services;

namespace TeklaExtractor
{
    /// <summary>
    /// Collects live Tekla Part objects for DrawingGenerator.
    /// Ground-truth JSON/CSV is written by GroundTruthExtractor.
    /// </summary>
    internal static class TeklaModelExtractor
    {
        public static List<Part> ExtractAll(Model model)
        {
            return GroundTruthExtractor.ExtractParts(model);
        }
    }

    class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            PrintBanner();

            string baseDir = ResolveBaseDir(args);
            Console.WriteLine($"  Base dir   : {baseDir}\n");

            // PRE-STEP b / S1: startup log BEFORE Tekla connect (never run exe from Cursor — hangs).
            bool enableMarkRepairEarly = args != null && HasFlag(args, "--enable-mark-repair");
            string markEarly = FlagValue(args, "--mark");
            Console.WriteLine("[Startup] args=" + (args == null || args.Length == 0 ? "(none)" : string.Join(" ", args)));
            Console.WriteLine("[Startup] mark-repair=" + (enableMarkRepairEarly ? "ON (--enable-mark-repair)" : "SKIP (default)"));
            if (!string.IsNullOrWhiteSpace(markEarly))
                Console.WriteLine("[Startup] mark=" + markEarly.Trim());
            Console.WriteLine("[Startup] connect: ModelReader maxRetries=4 retryDelayMs=2000 (~8s timeout); clear error if remoting pipe missing");
            Console.WriteLine("[Startup] Do not launch this exe from Cursor agent terminals (Tekla connect hangs). Use normal CMD/PowerShell.");

            if (HasFlag(args, "--booklet-selftest"))
                return BookletPlanner.SelfTest() ? 0 : 1;

            if (HasFlag(args, "--coverage-only") || HasFlag(args, "--coverage"))
            {
                CivilCoverageReporter.Write(Path.Combine(baseDir, "Export", "CivilDrawings"));
                return 0;
            }

            if (HasFlag(args, "--html-only") || HasFlag(args, "--html"))
            {
                string civilRoot = Path.Combine(baseDir, "Export", "CivilDrawings");
                CivilHtmlReview.WriteFolderIndex(Path.Combine(civilRoot, CivilDrawingTypes.MacrosFolder), CivilDrawingTypes.MacrosFolder);
                CivilHtmlReview.WriteFolderIndex(Path.Combine(civilRoot, "WithMacros"), "WithMacros");
                CivilHtmlReview.WriteFolderIndex(Path.Combine(civilRoot, CivilDrawingTypes.OpenApiFolder), CivilDrawingTypes.OpenApiFolder + " (Open API)");
                CivilHtmlReview.WriteCompare(civilRoot);
                Console.WriteLine("[HTML] viewer → " + Path.Combine(civilRoot, "index.html"));
                return 0;
            }

            if (HasFlag(args, "--test-tuner") || HasFlag(args, "--test-regression"))
            {
                return TestNativeDimensionLayoutTuner.RunAllTests();
            }

            bool extractOnly = HasFlag(args, "--extract");
            bool wantDeep = HasFlag(args, "--deep");
            bool selectedOnly = HasFlag(args, "--selected");
            bool wantDrawingJson = HasFlag(args, "--drawing-json") || HasFlag(args, "--dump-drawings") || HasFlag(args, "--pdf-json");
            bool pdfOnly = HasFlag(args, "--pdf-only") || HasFlag(args, "--pdf-json");
            bool wantDrawings = HasFlag(args, "--drawings") || args.Any(a => a.StartsWith("--drawings=", StringComparison.OrdinalIgnoreCase));
            bool wantCorrect = HasFlag(args, "--correct") || HasFlag(args, "--fix");
            bool wantFloorWise = HasFlag(args, "--floor-wise") || HasFlag(args, "--floorwise") || HasFlag(args, "--export-floor");
            bool wantGad = HasFlag(args, "--gad") || HasFlag(args, "--ga") || HasFlag(args, "--ga-json");
            bool wantCastUnits = HasFlag(args, "--cast-units") || HasFlag(args, "--cu-json")
                || HasFlag(args, "--piece-tickets") || HasFlag(args, "--floor-cast");
            bool wantDrawingQa = HasFlag(args, "--drawing-qa") || HasFlag(args, "--active-drawing")
                || HasFlag(args, "--qa-json");
            bool wantShop = HasFlag(args, "--shop-drawings") || HasFlag(args, "--cu-shop")
                || HasFlag(args, "--cast-unit-shop") || HasFlag(args, "--piece-ticket-drawings")
                || HasFlag(args, "--include-part-contours");
            bool wantInventory = HasFlag(args, "--inventory") || HasFlag(args, "--drawings-inventory");
            bool wantCivil = HasFlag(args, "--civil-drawings") || HasFlag(args, "--civil") || HasFlag(args, "--civil-extract");
            bool wantDelete = HasFlag(args, "--delete") || HasFlag(args, "--delete-drawing") || HasFlag(args, "--clean");
            bool wantOpen = HasFlag(args, "--open") || HasFlag(args, "--open-drawing");
            bool wantProbeMarks = HasFlag(args, "--probe-marks") || HasFlag(args, "--mark-probe");
            bool interactive = !extractOnly && !wantDrawings && !wantDeep && !wantDrawingJson
                && !pdfOnly && !wantCorrect && !wantFloorWise && !wantGad && !wantCastUnits
                && !wantDrawingQa && !wantShop && !wantInventory && !wantCivil && !wantDelete && !wantOpen
                && !wantProbeMarks && !HasFlag(args, "--placing-audit") && !HasFlag(args, "--native-mark-test")
                && !HasFlag(args, "--create-only") && !HasFlag(args, "--placing-chains")
                && !HasFlag(args, "--placing-plan") && !HasFlag(args, "--placing-run1")
                && !HasFlag(args, "--placing-run2")
                && !HasFlag(args, "--placing-run3")
                && !HasFlag(args, "--placing-pdf")
                && !HasFlag(args, "--probe-selected")
                && !HasFlag(args, "--probe-page")
                && !HasFlag(args, "--placing-cut-test") && !HasFlag(args, "--placing-hidden-report") && !HasFlag(args, "--placing-tag-test") && !HasFlag(args, "--placing-dimmark-test");

            if (pdfOnly && !wantDrawings && !extractOnly && !wantDeep && !wantCorrect && !wantFloorWise && !wantGad && !wantCastUnits && !wantDrawingQa && !wantShop && !wantInventory && !wantCivil)
            {
                RunDrawingJson(baseDir, pdfOnly: true);
                return 0;
            }

            Model tekla;
            try
            {
                var reader = new ModelReader(maxRetries: 4, retryDelayMs: 2000);
                using (StageTimer.Start("ModelReader", 0))
                    tekla = reader.Connect();
            }
            catch (ModelReaderException ex)
            {
                Console.WriteLine("  " + ex.Message);
                Console.WriteLine("  Open Tekla Structures with a model, then run again.");
                return 1;
            }

            var info = tekla.GetInfo();
            Console.WriteLine($"  Connected  : {info.ModelName}");
            Console.WriteLine($"  Model dir  : {info.ModelPath}");

            // Creates one wall's raw pages and stops. Handled before every other command, so no cleanup or delete
            // step can run with it.
            if (HasFlag(args, "--create-only"))
            {
                string conflict = CreateOnlyRules.Conflict(args);
                if (conflict != null)
                {
                    Console.WriteLine("[Create] STOP: " + conflict + " cannot be used with --create-only. Nothing was created.");
                    return 1;
                }
                try
                {
                    return new LocalDrawingMacroRunner(tekla,
                        Path.Combine(baseDir, "Export", "CivilDrawings", CivilDrawingTypes.MacrosFolder)).CreateOnly(FlagValue(args, "--mark"));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[Create] STOP: " + ex.Message + ". Do not run again and do not save the model.");
                    return 2;
                }
            }

            // Temporary two-object test. Never saves. Handled on its own, so no other command can run with it.
            if (HasFlag(args, "--native-mark-test"))
                return NativeMarkTest.Run(tekla, FlagValue(args, "--mark"), HasFlag(args, "--backup-done"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));

            // Read-only: the drawing open in Tekla and its selected objects.
            if (HasFlag(args, "--probe-page"))
                return SelectionProbe.RunPage(tekla, FlagValue(args, "--mark"), Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));
            if (HasFlag(args, "--probe-selected"))
                return SelectionProbe.Run(tekla, Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"), FlagValue(args, "--tag"));

            // Read-only: handled before every command that can change a drawing.
            if (HasFlag(args, "--placing-cut-test"))
                return PlacingRun3.CutTest(tekla, FlagValue(args, "--mark"), FlagValue(args, "--x"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"), HasFlag(args, "--flip"));
            if (HasFlag(args, "--placing-tag-test"))
                return PlacingRun3.TagTest(tekla, FlagValue(args, "--mark"), Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"), HasFlag(args, "--keep-open"));
            if (HasFlag(args, "--placing-dimmark-test"))
                return PlacingRun3.DimMarkTest(tekla, FlagValue(args, "--mark"), FlagValue(args, "--bar"), Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"), HasFlag(args, "--keep-open"), HasFlag(args, "--stock"), FlagValue(args, "--preset"));
            if (HasFlag(args, "--placing-hidden-report"))
                return PlacingHidden.Report(FlagValue(args, "--mark"), Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));
            if (HasFlag(args, "--placing-pdf"))
                return PlacingPdf.Run(FlagValue(args, "--mark"), Path.Combine(baseDir, "Export", "pdf"));
            if (HasFlag(args, "--placing-run3"))
                return PlacingRun3.Run(tekla, FlagValue(args, "--mark"), HasFlag(args, "--backup-done"), HasFlag(args, "--dry"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"), HasFlag(args, "--points-test"), HasFlag(args, "--keep-open"));
            if (HasFlag(args, "--placing-run2"))
                return PlacingRun2.Run(tekla, FlagValue(args, "--mark"), HasFlag(args, "--backup-done"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));
            if (HasFlag(args, "--placing-run1"))
                return PlacingRun1.Run(tekla, FlagValue(args, "--mark"), HasFlag(args, "--backup-done"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));
            if (HasFlag(args, "--placing-plan"))
                return PlacingPlan.Run(tekla, FlagValue(args, "--mark"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));
            if (HasFlag(args, "--placing-chains"))
                return PlacingChainReport.Run(tekla, FlagValue(args, "--mark"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));
            if (HasFlag(args, "--placing-audit"))
                return PlacingAudit.Run(FlagValue(args, "--mark"),
                    Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF"));

            if (wantDelete)
            {
                string mark = FlagValue(args, "--mark");
                if (string.IsNullOrWhiteSpace(mark))
                {
                    Console.WriteLine("[Delete] Error: --mark <piece> is required (e.g. dotnet run -- --delete --mark P6-1).");
                    return 1;
                }
                int left = DrawingSheetCleaner.DeleteByMark(mark);
                return left > 0 ? 1 : 0;
            }

            if (wantOpen)
            {
                string mark = FlagValue(args, "--mark");
                OpenDrawingInUi(tekla, mark);
                return 0;
            }

            if (wantProbeMarks)
            {
                string mark = FlagValue(args, "--mark") ?? "W10-175";
                string outRoot = Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros");
                return MarkProbe.Run(tekla, mark, outRoot);
            }

            if (HasFlag(args, "--dump-mark-attrs"))
            {
                string mark = FlagValue(args, "--mark") ?? "W10-175";
                string outRoot = Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros");
                int sampleN = 2;
                string nRaw = FlagValue(args, "--sample-count");
                if (!string.IsNullOrWhiteSpace(nRaw) && int.TryParse(nRaw.Trim(), out int nParsed) && nParsed > 0)
                    sampleN = nParsed;
                return MarkProbe.DumpRichAttributes(tekla, mark, outRoot, sampleN);
            }

            if (HasFlag(args, "--reopen-drawing") || HasFlag(args, "--reopen-ui"))
            {
                string mark = FlagValue(args, "--mark") ?? "W10-175";
                return ReopenDrawingShowTrue(tekla, mark);
            }

            // Ground truth: interactive boot, or --extract.
            if (interactive || extractOnly)
                GroundTruthExtractor.Run(tekla, baseDir);

            // Deep local-CS JSON: --deep and also --extract (full dump).
            if (wantDeep || extractOnly)
                RunDeep(tekla, baseDir, selectedOnly);

            if (wantDrawings)
            {
                RunDrawings(tekla, baseDir, ParseKind(args), correct: true);
                if (!wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return 0;
            }

            if (wantCivil)
            {
                int civilCode = RunCivilDrawings(tekla, baseDir, args);
                if (!wantInventory && !wantShop && !wantDrawingQa && !wantCastUnits && !wantGad && !wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return civilCode;
            }

            if (wantInventory)
            {
                RunInventory(tekla, baseDir);
                if (!wantShop && !wantDrawingQa && !wantCastUnits && !wantGad && !wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return 0;
            }

            if (wantShop)
            {
                RunShopDrawings(tekla, baseDir, args);
                if (!wantDrawingQa && !wantCastUnits && !wantGad && !wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return 0;
            }

            if (wantDrawingQa)
            {
                RunDrawingQa(tekla, baseDir);
                if (!wantCastUnits && !wantGad && !wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return 0;
            }

            if (wantCastUnits)
            {
                RunCastUnits(tekla, baseDir);
                if (!wantGad && !wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return 0;
            }

            if (wantGad)
            {
                RunGad(tekla, baseDir);
                if (!wantDrawingJson && !wantCorrect && !wantFloorWise)
                    return 0;
            }

            if (wantFloorWise)
            {
                RunFloorWise(tekla, baseDir);
                if (!wantDrawingJson && !wantCorrect)
                    return 0;
            }

            if (wantCorrect)
            {
                RunCorrect(tekla, baseDir, args);
                if (!wantDrawingJson)
                    return 0;
            }

            if (wantDrawingJson)
            {
                RunDrawingJson(baseDir, pdfOnly);
                return 0;
            }

            if (extractOnly || wantDeep || wantInventory || wantCivil)
                return 0;

            PrintHelp();
            RunMenu(tekla, baseDir);
            return 0;
        }

        static int RunCivilDrawings(Model tekla, string baseDir, string[] args = null)
        {
            try
            {
                bool skipMacros = args != null && HasFlag(args, "--skip-macros");
                bool extractOnly = args != null && (HasFlag(args, "--extract-only") || HasFlag(args, "--resume"));
                bool wantAll = args != null && (HasFlag(args, "--all") || HasFlag(args, "--full"));
                bool toRoot = args != null && (HasFlag(args, "--to-root") || HasFlag(args, "--legacy-root"));
                bool cleanFirst = args != null && (HasFlag(args, "--clean-mark") || HasFlag(args, "--delete-existing"));
                string sectionsOnPage1 = FlagValue(args, "--sections-on-page1");
                PrecastDimensionPostProcessor.SectionsOnPage1 = string.Equals(sectionsOnPage1, "on", StringComparison.OrdinalIgnoreCase);
                if (!string.IsNullOrWhiteSpace(sectionsOnPage1)
                    && !string.Equals(sectionsOnPage1, "on", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(sectionsOnPage1, "off", StringComparison.OrdinalIgnoreCase))
                    Console.WriteLine("[Civil] --sections-on-page1 expects on|off (ignored: " + sectionsOnPage1 + ")");
                else if (PrecastDimensionPostProcessor.SectionsOnPage1)
                    Console.WriteLine("[Civil] --sections-on-page1=on (section stays on page 1 when no sections sheet exists)");
                ApplyBookletOverrides(args);
                string mark = FlagValue(args, "--mark");
                // Safe default: Tekla selection only. Full model requires explicit --all.
                // --mark already limits to one piece, so it does not use the selection.
                bool selectedOnly = !wantAll && string.IsNullOrWhiteSpace(mark);
                Console.WriteLine("[Civil] TS2026 Open API → GA / Erection / Shop / Connection / Rebar-BBS JSON+CSV");
                if (wantAll)
                    Console.WriteLine("[Civil] --all: full WALL/COLUMN/BEAM model (same crash risk as before). Prefer --civil-drawings with a selection.");
                if (toRoot)
                    Console.WriteLine("[Civil] --to-root → Export/CivilDrawings (PDF + JSON/CSV at root, Sep 2 layout)");
                if (skipMacros)
                    Console.WriteLine("[Civil] " + CivilDrawingTypes.OpenApiFolder + " folder (Open API create + extract, no RunMacro)");
                else if (extractOnly && toRoot)
                    Console.WriteLine("[Civil] extract-only → Export/CivilDrawings/PDF (existing sheets only)");
                else if (extractOnly)
                    Console.WriteLine("[Civil] extract-only → Export/CivilDrawings/" + CivilDrawingTypes.MacrosFolder);
                else if (selectedOnly)
                    Console.WriteLine("[Civil] selected CU: PG1/PG2/PG3 or BM_SET → Export/CivilDrawings/" + CivilDrawingTypes.MacrosFolder);
                else if (!string.IsNullOrWhiteSpace(mark))
                    Console.WriteLine("[Civil] mark " + mark + " → Export/CivilDrawings/" + CivilDrawingTypes.MacrosFolder);
                else
                    Console.WriteLine("[Civil] " + CivilDrawingTypes.MacrosFolder + " folder (local PG1/PG2/PG3/BM_SET then extract)");

                if (!extractOnly && PrecastDimensionPostProcessor.AbortIfNumberingStale("Civil"))
                    return 1;

                int onlySheet = 0;
                string onlySheetRaw = FlagValue(args, "--only-sheet");
                if (!string.IsNullOrWhiteSpace(onlySheetRaw))
                {
                    int parsedSheet;
                    if (int.TryParse(onlySheetRaw.Trim(), out parsedSheet) && parsedSheet >= 1 && parsedSheet <= 4)
                        onlySheet = parsedSheet;
                    else
                        Console.WriteLine("[Civil] --only-sheet expects 1..4 (ignored: " + onlySheetRaw + ")");
                }
                bool skipPdf = args != null && HasFlag(args, "--skip-pdf");
                if (onlySheet > 0)
                    Console.WriteLine("[Civil] --only-sheet " + onlySheet + " (" + SheetRoleMap.RoleForSheetNumber(onlySheet) + ")");
                if (skipPdf)
                    Console.WriteLine("[Civil] --skip-pdf (fit still runs)");
                if (cleanFirst)
                {
                    if (string.IsNullOrWhiteSpace(mark))
                        Console.WriteLine("[Civil] --clean-mark ignored: needs --mark <piece>");
                    else
                    {
                        Console.WriteLine("[Civil] deleting existing sheets for " + mark + " before macros"
                            + (onlySheet > 0 ? " (sheet " + onlySheet + " only)" : ""));
                        int left = DrawingSheetCleaner.DeleteByMark(mark, onlySheet: onlySheet);
                        if (left > 0)
                        {
                            Console.WriteLine("[Delete] ERROR survivors remain; macros not started");
                            return 1;
                        }
                    }
                }

                bool preflightQa = args != null && HasFlag(args, "--preflight-qa");
                if (preflightQa)
                    Console.WriteLine("[Civil] --preflight-qa → margin, BOM gap, tape delta");
                // Mark repair opt-in only. Default = skip (manual props drawings have no magenta '?').
                bool enableMarkRepair = args != null && HasFlag(args, "--enable-mark-repair");
                bool wantRebuild = args != null && (HasFlag(args, "--legacy-rebuild") || HasFlag(args, "--rebuild"));
                bool wantPreserve = args != null && HasFlag(args, "--preserve-native-dims");
                if (wantRebuild && wantPreserve)
                {
                    Console.WriteLine("[Civil] ERROR: Cannot specify both --legacy-rebuild and --preserve-native-dims.");
                    return 1;
                }
                bool preserveNativeDims = !wantRebuild;
                bool rebarMesh = args != null && HasFlag(args, "--rebar-mesh");
                bool rebarMeshReplace = args != null && HasFlag(args, "--rebar-mesh-replace");
                if (rebarMeshReplace) rebarMesh = true;
                // --skip-mark-repair is the documented default; if both set, skip wins.
                if (args != null && HasFlag(args, "--skip-mark-repair"))
                    enableMarkRepair = false;
                int fitStage = 0;
                string fitStageRaw = FlagValue(args, "--fit-stage");
                if (!string.IsNullOrWhiteSpace(fitStageRaw))
                {
                    int parsed;
                    if (int.TryParse(fitStageRaw.Trim(), out parsed) && parsed >= 1 && parsed <= 5)
                        fitStage = parsed;
                    else
                        Console.WriteLine("[Civil] --fit-stage expects 1..5 (ignored: " + fitStageRaw + ")");
                }
                Console.WriteLine("[Civil] mark-repair=" + (enableMarkRepair ? "ON (--enable-mark-repair)" : "SKIP (default)"));
                if (fitStage > 0)
                    Console.WriteLine("[Civil] --fit-stage=" + fitStage + " (stops after investigation stage; inspect UI for '?')");
                Console.WriteLine("[Civil] dimension-strategy=" + (preserveNativeDims ? "NATIVE-FIRST (preserves associative dims; pass --legacy-rebuild to force rebuild)" : "LEGACY-REBUILD"));
                Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes? dimType =
                    Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                string dimTypeRaw = FlagValue(args, "--dim-type");
                if (!string.IsNullOrWhiteSpace(dimTypeRaw))
                {
                    switch (dimTypeRaw.Trim().ToLowerInvariant())
                    {
                        case "off":
                            dimType = null;
                            break;
                        case "relabs":
                            dimType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                            break;
                        case "allrelabove":
                            dimType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.AbsoluteWithAllRelativesAbove;
                            break;
                        case "usabs":
                            dimType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.USAbsolute;
                            break;
                        case "relative":
                            dimType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.Relative;
                            break;
                        default:
                            Console.WriteLine("[Civil] --dim-type expects relabs|allrelabove|usabs|relative|off (ignored: " + dimTypeRaw + ")");
                            break;
                    }
                }
                if (dimType.HasValue)
                    Console.WriteLine("[Civil] --dim-type " + dimType.Value
                        + (string.IsNullOrWhiteSpace(dimTypeRaw) ? " (default)" : "") + " on page-1 chains");
                else
                    Console.WriteLine("[Civil] --dim-type off (standard attribute file on page-1 chains)");
                string fixturesDir = FlagValue(args, "--fixtures");
                if (!string.IsNullOrWhiteSpace(fixturesDir))
                {
                    RegressionChecker.FixtureRoot = Path.GetFullPath(fixturesDir.Trim());
                    Console.WriteLine("[Civil] --fixtures " + RegressionChecker.FixtureRoot);
                }
                string runTag = FlagValue(args, "--run-tag");
                if (!string.IsNullOrWhiteSpace(runTag))
                    RegressionChecker.RunTag = runTag.Trim();
                bool logUnlistedEmbeds = args != null && HasFlag(args, "--log-unlisted-embeds");
                string labelTypes = FlagValue(args, "--label-types");
                PrecastDimensionPostProcessor.LabelTypes = string.IsNullOrWhiteSpace(labelTypes)
                    || !labelTypes.Trim().Equals("off", StringComparison.OrdinalIgnoreCase);
                Console.WriteLine("[Civil] --label-types " + (PrecastDimensionPostProcessor.LabelTypes ? "on" : "off"));
                PrecastDimensionPostProcessor.KeepNativeMarks = args != null && HasFlag(args, "--keep-native-marks");
				if (PrecastDimensionPostProcessor.KeepNativeMarks)
					Console.WriteLine("[Civil] --keep-native-marks (magenta '?' marks stay)");
				PrecastDimensionPostProcessor.PlacingDryRun = args != null && HasFlag(args, "--placing-dryrun");
				PrecastDimensionPostProcessor.PlacingRebuildOnly = args != null && HasFlag(args, "--placing-rebuild-only");
				PrecastDimensionPostProcessor.ShopDryRun = args != null && HasFlag(args, "--shop-dryrun");
				bool legacyShop = args != null && HasFlag(args, "--legacy-shop");
				if (legacyShop)
				{
					PrecastDimensionPostProcessor.ShopModelRebuildOnly = false;
					Console.WriteLine("[Civil] --legacy-shop (using legacy macro-based Sheet 1 dimension tiers)");
				}
				else
				{
					PrecastDimensionPostProcessor.ShopModelRebuildOnly = true;
					Console.WriteLine("[Civil] pure 3D model rebuild enabled for Sheet 1 (default)");
				}
				if (PrecastDimensionPostProcessor.ShopDryRun)
					Console.WriteLine("[Civil] --shop-dryrun (report only, Sheet 1 drawing unchanged)");
				PrecastDimensionPostProcessor.StageCensus = args != null && HasFlag(args, "--stage-census");
				PrecastDimensionPostProcessor.StageSnapshots = args != null && HasFlag(args, "--stage-snapshots");
				PrecastDimensionPostProcessor.CleanMarkRequested = cleanFirst;
				if (PrecastDimensionPostProcessor.PlacingDryRun)
					Console.WriteLine("[Civil] --placing-dryrun (report only, drawing unchanged)");
				if (PrecastDimensionPostProcessor.PlacingRebuildOnly)
					Console.WriteLine("[Civil] --placing-rebuild-only (skip purge, rebar placement, bill compare)");
				if (PrecastDimensionPostProcessor.StageCensus)
					Console.WriteLine("[Civil] --stage-census (write Export/stage_census.csv after macro and each stage)");
				if (PrecastDimensionPostProcessor.StageSnapshots)
					Console.WriteLine("[Civil] --stage-snapshots (export PDF per stage to Export/stages/NN_stagename.pdf)");
                PrecastDimensionPostProcessor.CoordProbeKeep = args != null && HasFlag(args, "--coord-probe-keep");
                PrecastDimensionPostProcessor.CoordProbeEnabled = PrecastDimensionPostProcessor.CoordProbeKeep
                    || (args != null && HasFlag(args, "--coord-probe"));
                PrecastDimensionPostProcessor.CoordCheckEnabled = PrecastDimensionPostProcessor.CoordProbeEnabled
                    || (args != null && HasFlag(args, "--coord-check"));
                StageTimer.LogCoordOverhead = PrecastDimensionPostProcessor.CoordCheckEnabled;
                if (PrecastDimensionPostProcessor.CoordCheckEnabled)
                    Console.WriteLine("[Civil] --coord-check on (log only; commits before every read-back)"
                        + (PrecastDimensionPostProcessor.CoordProbeEnabled ? "; calibration probe on" : "")
                        + (PrecastDimensionPostProcessor.CoordProbeKeep ? " (probe objects KEPT in the drawing)" : ""));
                string hcolType = FlagValue(args, "--hcol-type");
                if (!string.IsNullOrWhiteSpace(hcolType))
                {
                    bool hcolKnown = true;
                    switch (hcolType.Trim().ToLowerInvariant())
                    {
                        case "absolute":
                            PrecastDimensionPostProcessor.HeightColumnDimensionType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.Absolute;
                            break;
                        case "relative":
                            PrecastDimensionPostProcessor.HeightColumnDimensionType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.Relative;
                            break;
                        case "relabs":
                            PrecastDimensionPostProcessor.HeightColumnDimensionType = Tekla.Structures.Drawing.DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                            break;
                        default:
                            hcolKnown = false;
                            Console.WriteLine("[Civil] --hcol-type expects absolute|relative|relabs (ignored: " + hcolType + ")");
                            break;
                    }
                    if (hcolKnown)
                        Console.WriteLine("[Civil] --hcol-type " + PrecastDimensionPostProcessor.HeightColumnDimensionType + " on page-1 height columns");
                }
                int civilCode = new CivilDrawingBatchExtractor(tekla, baseDir, skipMacros, extractOnly, mark, selectedOnly, toRoot,
                    preflightQa, enableMarkRepair, fitStage, preserveNativeDims, rebarMesh, rebarMeshReplace)
                {
                    DimType = dimType,
                    DimTypeName = dimType.HasValue ? dimTypeRaw : null,
                    LogUnlistedEmbeds = logUnlistedEmbeds,
                    OnlySheet = onlySheet,
                    SkipPdf = skipPdf,
                    OnlySheetRecreate = cleanFirst && onlySheet > 0
                }.Run();

                // Always bind that wall's 4–6 role PDFs into one fabrication booklet
                // (same for --clean-mark recreate and --extract-only). Opt out: --no-booklet.
                bool noBooklet = args != null && (HasFlag(args, "--no-booklet") || HasFlag(args, "--skip-booklet"));
                if (!noBooklet && civilCode == 0)
                {
                    string civilRoot = Path.Combine(baseDir ?? ".", "Export", "CivilDrawings");
                    string outputRoot = toRoot
                        ? civilRoot
                        : Path.Combine(civilRoot, skipMacros ? CivilDrawingTypes.OpenApiFolder : CivilDrawingTypes.MacrosFolder);
                    Console.WriteLine("[Booklet] collating multi-page fabrication PDF from role sheets…");
                    using (StageTimer.Start("booklet", 0))
                        ProductionBookletCollator.Collate(baseDir, outputRoot, mark);
                }
                else if (!noBooklet && civilCode != 0)
                {
                    Console.WriteLine($"[Booklet] skipped due to non-zero exit code ({civilCode})");
                }
                else if (noBooklet)
                    Console.WriteLine("[Booklet] skipped (--no-booklet)");

                return civilCode;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Civil] {ex.Message}");
                return 1;
            }
        }

        static void RunInventory(Model tekla, string baseDir)
        {
            try
            {
                Console.WriteLine("[Inventory] DrawingHandler → drawings_inventory.json + .csv");
                new DrawingInventoryExtractor(tekla).Run(baseDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Inventory] {ex.Message}");
            }
        }

        static void RunDeep(Model tekla, string baseDir, bool selectedOnly)
        {
            try
            {
                var deep = new DeepDataExtractor(tekla);
                deep.Run(baseDir, selectedOnly);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Deep] {ex.Message}");
            }
        }

        static void RunDrawingJson(string baseDir, bool pdfOnly = false)
        {
            try
            {
                var dump = new DrawingJsonExtractor(baseDir);
                dump.Run(pdfOnly);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DrawingJSON] {ex.Message}");
            }
        }

        static void RunShopDrawings(Model tekla, string baseDir, string[] args)
        {
            try
            {
                string output = FlagValue(args, "--output")
                    ?? Path.Combine(baseDir, "Export", "CastUnitDrawings");
                bool upToDate = !HasFlag(args, "--all-status");
                bool failEmpty = !HasFlag(args, "--allow-empty-geometry");
                Console.WriteLine("[Shop] Precast piece tickets (Cast Unit drawings) → JSON/SVG/DXF/PDF");
                Console.WriteLine("[Shop] output " + output);
                new CastUnitShopDrawingExtractor(tekla, output, upToDate, failEmpty).Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Shop] {ex.Message}");
            }
        }

        /// <summary>
        /// --booklet-rebar combined|separate|auto and --booklet-hardware split|single|auto override
        /// the per-piece booklet plan (3/4/5 pages). Default auto: decided from model geometry.
        /// </summary>
        static void ApplyBookletOverrides(string[] args)
        {
            string rebar = FlagValue(args, "--booklet-rebar");
            if (string.Equals(rebar, "combined", StringComparison.OrdinalIgnoreCase))
                BookletPlanner.ForceRebarCombined = true;
            else if (string.Equals(rebar, "separate", StringComparison.OrdinalIgnoreCase))
                BookletPlanner.ForceRebarCombined = false;
            else if (!string.IsNullOrWhiteSpace(rebar) && !string.Equals(rebar, "auto", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine("[Civil] --booklet-rebar expects combined|separate|auto (ignored: " + rebar + ")");

            string hw = FlagValue(args, "--booklet-hardware");
            if (string.Equals(hw, "split", StringComparison.OrdinalIgnoreCase))
                BookletPlanner.ForceHardwareDetailPage = true;
            else if (string.Equals(hw, "single", StringComparison.OrdinalIgnoreCase))
                BookletPlanner.ForceHardwareDetailPage = false;
            else if (!string.IsNullOrWhiteSpace(hw) && !string.Equals(hw, "auto", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine("[Civil] --booklet-hardware expects split|single|auto (ignored: " + hw + ")");

            if (HasFlag(args, "--fixed-edge-caps"))
            {
                PrecastDimensionPostProcessor.FixedMeshEdgeCaps = true;
                Console.WriteLine("[Civil] --fixed-edge-caps (mesh edge chains 1 top / 1 bottom / 3 left / 2 right)");
            }

            if (BookletPlanner.ForceRebarCombined.HasValue || BookletPlanner.ForceHardwareDetailPage.HasValue)
                Console.WriteLine("[Civil] booklet override rebar=" + (rebar ?? "auto") + " hardware=" + (hw ?? "auto"));
        }

        static string FlagValue(string[] args, string flag)
        {
            if (args == null || string.IsNullOrWhiteSpace(flag)) return null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == null) continue;
                if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    return args[i + 1];
                if (args[i].StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))
                    return args[i].Substring(flag.Length + 1);
            }
            return null;
        }

        static void RunDrawingQa(Model tekla, string baseDir)
        {
            try
            {
                new ActiveDrawingQaExtractor(tekla).Run(baseDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DrawingQA] {ex.Message}");
            }
        }

        static void RunCastUnits(Model tekla, string baseDir)
        {
            try
            {
                new FloorWiseCastUnitExtractor(tekla).Run(baseDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[CastUnits] {ex.Message}");
            }
        }

        static void RunGad(Model tekla, string baseDir)
        {
            try
            {
                Console.WriteLine("[GAD] Tekla Open API → floor-wise GA JSON (members/grids/plan) + PDF...");
                if (!HasExistingGaDrawings())
                {
                    var parts = TeklaModelExtractor.ExtractAll(tekla);
                    new GaDrawingBuilder(tekla).CreateMissingFloorPlans(parts);
                }
                else
                {
                    Console.WriteLine("[GAD] GA sheets already exist — skipping recreate, extracting geometry.");
                }
                var ex = new FloorWiseDrawingExtractor(tekla, baseDir, Path.Combine("Export", "GAD"));
                ex.Run("GA");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[GAD] {ex.Message}");
            }
        }

        static bool HasExistingGaDrawings()
        {
            try
            {
                var handler = new Tekla.Structures.Drawing.DrawingHandler();
                if (handler == null || !handler.GetConnectionStatus()) return false;
                var en = handler.GetDrawings();
                while (en != null && en.MoveNext())
                {
                    if (en.Current is Tekla.Structures.Drawing.GADrawing)
                        return true;
                }
            }
            catch { /* optional */ }
            return false;
        }

        static void RunFloorWise(Model tekla, string baseDir)
        {
            try
            {
                Console.WriteLine("[FloorWise] Creating missing Assembly + Cast Unit drawings via DrawingHandler...");
                var parts = TeklaModelExtractor.ExtractAll(tekla);
                var gen = new DrawingGenerator();
                if (gen.IsConnected)
                {
                    gen.EnsureCreated(parts, DrawingKind.Assembly);
                    gen.EnsureCreated(parts, DrawingKind.CastUnit);
                }
                else
                {
                    Console.WriteLine("[FloorWise] DrawingHandler not connected — extracting whatever sheets already exist.");
                }

                var ex = new FloorWiseDrawingExtractor(tekla, baseDir);
                ex.Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FloorWise] {ex.Message}");
            }
        }

        static void RunCorrect(Model tekla, string baseDir, string[] args = null)
        {
            try
            {
                string mark = FlagValue(args, "--mark");
                var handler = new Tekla.Structures.Drawing.DrawingHandler();
                if (handler.GetConnectionStatus())
                {
                    string pdfDir = Path.Combine(baseDir, "Export", "CivilDrawings", "new with macros", "PDF");
                    bool enableMarkRepair = args != null && HasFlag(args, "--enable-mark-repair");
                    if (args != null && HasFlag(args, "--skip-mark-repair"))
                        enableMarkRepair = false;
                    int fitStage = 0;
                    string fitStageRaw = FlagValue(args, "--fit-stage");
                    if (!string.IsNullOrWhiteSpace(fitStageRaw)
                        && int.TryParse(fitStageRaw.Trim(), out int parsedStage)
                        && parsedStage >= 1 && parsedStage <= 5)
                        fitStage = parsedStage;
                    var precastPost = new PrecastDimensionPostProcessor(tekla, handler, pdfDir)
                    {
                        EnableMarkRepair = enableMarkRepair,
                        FitStage = fitStage
                    };
                    Console.WriteLine("[Correct] mark-repair=" + (enableMarkRepair ? "ON" : "SKIP (default)")
                        + (fitStage > 0 ? " fit-stage=" + fitStage : ""));

                    var active = handler.GetActiveDrawing();
                    if (active != null && (string.IsNullOrWhiteSpace(mark) || (active.Mark ?? "").IndexOf(mark, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        Console.WriteLine($"[Correct] Post-processing active UI drawing '{active.Mark}' ({active.Name})...");
                        precastPost.Fit(active);
                    }
                    else
                    {
                        var en = handler.GetDrawings();
                        var matched = new List<Tekla.Structures.Drawing.Drawing>();
                        while (en != null && en.MoveNext())
                        {
                            var d = en.Current;
                            if (d != null)
                            {
                                if (string.IsNullOrWhiteSpace(mark) || (d.Mark ?? "").IndexOf(mark, StringComparison.OrdinalIgnoreCase) >= 0)
                                    matched.Add(d);
                            }
                        }
                        Console.WriteLine($"[Correct] Found {matched.Count} drawing(s) for precast post-processing.");
                        foreach (var d in matched)
                        {
                            if (PrecastDimensionPostProcessor.IsHardwareShopSheet(d))
                            {
                                Console.WriteLine($"[Correct] Applying 7-tier precision dimensions to '{d.Mark}' ({d.Name})...");
                                precastPost.Fit(d);
                            }
                        }
                    }
                }
                var post = new DrawingPostProcessor(tekla);
                post.Run(baseDir, mark);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Correct] {ex.Message}");
            }
        }

        static void OpenDrawingInUi(Model tekla, string mark)
        {
            if (string.IsNullOrWhiteSpace(mark))
            {
                Console.WriteLine("[Open] Error: please specify --mark <piece> (e.g. dotnet run -- --open --mark P6-1)");
                return;
            }
            var handler = new Tekla.Structures.Drawing.DrawingHandler();
            if (!handler.GetConnectionStatus())
            {
                Console.WriteLine("[Open] DrawingHandler not connected. Open Tekla Structures with a model.");
                return;
            }
            var target = FindHardwareOrFirstDrawing(handler, mark);
            if (target != null)
            {
                try { handler.UpdateDrawing(target); } catch { }
                bool opened = handler.SetActiveDrawing(target, false);
                if (!opened) opened = handler.SetActiveDrawing(target, false, true);
                if (opened)
                    Console.WriteLine($"[Open] Success: Drawing '{target.Mark}' ({target.Name}) is now OPEN in Tekla Drawing Editor UI!");
                else
                    Console.WriteLine($"[Open] Failed to set drawing '{target.Mark}' active in Tekla UI.");
            }
            else
            {
                Console.WriteLine($"[Open] Drawing matching mark '{mark}' not found in Document Manager (Ctrl+L).");
            }
        }

        /// <summary>
        /// Task 1d: close matching drawing, reopen with showDrawing:true — no Fit. Operator checks '?' glyphs.
        /// SetActiveDrawing(Drawing, bool showDrawing) verified in Tekla.Structures.Drawing usage across this repo.
        /// </summary>
        static int ReopenDrawingShowTrue(Model tekla, string mark)
        {
            var handler = new Tekla.Structures.Drawing.DrawingHandler();
            if (!handler.GetConnectionStatus())
            {
                Console.WriteLine("[Reopen] DrawingHandler not connected.");
                return 3;
            }
            var target = FindHardwareOrFirstDrawing(handler, mark);
            if (target == null)
            {
                Console.WriteLine("[Reopen] no drawing for mark " + mark);
                return 4;
            }
            string piece = SheetRoleMap.PieceMark(mark ?? "piece");
            string path = Path.Combine(Directory.GetCurrentDirectory(), "Export", "CivilDrawings", "new with macros",
                "reopen_test_" + piece.Replace(' ', '_') + ".txt");
            try
            {
                try
                {
                    var active = handler.GetActiveDrawing();
                    if (active != null)
                    {
                        Console.WriteLine("[Reopen] closing active '" + (active.Mark ?? "") + "' (save=true)");
                        handler.CloseActiveDrawing(save: true);
                    }
                }
                catch (Exception ex) { Console.WriteLine("[Reopen] close: " + ex.Message); }

                try { handler.UpdateDrawing(target); } catch { }
                bool opened = false;
                try { opened = handler.SetActiveDrawing(target, showDrawing: true); }
                catch (Exception ex) { Console.WriteLine("[Reopen] SetActiveDrawing(true): " + ex.Message); }
                if (!opened)
                {
                    try { opened = handler.SetActiveDrawing(target, showDrawing: true, forceOpen: true); }
                    catch (Exception ex) { Console.WriteLine("[Reopen] SetActiveDrawing(true,force): " + ex.Message); }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("ReopenTest " + DateTime.UtcNow.ToString("o"));
                sb.AppendLine("drawing=" + (target.Mark ?? ""));
                sb.AppendLine("showDrawing=true");
                sb.AppendLine("opened=" + opened);
                sb.AppendLine("operatorAction=Inspect elevation for magenta '?'. Did glyphs change vs before reopen? (no other Fit)");
                sb.AppendLine("result=PENDING_OPERATOR");
                File.WriteAllText(path, sb.ToString());
                Console.WriteLine("[Reopen] opened=" + opened + " showDrawing=true → '" + (target.Mark ?? "") + "'");
                Console.WriteLine("[Reopen] wrote " + path);
                return opened ? 0 : 5;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[Reopen] " + ex.Message);
                return 1;
            }
        }

        static Tekla.Structures.Drawing.Drawing FindHardwareOrFirstDrawing(Tekla.Structures.Drawing.DrawingHandler handler, string mark)
        {
            Tekla.Structures.Drawing.Drawing first = null;
            Tekla.Structures.Drawing.Drawing hardware = null;
            var en = handler.GetDrawings();
            while (en != null && en.MoveNext())
            {
                var d = en.Current;
                if (d == null) continue;
                if ((d.Mark ?? "").IndexOf(mark ?? "", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (first == null) first = d;
                var role = SheetRoleMap.Resolve(d);
                if (role == SheetRole.Hardware || PrecastDimensionPostProcessor.IsHardwareShopSheet(d))
                    hardware = hardware ?? d;
            }
            return hardware ?? first;
        }

        static void RunDrawings(Model tekla, string baseDir, DrawingKind kind, bool correct = true)
        {
            Console.WriteLine($"\n[Drawings] Generating {kind} drawings + PDF export...");

            var drawGen = new DrawingGenerator();
            if (!drawGen.IsConnected)
            {
                Console.WriteLine("[Drawings] DrawingHandler is not connected. Open the model in Tekla and retry.");
                return;
            }

            var parts = TeklaModelExtractor.ExtractAll(tekla);
            Console.WriteLine($"[Drawings] {parts.Count} parts in model.");

            DrawingPostProcessor post = null;
            if (correct)
            {
                post = new DrawingPostProcessor(tekla);
                Console.WriteLine("[Drawings] CatA–CatG post-processor enabled (correct before PDF).");
            }

            string outDir = Path.Combine(baseDir, "drawings");
            var results = drawGen.GenerateAndExport(parts, kind, outDir, post);

            int created = results.Count(r => r.Created);
            int exported = results.Count(r => r.Exported);
            int failed = results.Count(r => !string.IsNullOrEmpty(r.Error) || (r.Created && !r.Exported));

            Console.WriteLine($"[Drawings] created={created}  pdf={exported}  failed={failed}  → {outDir}");
        }

        static void RunMenu(Model tekla, string baseDir)
        {
            while (true)
            {
                Console.Write("\n  Command: ");
                string input = (Console.ReadLine() ?? "").Trim();
                if (string.IsNullOrEmpty(input)) continue;

                string lower = input.ToLowerInvariant();
                if (lower == "exit" || lower == "quit")
                {
                    Console.WriteLine("  Bye!");
                    break;
                }

                if (lower == "help") { PrintHelp(); continue; }

                if (lower == "extract" || lower == "gt" || lower == "groundtruth")
                {
                    GroundTruthExtractor.Run(tekla, baseDir);
                    continue;
                }

                if (lower == "deep" || lower == "deep all")
                {
                    RunDeep(tekla, baseDir, selectedOnly: false);
                    continue;
                }

                if (lower == "deep selected")
                {
                    RunDeep(tekla, baseDir, selectedOnly: true);
                    continue;
                }

                if (lower == "civil skip-macros" || lower == "civil-drawings skip-macros")
                {
                    RunCivilDrawings(tekla, baseDir, new[] { "--skip-macros" });
                    continue;
                }

                if (lower == "civil all" || lower == "civil-drawings all" || lower == "civil-drawings --all")
                {
                    RunCivilDrawings(tekla, baseDir, new[] { "--all" });
                    continue;
                }

                if (lower == "civil selected" || lower == "civil-drawings selected"
                    || lower == "civil" || lower == "civil-drawings" || lower == "civil-extract")
                {
                    RunCivilDrawings(tekla, baseDir);
                    continue;
                }

                if (lower == "inventory" || lower == "drawings-inventory")
                {
                    RunInventory(tekla, baseDir);
                    continue;
                }

                if (lower == "shop-drawings" || lower == "cu-shop" || lower == "piece-ticket-drawings")
                {
                    RunShopDrawings(tekla, baseDir, new string[0]);
                    continue;
                }

                if (lower == "drawing-qa" || lower == "active-drawing" || lower == "qa-json" || lower == "qa")
                {
                    RunDrawingQa(tekla, baseDir);
                    continue;
                }

                if (lower == "cast-units" || lower == "cu-json" || lower == "piece-tickets" || lower == "floor-cast")
                {
                    RunCastUnits(tekla, baseDir);
                    continue;
                }

                if (lower == "gad" || lower == "ga" || lower == "ga-json")
                {
                    RunGad(tekla, baseDir);
                    continue;
                }

                if (lower == "floor" || lower == "floor-wise" || lower == "floorwise" || lower == "export-floor")
                {
                    RunFloorWise(tekla, baseDir);
                    continue;
                }

                if (lower == "correct" || lower == "fix" || lower == "post")
                {
                    RunCorrect(tekla, baseDir);
                    continue;
                }

                if (lower.StartsWith("correct ") || lower.StartsWith("fix "))
                {
                    string m = input.Substring(input.IndexOf(' ') + 1).Trim();
                    RunCorrect(tekla, baseDir, new[] { "--mark", m });
                    continue;
                }

                if (lower.StartsWith("delete ") || lower.StartsWith("clean "))
                {
                    string m = input.Substring(input.IndexOf(' ') + 1).Trim();
                    int left = DrawingSheetCleaner.DeleteByMark(m);
                    if (left > 0)
                        Console.WriteLine("[Delete] ERROR survivors remain");
                    continue;
                }

                if (lower.StartsWith("open "))
                {
                    string m = input.Substring(input.IndexOf(' ') + 1).Trim();
                    OpenDrawingInUi(tekla, m);
                    continue;
                }

                if (lower == "drawing-json" || lower == "dump" || lower == "json")
                {
                    RunDrawingJson(baseDir);
                    continue;
                }

                if (lower == "drawings" || lower == "drawings assembly" || lower == "pdf")
                {
                    RunDrawings(tekla, baseDir, DrawingKind.Assembly);
                    continue;
                }

                if (lower == "drawings single" || lower == "drawings part")
                {
                    RunDrawings(tekla, baseDir, DrawingKind.SinglePart);
                    continue;
                }

                if (lower == "drawings cast" || lower == "drawings cu")
                {
                    RunDrawings(tekla, baseDir, DrawingKind.CastUnit);
                    continue;
                }

                Console.WriteLine("  Unknown command. Type help.");
            }
        }

        static DrawingKind ParseKind(string[] args)
        {
            string kind = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].Equals("--kind", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    kind = args[i + 1];
                else if (args[i].StartsWith("--kind=", StringComparison.OrdinalIgnoreCase))
                    kind = args[i].Substring("--kind=".Length);
                else if (args[i].StartsWith("--drawings=", StringComparison.OrdinalIgnoreCase))
                    kind = args[i].Substring("--drawings=".Length);
            }

            switch ((kind ?? "assembly").Trim().ToLowerInvariant())
            {
                case "single":
                case "part":
                case "singlepart":
                case "w":
                    return DrawingKind.SinglePart;
                case "cast":
                case "cu":
                case "castunit":
                    return DrawingKind.CastUnit;
                default:
                    return DrawingKind.Assembly;
            }
        }

        static bool HasFlag(string[] args, string flag)
        {
            return args != null && args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        }

        static string ResolveBaseDir(string[] args)
        {
            foreach (var arg in args)
            {
                if (arg.StartsWith("--")) continue;
                if (Directory.Exists(arg))
                    return Path.GetFullPath(arg);
            }

            return Directory.GetCurrentDirectory();
        }

        static void PrintBanner()
        {
            Console.WriteLine("  ╔══════════════════════════════════════════════════════════╗");
            Console.WriteLine("  ║  Tekla 2D Pipeline  —  Ground Truth + Drawing Export    ║");
            Console.WriteLine("  ║  ModelReader → Extract → Drawings → PDF                 ║");
            Console.WriteLine("  ╚══════════════════════════════════════════════════════════╝");
            Console.WriteLine();
        }

        static void PrintHelp()
        {
            Console.WriteLine();
            Console.WriteLine("  Commands:");
            Console.WriteLine("    extract                 write ground_truth.json + .csv");
            Console.WriteLine("    deep                    steel / precast / RCC JSON (local CS)");
            Console.WriteLine("    deep selected           same, but only objects selected in Tekla");
            Console.WriteLine("    civil-drawings          macros on Tekla selection → Export/CivilDrawings/new with macros");
            Console.WriteLine("    civil-drawings all      FULL model macros (crash risk) → Export/CivilDrawings/new with macros");
            Console.WriteLine("    civil-drawings skip-macros   Open API create+extract (selection) → Export/CivilDrawings/WithoutMacros");
            Console.WriteLine("    inventory               all drawings → drawings_inventory.json + .csv");
            Console.WriteLine("    shop-drawings           all Cast Unit piece tickets → JSON/SVG/DXF/PDF");
            Console.WriteLine("    drawing-qa              active CU/Assembly drawing → title/BOM/dims/marks JSON");
            Console.WriteLine("    cast-units              Model API floor-wise CU/Assembly JSON (piece tickets)");
            Console.WriteLine("    gad                     GA drawings only → Export/GAD (floor-wise JSON+PDF)");
            Console.WriteLine("    floor-wise              group by FLOOR/Z, PDF + deep 2D JSON");
            Console.WriteLine("    correct                 CatA–CatG DrawingHandler post-processor");
            Console.WriteLine("    drawing-json            dump all drawing types → JSON + readable TXT");
            Console.WriteLine("    drawings                Assembly drawings + PDFs");
            Console.WriteLine("    drawings single         Single-Part drawings + PDFs");
            Console.WriteLine("    drawings cast           Cast Unit drawings + PDFs");
            Console.WriteLine("    help | exit");
            Console.WriteLine();
            Console.WriteLine("  CLI flags:");
            Console.WriteLine("    --extract");
            Console.WriteLine("    --deep [--selected]");
            Console.WriteLine("    --drawing-json          Tekla sheets + PDF text/coords");
            Console.WriteLine("    --pdf-only              only parse drawings\\*.pdf");
            Console.WriteLine("    --civil-drawings        PG1/PG2/BM_SET on the Tekla selection → Export/CivilDrawings/new with macros");
            Console.WriteLine("    --civil-drawings --all  FULL WALL/COLUMN/BEAM model (crash risk); must be explicit");
            Console.WriteLine("    --civil-drawings --mark W10-50   one piece (smoke) then extract");
            Console.WriteLine("    --civil-drawings --mark W10-50 --clean-mark   delete that piece's old sheets first");
            Console.WriteLine("    --sections-on-page1 on|off   default off: park section/3D off the hardware sheet");
            Console.WriteLine("    --only-sheet <1-4>      fit one sheet (1 hardware, 2 placing, 3 table, 4 sections)");
            Console.WriteLine("    --skip-pdf              fit and log, do not print PDF or DWG");
            Console.WriteLine("    --civil-drawings --extract-only  extract selected existing CU sheets (add --all to resume whole model)");
            Console.WriteLine("    --civil-drawings --extract-only --all --to-root   Sep-2 layout → Export/CivilDrawings/PDF");
            Console.WriteLine("    --rebar-mesh            opt-in mesh on parts that have no bars yet");
            Console.WriteLine("    --rebar-mesh-replace    with --rebar-mesh, delete existing bars first");
            Console.WriteLine("    --dim-type <t>          page-1 chains: relabs (default) | allrelabove | usabs | relative | off");
            Console.WriteLine("                            (page 1 also copied to <stem>__dimtype-<t>.pdf)");
            Console.WriteLine("    --fixtures <dir>        regression fixtures root (default: tests/regression found upward)");
            Console.WriteLine("    --run-tag <tag>         'run' column in regression_scores.csv (e.g. run1-baseline)");
            Console.WriteLine("    --placing-dryrun        report model chains, do not change the placing sheet");
            Console.WriteLine("    --placing-rebuild-only  rebuild END 2 and VIEW A, skip the slow placing stages");
            Console.WriteLine("    --stage-census          log and write Export/stage_census.csv after macro and each stage");
            Console.WriteLine("    --stage-snapshots       export PDF per stage into Export/stages/NN_stagename.pdf");
            Console.WriteLine("    --log-unlisted-embeds   log model embeds whose family is not on the sheet BOM");
            Console.WriteLine("    --coord-check           [CoordCheck] coordinate/unit diagnostic + coordcheck_<runtag>.csv (log only)");
            Console.WriteLine("    --coord-probe           with --coord-check: one calibration probe (scratch views, deleted again)");
            Console.WriteLine("    --coord-probe-keep      like --coord-probe but keeps probe sets + reference lines for the PDF");
            Console.WriteLine("    --hcol-type <t>         page-1 height columns: absolute (default) | relative | relabs");
            Console.WriteLine("    (civil) preflight_<piece>.log in PDF folder: bent-bar shape/pin/legs, BBS qty, [RowClosure]");
            Console.WriteLine("    (civil) qmarks_<piece>.log: '?' marks/texts + magenta symbols with model object (log only)");
            Console.WriteLine("    (civil) [Regression] lines in preflight_<piece>.log + regression_scores.csv: page-1 rows vs fixture");
            Console.WriteLine("    (after civil) auto booklet: P22-132.<mark>.Rev 2.pdf from _-_1…_-_4 sheets; --no-booklet to skip");
            Console.WriteLine("    --skip-mark-repair      default: Fit does NOT rewrite marks (safe; manual drawings have no '?')");
            Console.WriteLine("    --enable-mark-repair    opt-in: run RepairBrokenPartMarks (TextElement rewrite)");
            Console.WriteLine("    --fit-stage 1..5        Task1b: stop Fit after stage; inspect UI for magenta '?'");
            Console.WriteLine("    --dump-mark-attrs       rich Mark.Attributes dump for hardware sheet (--mark)");
            Console.WriteLine("    --reopen-drawing        close+open with showDrawing:true (Task1d glyph test)");
            Console.WriteLine("    --preflight-qa          margin ≥ 15 mm, BOM gap ≥ 10 mm, tape delta ≤ 0.1 mm");
            Console.WriteLine("    --html-only             rebuild Export/CivilDrawings/index.html + manifest.json");
            Console.WriteLine("    --inventory             all drawings → drawings_inventory.json + .csv");
            Console.WriteLine("    --shop-drawings         all up-to-date Cast Unit shop drawings (contours)");
            Console.WriteLine("    --output <dir>          shop-drawing export folder");
            Console.WriteLine("    --drawing-qa            active CU/Assembly drawing QA JSON → model folder");
            Console.WriteLine("    --cast-units            Model API floor-wise CU/Assembly JSON → model folder");
            Console.WriteLine("    --gad                   Tekla Open API GADrawing JSON + PDF, floor-wise");
            Console.WriteLine("    --floor-wise            Export/<floor>/*.pdf + floor_wise.json");
            Console.WriteLine("    --correct               fix existing drawings (CatA–CatG)");
            Console.WriteLine("    --drawings [--kind assembly|single|cast]  (auto-corrects before PDF)");
            Console.WriteLine();
            Console.WriteLine("  Before --drawings: run Numbering (modified objects) in Tekla.");
        }
    }
}
