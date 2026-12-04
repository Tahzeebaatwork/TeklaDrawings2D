using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Tekla.Structures.Geometry3d;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// Model facts that decide how many pages a precast booklet needs.
    /// Read once per piece, before any sheet is created.
    /// </summary>
    public sealed class BookletMetrics
    {
        public string Piece = "";
        public double LengthMm;
        public double HeightMm;
        public double ThicknessMm;
        /// <summary>Distinct hardware / embed marks in the cast unit (one hardware chain row each).</summary>
        public int HardwareMarks;
        /// <summary>Distinct straight bar keys (size + length) running along the panel length. Section A-A shows one chain per key per side.</summary>
        public int HorizontalStraightKeys;
        /// <summary>Distinct straight bar keys running along the panel height. The plan view shows one row per key.</summary>
        public int VerticalStraightKeys;
        /// <summary>Distinct bar bending schedule rows (bent marks + straight keys).</summary>
        public int BbsRows;
        public bool Measured;
        public string Note = "";
    }

    /// <summary>
    /// Page layout of one piece's booklet. The engineer packages (P22-132 Rev 2) are
    /// hardware pages (1 or 2) + rebar pages (1 or 2) + BBS (1):
    /// W10-78 = 1+1+1, W10-26 = 1+2+1, W10-47 = 2+2+1.
    /// </summary>
    public sealed class BookletPlan
    {
        public string Piece = "";
        /// <summary>Hardware 3D / sections / details / plan go on their own page after the hardware elevation.</summary>
        public bool HardwareDetailPage;
        /// <summary>Placing elevation, rebar section A-A and plan view share one page (3-page style).</summary>
        public bool RebarCombined;
        /// <summary>Elevation scale for the placing sheet.</summary>
        public int PlacingScale = 30;
        public int BbsPagesNeeded = 1;
        public BookletMetrics Metrics;
        public string Reason = "";
        public bool Forced;

        public IReadOnlyList<SheetRole> Pages
        {
            get
            {
                var p = new List<SheetRole> { SheetRole.Hardware };
                if (HardwareDetailPage) p.Add(SheetRole.HardwareDetail);
                p.Add(SheetRole.Placing);
                if (!RebarCombined) p.Add(SheetRole.Sections);
                p.Add(SheetRole.BbsTable);
                return p;
            }
        }

        public int PageCount => Pages.Count;

        /// <summary>1-based booklet page (= Document Manager sheet suffix) for a role, or 0 when the plan has no such page.</summary>
        public int SheetNumber(SheetRole role)
        {
            var pages = Pages;
            for (int i = 0; i < pages.Count; i++)
                if (pages[i] == role) return i + 1;
            return 0;
        }

        public SheetRole RoleAt(int sheetNumber)
        {
            var pages = Pages;
            if (sheetNumber >= 1 && sheetNumber <= pages.Count) return pages[sheetNumber - 1];
            if (sheetNumber > pages.Count && sheetNumber <= SheetRoleMap.MaxSheetCount) return SheetRole.Overflow;
            return SheetRole.Unknown;
        }

        public string Describe()
        {
            return Piece + " pages=" + PageCount.ToString(CultureInfo.InvariantCulture)
                + " [" + string.Join(", ", Pages.Select(r => r.ToString())) + "]"
                + " placing=1:" + PlacingScale.ToString(CultureInfo.InvariantCulture)
                + (Forced ? " (forced)" : "")
                + " reason=" + Reason;
        }
    }

    /// <summary>
    /// Sheet positions (paper mm, view centers) for the 3-page placing sheet: elevation upper left,
    /// VIEW A to its right, END 2 / plan view under the elevation (W10-78 page 2).
    /// </summary>
    public sealed class CombinedPlacingLayout
    {
        public double ElevCenterX, ElevCenterY;
        public double SectionCenterX, SectionCenterY;
        public double PlanCenterX, PlanCenterY;
        public double ElevLeft, ElevRight, ElevTop, ElevBottom;

        public static CombinedPlacingLayout Compute(BookletPlan plan, double lengthMm, double heightMm, int scale,
            double elevLeft, double sheetHeight, double bomLeft)
        {
            const double border = 13.0;
            double sc = Math.Max(1, scale);
            BookletMetrics m = plan?.Metrics ?? new BookletMetrics();
            double len = lengthMm > 1.0 ? lengthMm : m.LengthMm;
            double hgt = heightMm > 1.0 ? heightMm : m.HeightMm;
            double tp = (m.ThicknessMm > 1.0 ? m.ThicknessMm : 254.0) / sc;
            double sheetH = sheetHeight > 1.0 ? sheetHeight : 279.4;
            double bom = bomLeft > 1.0 ? bomLeft : 345.0;
            var c = new CombinedPlacingLayout();
            double elevW = len / sc;
            double elevH = hgt / sc;
            c.ElevLeft = elevLeft;
            c.ElevRight = elevLeft + elevW;
            c.ElevTop = sheetH - border - BookletPlanner.PlacingTopBandMm;
            c.ElevBottom = c.ElevTop - elevH;
            c.ElevCenterX = elevLeft + elevW / 2.0;
            c.ElevCenterY = c.ElevTop - elevH / 2.0;

            int rowsAbove = (Math.Max(1, m.VerticalStraightKeys) + 1) / 2;
            c.PlanCenterX = c.ElevCenterX;
            c.PlanCenterY = c.ElevBottom - 15.0 - rowsAbove * BookletPlanner.PlanRowPitchMm - tp / 2.0;

            int hChains = Math.Max(1, m.HorizontalStraightKeys);
            double chainBand = hChains * BookletPlanner.SectionChainPitchMm;
            const double rightEdgeChains = 30.0;
            double want = c.ElevRight + rightEdgeChains + 15.0 + chainBand + tp / 2.0;
            double max = bom - 10.0 - chainBand - tp / 2.0;
            c.SectionCenterX = Math.Min(want, max);
            c.SectionCenterY = c.ElevCenterY;
            return c;
        }

        public string Describe()
        {
            return "elev=(" + F(ElevLeft) + ".." + F(ElevRight) + ", " + F(ElevBottom) + ".." + F(ElevTop) + ")"
                + " viewA=(" + F(SectionCenterX) + "," + F(SectionCenterY) + ")"
                + " end2=(" + F(PlanCenterX) + "," + F(PlanCenterY) + ")";
        }

        private static string F(double v)
        {
            return v.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Decides the booklet layout per piece from model geometry. All widths are paper mm on
    /// an ANSI B 11x17 sheet. Constants were measured from the P22-132 engineer PDFs
    /// (W10-78 / W10-26 / W10-47).
    /// </summary>
    public static class BookletPlanner
    {
        /// <summary>Drawable width from the inner border to the BOM / title column (~13 mm to ~358 mm).</summary>
        public const double CanvasWidthMm = 345.0;
        /// <summary>Drawable height inside the border (~13 mm to ~266 mm).</summary>
        public const double CanvasHeightMm = 253.0;

        // Hardware page (always 1:75 in the engineer set).
        public const int HardwareScale = 75;
        public const double HardwareChainPitchMm = 10.0;
        public const double HardwareLabelBandMm = 25.0;
        /// <summary>Room the 3D / A-A / detail column needs right of the hardware elevation. W10-26 had ~143 mm, W10-47 ~65 mm.</summary>
        public const double MinHardwareDetailBandMm = 100.0;

        // Placing page.
        /// <summary>Left + right edge chains (about 5 bent-bar chains at ~10.4 mm) plus their label boxes.</summary>
        public const double PlacingEdgeChainBandMm = 62.0;
        public const double PlacingViewGapMm = 20.0;
        public const double SectionChainPitchMm = 9.5;
        public const double PlanRowPitchMm = 9.5;
        public const double PlacingTopBandMm = 58.0;
        /// <summary>Scales the engineer uses for the mesh elevation when it has the page to itself.</summary>
        public static readonly int[] SeparatePlacingScales = { 30, 35, 40, 50, 60, 75, 100 };
        /// <summary>3-page style keeps the elevation readable: never coarser than 1:50.</summary>
        public static readonly int[] CombinedPlacingScales = { 40, 50 };
        public const int BbsRowsPerPage = 40;

        /// <summary>--booklet-rebar combined|separate overrides the rebar decision for every piece.</summary>
        public static bool? ForceRebarCombined { get; set; }
        /// <summary>--booklet-hardware split|single overrides the hardware decision for every piece.</summary>
        public static bool? ForceHardwareDetailPage { get; set; }

        private static readonly Dictionary<string, BookletPlan> _cache =
            new Dictionary<string, BookletPlan>(StringComparer.OrdinalIgnoreCase);

        public static void Clear()
        {
            lock (_cache) _cache.Clear();
        }

        public static BookletPlan TryGetCached(string pieceMark)
        {
            string p = SheetRoleMap.PieceMark(pieceMark ?? "");
            if (string.IsNullOrWhiteSpace(p)) return null;
            lock (_cache)
                return _cache.TryGetValue(p, out var plan) ? plan : null;
        }

        /// <summary>Plan for a main part. Measured once per piece and cached for the process.</summary>
        public static BookletPlan For(TSModel.Model model, TSModel.Part main, string pieceMark = null)
        {
            if (main == null) return null;
            // Only wall / column cast units get the PG1/PG2/PG3 booklet. Beams keep BM_SET numbering.
            string kind = "";
            try { kind = CivilDrawingSupport.MemberKind(main) ?? ""; } catch { }
            if (!kind.Equals("WALL", StringComparison.OrdinalIgnoreCase) && !kind.Equals("COLUMN", StringComparison.OrdinalIgnoreCase))
                return null;
            string piece = SheetRoleMap.PieceMark(pieceMark ?? CivilDrawingSupport.PieceMark(main, null) ?? "");
            if (!string.IsNullOrWhiteSpace(piece))
            {
                var cached = TryGetCached(piece);
                if (cached != null) return cached;
            }
            BookletMetrics m = Measure(model, main);
            m.Piece = piece;
            BookletPlan plan = Classify(m);
            if (!string.IsNullOrWhiteSpace(piece))
                lock (_cache) _cache[piece] = plan;
            Console.WriteLine("[Booklet] plan " + plan.Describe());
            return plan;
        }

        /// <summary>Pure decision from metrics. No Tekla calls, so it can be checked offline.</summary>
        public static BookletPlan Classify(BookletMetrics m)
        {
            var plan = new BookletPlan { Piece = m?.Piece ?? "", Metrics = m };
            var why = new StringBuilder();
            if (m == null || m.LengthMm <= 1.0)
            {
                plan.HardwareDetailPage = false;
                plan.RebarCombined = false;
                plan.PlacingScale = 30;
                plan.Reason = "no geometry: default 4-page";
                ApplyForces(plan);
                return plan;
            }

            // Hardware: elevation at 1:75 + one vertical chain per hardware mark (+ overall) + label band.
            int hwChains = Math.Max(1, m.HardwareMarks + 1);
            double hwBlock = m.LengthMm / HardwareScale + hwChains * HardwareChainPitchMm + HardwareLabelBandMm;
            double detailBand = CanvasWidthMm - hwBlock;
            plan.HardwareDetailPage = detailBand < MinHardwareDetailBandMm;
            why.Append("hwBlock=").Append(F(hwBlock)).Append(" detailBand=").Append(F(detailBand))
                .Append(plan.HardwareDetailPage ? "<" : ">=").Append(F(MinHardwareDetailBandMm));

            // Rebar: try the 3-page layout (elevation + A-A right + plan below) at 1:40 then 1:50.
            int combinedScale = 0;
            double combinedW = 0, combinedH = 0;
            foreach (int s in CombinedPlacingScales)
            {
                CombinedExtents(m, s, out double w, out double h);
                combinedW = w;
                combinedH = h;
                if (w <= CanvasWidthMm && h <= CanvasHeightMm)
                {
                    combinedScale = s;
                    break;
                }
            }
            plan.RebarCombined = combinedScale > 0;
            why.Append(" combinedW=").Append(F(combinedW)).Append(" combinedH=").Append(F(combinedH));
            if (plan.RebarCombined)
            {
                plan.PlacingScale = combinedScale;
                why.Append(" fits@1:").Append(combinedScale.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                plan.PlacingScale = SeparateScale(m.LengthMm);
                why.Append(" separate@1:").Append(plan.PlacingScale.ToString(CultureInfo.InvariantCulture));
            }

            plan.BbsPagesNeeded = Math.Max(1, (m.BbsRows + BbsRowsPerPage - 1) / BbsRowsPerPage);
            if (plan.BbsPagesNeeded > 1)
                why.Append(" bbsRows=").Append(m.BbsRows.ToString(CultureInfo.InvariantCulture)).Append(" (needs >1 BBS page; one table sheet is generated)");
            if (!m.Measured)
                why.Append(" metrics-partial:").Append(m.Note);
            plan.Reason = why.ToString();
            ApplyForces(plan);
            return plan;
        }

        /// <summary>Paper extents of the 3-page placing layout at scale s.</summary>
        public static void CombinedExtents(BookletMetrics m, int s, out double width, out double height)
        {
            double sc = Math.Max(1, s);
            double t = m.ThicknessMm > 1.0 ? m.ThicknessMm : 254.0;
            width = m.LengthMm / sc + PlacingEdgeChainBandMm + PlacingViewGapMm
                + t / sc + 2.0 * Math.Max(1, m.HorizontalStraightKeys) * SectionChainPitchMm;
            height = PlacingTopBandMm + m.HeightMm / sc + PlacingViewGapMm
                + t / sc + Math.Max(1, m.VerticalStraightKeys) * PlanRowPitchMm + 10.0;
        }

        /// <summary>Finest engineer scale where the mesh elevation and its edge chains fit the canvas.</summary>
        public static int SeparateScale(double lengthMm)
        {
            double len = lengthMm > 1.0 ? lengthMm : 9000.0;
            foreach (int s in SeparatePlacingScales)
            {
                if (len / s + PlacingEdgeChainBandMm <= CanvasWidthMm)
                    return s;
            }
            return SeparatePlacingScales[SeparatePlacingScales.Length - 1];
        }

        private static void ApplyForces(BookletPlan plan)
        {
            if (ForceRebarCombined.HasValue && ForceRebarCombined.Value != plan.RebarCombined)
            {
                plan.RebarCombined = ForceRebarCombined.Value;
                plan.PlacingScale = plan.RebarCombined
                    ? CombinedPlacingScales[CombinedPlacingScales.Length - 1]
                    : SeparateScale(plan.Metrics?.LengthMm ?? 0.0);
                plan.Forced = true;
            }
            if (ForceHardwareDetailPage.HasValue && ForceHardwareDetailPage.Value != plan.HardwareDetailPage)
            {
                plan.HardwareDetailPage = ForceHardwareDetailPage.Value;
                plan.Forced = true;
            }
        }

        /// <summary>
        /// Reads size, hardware marks, and straight bar directions in the part's own coordinate
        /// system. Restores the caller's work plane.
        /// </summary>
        public static BookletMetrics Measure(TSModel.Model model, TSModel.Part main)
        {
            var m = new BookletMetrics();
            if (main == null) return m;
            var notes = new List<string>();
            try { main.GetReportProperty("LENGTH", ref m.LengthMm); } catch { }
            try { main.GetReportProperty("HEIGHT", ref m.HeightMm); } catch { }
            try { main.GetReportProperty("WIDTH", ref m.ThicknessMm); } catch { }

            TSModel.WorkPlaneHandler wph = null;
            TSModel.TransformationPlane previous = null;
            try
            {
                wph = (model ?? new TSModel.Model()).GetWorkPlaneHandler();
                previous = wph.GetCurrentTransformationPlane();
                wph.SetCurrentTransformationPlane(new TSModel.TransformationPlane(main.GetCoordinateSystem()));
            }
            catch (Exception ex)
            {
                notes.Add("workplane:" + ex.Message);
                wph = null;
            }

            try
            {
                // Local axes: thickness = smallest solid extent; length = extent closest to LENGTH.
                Vector lengthAxis = new Vector(1, 0, 0);
                Vector heightAxis = new Vector(0, 1, 0);
                try
                {
                    TSModel.Solid solid = main.GetSolid();
                    if (solid != null)
                    {
                        double[] ext =
                        {
                            Math.Abs(solid.MaximumPoint.X - solid.MinimumPoint.X),
                            Math.Abs(solid.MaximumPoint.Y - solid.MinimumPoint.Y),
                            Math.Abs(solid.MaximumPoint.Z - solid.MinimumPoint.Z),
                        };
                        int thin = 0;
                        for (int i = 1; i < 3; i++) if (ext[i] < ext[thin]) thin = i;
                        int a = (thin + 1) % 3, b = (thin + 2) % 3;
                        int len = ext[a] >= ext[b] ? a : b;
                        if (m.LengthMm > 1.0)
                            len = Math.Abs(ext[a] - m.LengthMm) <= Math.Abs(ext[b] - m.LengthMm) ? a : b;
                        int hgt = len == a ? b : a;
                        lengthAxis = Axis(len);
                        heightAxis = Axis(hgt);
                        if (m.LengthMm <= 1.0) m.LengthMm = ext[len];
                        if (m.HeightMm <= 1.0) m.HeightMm = ext[hgt];
                        if (m.ThicknessMm <= 1.0) m.ThicknessMm = ext[thin];
                    }
                }
                catch (Exception ex) { notes.Add("solid:" + ex.Message); }

                m.HardwareMarks = CountHardwareMarks(main, notes);
                CountRebar(main, lengthAxis, heightAxis, m, notes);
            }
            finally
            {
                if (wph != null && previous != null)
                {
                    try { wph.SetCurrentTransformationPlane(previous); } catch { }
                }
            }
            m.Measured = notes.Count == 0;
            m.Note = string.Join("; ", notes);
            Console.WriteLine("[Booklet] metrics L=" + F(m.LengthMm) + " H=" + F(m.HeightMm) + " T=" + F(m.ThicknessMm)
                + " hardwareMarks=" + m.HardwareMarks.ToString(CultureInfo.InvariantCulture)
                + " horizStraight=" + m.HorizontalStraightKeys.ToString(CultureInfo.InvariantCulture)
                + " vertStraight=" + m.VerticalStraightKeys.ToString(CultureInfo.InvariantCulture)
                + " bbsRows=" + m.BbsRows.ToString(CultureInfo.InvariantCulture)
                + (notes.Count > 0 ? " notes=" + m.Note : ""));
            return m;
        }

        private static Vector Axis(int i)
        {
            return i == 0 ? new Vector(1, 0, 0) : (i == 1 ? new Vector(0, 1, 0) : new Vector(0, 0, 1));
        }

        private static int CountHardwareMarks(TSModel.Part main, List<string> notes)
        {
            var marks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                TSModel.Assembly asm = main.GetAssembly();
                ArrayList secondaries = asm?.GetSecondaries();
                if (secondaries == null) return 0;
                foreach (object o in secondaries)
                {
                    if (!(o is TSModel.Part p)) continue;
                    string mark = "";
                    try { p.GetReportProperty("ASSEMBLY_POS", ref mark); } catch { }
                    if (string.IsNullOrWhiteSpace(mark))
                        try { p.GetReportProperty("PART_POS", ref mark); } catch { }
                    if (string.IsNullOrWhiteSpace(mark)) continue;
                    string mat = "";
                    try { mat = p.Material?.MaterialString ?? ""; } catch { }
                    // Concrete pours / formliners are not hardware rows.
                    if (mat.IndexOf("CONC", StringComparison.OrdinalIgnoreCase) >= 0
                        || mat.StartsWith("C", StringComparison.OrdinalIgnoreCase) && mat.IndexOf("/", StringComparison.Ordinal) > 0)
                        continue;
                    marks.Add(mark.Trim());
                }
            }
            catch (Exception ex) { notes.Add("hardware:" + ex.Message); }
            return marks.Count;
        }

        private static void CountRebar(TSModel.Part main, Vector lengthAxis, Vector heightAxis, BookletMetrics m, List<string> notes)
        {
            var horiz = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var vert = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var bbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                TSModel.ModelObjectEnumerator en = main.GetReinforcements();
                while (en != null && en.MoveNext())
                {
                    if (!(en.Current is TSModel.Reinforcement reinf)) continue;
                    ArrayList geoms = null;
                    try { geoms = reinf.GetRebarGeometries(false); } catch { }
                    if (geoms == null || geoms.Count == 0) continue;
                    var g0 = geoms[0] as TSModel.RebarGeometry;
                    ArrayList pts = g0?.Shape?.Points;
                    if (pts == null || pts.Count < 2) continue;

                    string size = "";
                    try { reinf.GetReportProperty("SIZE", ref size); } catch { }
                    size = (size ?? "").Trim();
                    string pos = "";
                    try { reinf.GetReportProperty("REBAR_POS", ref pos); } catch { }
                    pos = (pos ?? "").Trim();

                    Point first = pts[0] as Point;
                    Point last = pts[pts.Count - 1] as Point;
                    if (first == null || last == null) continue;
                    bool straight = IsStraight(pts);
                    if (!straight)
                    {
                        bbs.Add("B:" + (pos.Length > 0 ? pos : size + "#" + reinf.Identifier.ID.ToString(CultureInfo.InvariantCulture)));
                        continue;
                    }
                    var d = new Vector(last.X - first.X, last.Y - first.Y, last.Z - first.Z);
                    double len = d.GetLength();
                    if (len < 1.0) continue;
                    string key = size + "-" + Math.Round(len / 10.0).ToString("0", CultureInfo.InvariantCulture);
                    bbs.Add("S:" + key);
                    double along = Math.Abs(d.Dot(lengthAxis)) / len;
                    double up = Math.Abs(d.Dot(heightAxis)) / len;
                    // Short trim bars around openings are not section chains / plan rows.
                    if (along >= 0.9 && len >= 0.25 * Math.Max(1.0, m.LengthMm)) horiz.Add(key);
                    else if (up >= 0.9 && len >= 0.25 * Math.Max(1.0, m.HeightMm)) vert.Add(key);
                }
            }
            catch (Exception ex) { notes.Add("rebar:" + ex.Message); }
            m.HorizontalStraightKeys = horiz.Count;
            m.VerticalStraightKeys = vert.Count;
            m.BbsRows = bbs.Count;
        }

        private static bool IsStraight(ArrayList pts)
        {
            if (pts.Count == 2) return true;
            Point a = pts[0] as Point;
            Point b = pts[pts.Count - 1] as Point;
            if (a == null || b == null) return false;
            var ab = new Vector(b.X - a.X, b.Y - a.Y, b.Z - a.Z);
            double len = ab.GetLength();
            if (len < 1.0) return false;
            foreach (object o in pts)
            {
                if (!(o is Point p)) continue;
                var ap = new Vector(p.X - a.X, p.Y - a.Y, p.Z - a.Z);
                double dev = ap.Cross(ab).GetLength() / len;
                if (dev > 5.0) return false;
            }
            return true;
        }

        /// <summary>
        /// --booklet-selftest: classify the P22-132 reference walls from metrics read off the engineer
        /// PDFs and compare with their real page layout. No Tekla connection needed.
        /// </summary>
        public static bool SelfTest()
        {
            var cases = new[]
            {
                // piece, L, H, T, hardware BOM rows, horizontal / vertical straight keys (from BBS + sections), expected pages, placing scale
                (new BookletMetrics { Piece = "W10-78", LengthMm = 5120, HeightMm = 3475, ThicknessMm = 254, HardwareMarks = 8, HorizontalStraightKeys = 7, VerticalStraightKeys = 6, BbsRows = 23, Measured = true }, 3, 50),
                (new BookletMetrics { Piece = "W10-26", LengthMm = 6514, HeightMm = 2975, ThicknessMm = 254, HardwareMarks = 8, HorizontalStraightKeys = 11, VerticalStraightKeys = 10, BbsRows = 36, Measured = true }, 4, 30),
                (new BookletMetrics { Piece = "W10-47", LengthMm = 9366, HeightMm = 2975, ThicknessMm = 254, HardwareMarks = 12, HorizontalStraightKeys = 9, VerticalStraightKeys = 8, BbsRows = 28, Measured = true }, 5, 35),
            };
            bool? keepRebar = ForceRebarCombined, keepHw = ForceHardwareDetailPage;
            ForceRebarCombined = null;
            ForceHardwareDetailPage = null;
            bool ok = true;
            try
            {
                foreach (var c in cases)
                {
                    BookletPlan p = Classify(c.Item1);
                    bool pass = p.PageCount == c.Item2 && p.PlacingScale == c.Item3;
                    ok &= pass;
                    Console.WriteLine("[Booklet] selftest " + (pass ? "PASS " : "FAIL ") + p.Describe()
                        + " expected pages=" + c.Item2.ToString(CultureInfo.InvariantCulture)
                        + " placing=1:" + c.Item3.ToString(CultureInfo.InvariantCulture));
                }
            }
            finally
            {
                ForceRebarCombined = keepRebar;
                ForceHardwareDetailPage = keepHw;
            }
            return ok;
        }

        /// <summary>Writes every cached plan to booklet_plans.json so the collate step and humans can see the decision.</summary>
        public static void WriteSidecar(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                List<BookletPlan> plans;
                lock (_cache) plans = _cache.Values.ToList();
                if (plans.Count == 0) return;
                Directory.CreateDirectory(directory);
                var sb = new StringBuilder();
                sb.Append("{\n");
                for (int i = 0; i < plans.Count; i++)
                {
                    BookletPlan p = plans[i];
                    BookletMetrics m = p.Metrics ?? new BookletMetrics();
                    sb.Append("  \"").Append(Esc(p.Piece)).Append("\": {");
                    sb.Append("\"pages\": [").Append(string.Join(", ", p.Pages.Select(r => "\"" + r + "\""))).Append("], ");
                    sb.Append("\"pageCount\": ").Append(p.PageCount.ToString(CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"placingScale\": ").Append(p.PlacingScale.ToString(CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"forced\": ").Append(p.Forced ? "true" : "false").Append(", ");
                    sb.Append("\"lengthMm\": ").Append(F(m.LengthMm)).Append(", ");
                    sb.Append("\"heightMm\": ").Append(F(m.HeightMm)).Append(", ");
                    sb.Append("\"thicknessMm\": ").Append(F(m.ThicknessMm)).Append(", ");
                    sb.Append("\"hardwareMarks\": ").Append(m.HardwareMarks.ToString(CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"horizontalStraightKeys\": ").Append(m.HorizontalStraightKeys.ToString(CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"verticalStraightKeys\": ").Append(m.VerticalStraightKeys.ToString(CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"bbsRows\": ").Append(m.BbsRows.ToString(CultureInfo.InvariantCulture)).Append(", ");
                    sb.Append("\"reason\": \"").Append(Esc(p.Reason)).Append("\"}");
                    sb.Append(i < plans.Count - 1 ? ",\n" : "\n");
                }
                sb.Append("}\n");
                string path = Path.Combine(directory, "booklet_plans.json");
                File.WriteAllText(path, sb.ToString());
                Console.WriteLine("[Booklet] plans → " + path);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[Booklet] sidecar failed: " + ex.Message);
            }
        }

        private static string Esc(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string F(double v)
        {
            return v.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }
}
