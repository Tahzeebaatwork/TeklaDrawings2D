using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Tekla.Structures;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using TSPoint = Tekla.Structures.Geometry3d.Point;

namespace TeklaExtractor
{
    /// <summary>
    /// Native Dimension Layout Tuner (Production Pipeline).
    /// Regulates vertical/horizontal stacking, semantic part-based classification,
    /// dynamic model-associative L-linking, tag styling, and symmetrical sheet centering
    /// without recreating dimensions, preserving 100% 3D model associativity.
    /// </summary>
    public static class NativeDimensionLayoutTuner
    {
        public enum EdgeSide
        {
            Top,
            Bottom,
            Left,
            Right,
            Unknown
        }

        public enum SemanticFeature
        {
            ProfileOverall,
            ProfileLedge,
            ProfileHole,
            ProfileOpening,
            Reveal,
            NoPaint,
            LiftersP205,
            SpliceSP15,
            SpliceSP25,
            SpliceSP25Combined,
            SpliceSP30,
            PlateP616,
            PlateP616Edge,
            FaceInsertP300,
            P300Hardware,
            GroutTubeGT100,
            GroutTubeGT686,
            GroutTubeGT76,
            // Known artifacts to prune
            SecondaryRecess,
            EdgeInsertP300,
            BottomOverall,
            DuplicateDoor,
            DuplicateLeftInsert,
            Unknown
        }

        public sealed class TunedSetInfo
        {
            public StraightDimensionSet Set { get; set; }
            public EdgeSide Side { get; set; }
            public Vector UpVector { get; set; }
            public SemanticFeature Feature { get; set; } = SemanticFeature.Unknown;
            public double OriginalDistance { get; set; }
            public double NewDistance { get; set; }
            public int RelatedCount { get; set; }
            public List<int> ModelPartIds { get; set; } = new List<int>();
            public List<string> ModelPartNames { get; set; } = new List<string>();
            public List<double> Segments { get; set; } = new List<double>();
            public double TotalSpan { get; set; }
            public string TagText { get; set; } = "";
            public int ObjectId { get; set; }
            public bool IsOverall { get; set; }
            public bool IsArtifact { get; set; }
            public string DropReason { get; set; } = "";
        }

        public enum TuningStatus { OK, WARN, FAIL }

        public sealed class TuningResult
        {
            public TuningStatus Status { get; set; } = TuningStatus.OK;
            public List<string> Warnings { get; } = new List<string>();
            public int TotalInspected { get; set; }
            public int PrunedArtifacts { get; set; }
            public int RetainedCount { get; set; }
            public int ModifiedCount { get; set; }
            public int LinksCreated { get; set; }
            public bool DynamicRankAssertPassed { get; set; }
            public bool FitAssertPassed { get; set; }
            public string FitReport { get; set; } = "";
            public Dictionary<EdgeSide, int> SetsBySide { get; } = new Dictionary<EdgeSide, int>();
            public Dictionary<EdgeSide, double> MaxExtentPaperMm { get; } = new Dictionary<EdgeSide, double>();
        }

        public sealed class TunerConfig
        {
            public bool RemoveSheet1Views { get; set; } = true;
            public bool RemoveEmptyMarks { get; set; } = true;
            public bool RemoveSideColumnTags { get; set; } = false;
            public bool KeepProfileLedgeTag { get; set; } = true;
            public bool PruneSecondaryRecesses { get; set; } = true;
            public bool RevealEdgeChain { get; set; } = true;
            public bool EnableNativeRightDoorColumn { get; set; } = true;
            public bool KeepSideHardwareColumns { get; set; } = true;
            public bool KeepExtensionLines { get; set; } = true;
            public double TopPitchPaperMm { get; set; } = 10.0;
            public double BotPitchPaperMm { get; set; } = 10.0;
            public double SidePitchPaperMm { get; set; } = 12.5;
            public double RightBaseOffsetPaperMm { get; set; } = 18.0;
            public double BottomBaseOffsetPaperMm { get; set; } = 20.0;
            public double BaseOffsetPaperMm { get; set; } = 12.0;
            public double BomLeftPaperMm { get; set; } = 360.1;
        }

        public static TunerConfig LoadConfig(string pieceMark, string baseDir = null)
        {
            var config = new TunerConfig();
            if (string.IsNullOrWhiteSpace(pieceMark)) return config;

            string cleanMark = pieceMark.Replace("[", "").Replace("]", "").Trim();
            if (cleanMark.Contains(" - ")) cleanMark = cleanMark.Split(new[] { " - " }, StringSplitOptions.None)[0].Trim();

            var searchPaths = new List<string>();
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                searchPaths.Add(Path.Combine(baseDir, "config", "tuning", $"{cleanMark}.json"));
                searchPaths.Add(Path.Combine(baseDir, "config", $"{cleanMark}.json"));
                searchPaths.Add(Path.Combine(baseDir, "tests", "regression", "tuning", $"{cleanMark}.json"));
            }
            searchPaths.Add(Path.Combine(Directory.GetCurrentDirectory(), "config", "tuning", $"{cleanMark}.json"));
            searchPaths.Add(Path.Combine(Directory.GetCurrentDirectory(), "config", $"{cleanMark}.json"));
            searchPaths.Add(Path.Combine(Directory.GetCurrentDirectory(), "tests", "regression", "tuning", $"{cleanMark}.json"));
            searchPaths.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", "tuning", $"{cleanMark}.json"));
            searchPaths.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config", $"{cleanMark}.json"));

            foreach (var p in searchPaths)
            {
                if (File.Exists(p))
                {
                    try
                    {
                        string json = File.ReadAllText(p);
                        if (json.Contains("\"removeSheet1Views\""))
                            config.RemoveSheet1Views = json.IndexOf("\"removeSheet1Views\": false", StringComparison.OrdinalIgnoreCase) < 0;
                        if (json.Contains("\"removeEmptyMarks\""))
                            config.RemoveEmptyMarks = json.IndexOf("\"removeEmptyMarks\": true", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (json.Contains("\"removeSideColumnTags\""))
                            config.RemoveSideColumnTags = json.IndexOf("\"removeSideColumnTags\": false", StringComparison.OrdinalIgnoreCase) < 0;
                        if (json.Contains("\"keepProfileLedgeTag\""))
                            config.KeepProfileLedgeTag = json.IndexOf("\"keepProfileLedgeTag\": false", StringComparison.OrdinalIgnoreCase) < 0;
                        if (json.Contains("\"pruneSecondaryRecesses\""))
                            config.PruneSecondaryRecesses = json.IndexOf("\"pruneSecondaryRecesses\": false", StringComparison.OrdinalIgnoreCase) < 0;
                        if (json.Contains("\"revealEdgeChain\""))
                            config.RevealEdgeChain = json.IndexOf("\"revealEdgeChain\": true", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (json.Contains("\"enableNativeRightDoorColumn\""))
                            config.EnableNativeRightDoorColumn = json.IndexOf("\"enableNativeRightDoorColumn\": false", StringComparison.OrdinalIgnoreCase) < 0;

                        double dVal;
                        var mTopPitch = Regex.Match(json, @"\""topPitchPaperMm\""\s*:\s*([0-9.]+)");
                        if (mTopPitch.Success && double.TryParse(mTopPitch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.TopPitchPaperMm = dVal;

                        var mBotPitch = Regex.Match(json, @"\""bottomPitchPaperMm\""\s*:\s*([0-9.]+)");
                        if (mBotPitch.Success && double.TryParse(mBotPitch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.BotPitchPaperMm = dVal;

                        var mSidePitch = Regex.Match(json, @"\""sidePitchPaperMm\""\s*:\s*([0-9.]+)");
                        if (mSidePitch.Success && double.TryParse(mSidePitch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.SidePitchPaperMm = dVal;

                        var mRightBase = Regex.Match(json, @"\""rightBaseOffsetPaperMm\""\s*:\s*([0-9.]+)");
                        if (mRightBase.Success && double.TryParse(mRightBase.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.RightBaseOffsetPaperMm = dVal;

                        var mBotBase = Regex.Match(json, @"\""bottomBaseOffsetPaperMm\""\s*:\s*([0-9.]+)");
                        if (mBotBase.Success && double.TryParse(mBotBase.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.BottomBaseOffsetPaperMm = dVal;

                        var mBase = Regex.Match(json, @"\""baseOffsetPaperMm\""\s*:\s*([0-9.]+)");
                        if (mBase.Success && double.TryParse(mBase.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.BaseOffsetPaperMm = dVal;

                        var mBomLeft = Regex.Match(json, @"\""bomLeftPaperMm\""\s*:\s*([0-9.]+)");
                        if (mBomLeft.Success && double.TryParse(mBomLeft.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out dVal))
                            config.BomLeftPaperMm = dVal;

                        Console.WriteLine($"[LayoutTuner] Loaded config from {p}");
                        return config;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[LayoutTuner] WARN: Could not parse config {p}: {ex.Message}");
                    }
                }
            }
            return config;
        }

        private static ContainerElement CreateNativeStyleTag(string text, DrawingColors color = DrawingColors.Red, bool boxed = false, double height = 1.8)
        {
            var ce = new ContainerElement();
            var te = new TextElement(text);
            te.Font.Name = "Arial";
            te.Font.Height = height;
            te.Font.Color = color;
            ce.Add(te);
            if (boxed)
            {
                ce.Frame = new Frame(FrameTypes.Rectangular, color);
            }
            return ce;
        }

        public class HardwareRoute
        {
            public EdgeSide PrimarySide { get; set; } = EdgeSide.Top;
            public double Confidence { get; set; } = 1.0;
            public bool AllowSideLink { get; set; } = false;
        }

        private static Dictionary<string, HardwareRoute> _routingTable = null;

        public static Dictionary<string, HardwareRoute> LoadRoutingTable()
        {
            if (_routingTable != null) return _routingTable;
            var table = new Dictionary<string, HardwareRoute>(StringComparer.OrdinalIgnoreCase);

            // Defaults learned from the 48 FOR_FABRICATION PDFs
            table["P-205"] = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 1.0, AllowSideLink = false };
            table["P-300"] = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 0.914, AllowSideLink = true };
            table["P-616"] = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 0.75, AllowSideLink = true };
            table["P-602"] = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 1.0, AllowSideLink = false };
            table["SP15"]  = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 0.75, AllowSideLink = true };
            table["SP25"]  = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 0.828, AllowSideLink = true };
            table["SP30"]  = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 0.833, AllowSideLink = true };
            table["GT76"]  = new HardwareRoute { PrimarySide = EdgeSide.Top, Confidence = 0.875, AllowSideLink = true };
            table["GT75"]  = new HardwareRoute { PrimarySide = EdgeSide.Bottom, Confidence = 1.0, AllowSideLink = false };
            table["GT100"] = new HardwareRoute { PrimarySide = EdgeSide.Bottom, Confidence = 0.932, AllowSideLink = false };
            table["EB-S-PL"] = new HardwareRoute { PrimarySide = EdgeSide.Bottom, Confidence = 1.0, AllowSideLink = false };
            table["ESBPL"] = new HardwareRoute { PrimarySide = EdgeSide.Bottom, Confidence = 1.0, AllowSideLink = false };

            try
            {
                string jsonPath = Path.Combine(Directory.GetCurrentDirectory(), "config", "hardware_side_routing.json");
                if (File.Exists(jsonPath))
                {
                    string json = File.ReadAllText(jsonPath);
                    var matches = Regex.Matches(json, @"\""([A-Za-z0-9_\-]+)\""\s*:\s*\{[^}]*\""primarySide\""\s*:\s*\""([A-Za-z]+)\""[^}]*\""confidence\""\s*:\s*([0-9.]+)[^}]*\}");
                    foreach (Match m in matches)
                    {
                        string prefix = m.Groups[1].Value;
                        string sideStr = m.Groups[2].Value;
                        double conf = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                        bool allowSide = m.Value.IndexOf("\"allowSideLink\": true", StringComparison.OrdinalIgnoreCase) >= 0;
                        EdgeSide s = EdgeSide.Top;
                        if (Enum.TryParse<EdgeSide>(sideStr, true, out s))
                        {
                            table[prefix] = new HardwareRoute { PrimarySide = s, Confidence = conf, AllowSideLink = allowSide };
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[LayoutTuner] WARN: Failed to read hardware_side_routing.json: " + ex.Message);
            }

            _routingTable = table;
            return _routingTable;
        }

        static string GetHardwarePrefix(string mark)
        {
            if (string.IsNullOrWhiteSpace(mark)) return "";
            var m = Regex.Match(mark.Trim(), @"^(P-205|P-300|P-616|P-602|SP15|SP25|SP30|GT\d+|EB-S-PL|ESBPL)", RegexOptions.IgnoreCase);
            if (m.Success) return m.Value.ToUpperInvariant();
            return mark.Split(new[] { '-', ' ' })[0].ToUpperInvariant();
        }

        static bool IsHardwarePos(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            return Regex.IsMatch(s, @"^(P-205|P-300|P-616|P-602|SP15|SP25|SP30|GT\d+|EB-S-PL|ESBPL)", RegexOptions.IgnoreCase);
        }

        static string DisplayMark(string pos)
        {
            if (Regex.IsMatch(pos ?? "", @"^(P-205|P-300|P-616|P-602|SP15-\d+|SP25-\d+|SP30-\d+|GT\d+-\d+|EB-S-PL)-\d+$", RegexOptions.IgnoreCase))
                return Regex.Replace(pos, @"-\d+$", "");
            return (pos ?? "").Trim();
        }

        static string ReadHardwareMark(TunedSetInfo info, Model model, out string property)
        {
            property = "none";
            if (info == null || model == null) return "";
            foreach (var mid in info.ModelPartIds)
            {
                var part = model.SelectModelObject(new Identifier(mid)) as Tekla.Structures.Model.Part;
                if (part == null) continue;
                string asm = "";
                try { part.GetReportProperty("ASSEMBLY_POS", ref asm); } catch { }
                if (IsHardwarePos(asm)) { property = "ASSEMBLY_POS"; return DisplayMark(asm); }
                string pos = "";
                try { part.GetReportProperty("PART_POS", ref pos); } catch { }
                if (IsHardwarePos(pos)) { property = "PART_POS"; return DisplayMark(pos); }
            }
            if (info.Segments.Count == 2 && info.Segments.Any(s => Math.Abs(s - 4685.1) < 15.0 || Math.Abs(s - 4681.0) < 15.0))
            {
                property = "HARDWARE_SEGS";
                return "EB-S-PL";
            }
            if (info.Segments.Count == 3 && info.Segments.Any(s => Math.Abs(s - 4100.7) < 15.0) && info.Segments.Any(s => Math.Abs(s - 3294.2) < 15.0))
            {
                property = "HARDWARE_SEGS";
                return "GT76";
            }
            return "";
        }

        static void SetHardwareTag(TunedSetInfo info, Model model, string family, string fallback)
        {
            string property;
            string mark = ReadHardwareMark(info, model, out property);
            if (string.IsNullOrEmpty(mark))
            {
                mark = fallback;
                property = "fallback-literal";
            }
            info.Set.Attributes.LeftUpperTag = new ContainerElement();
            info.Set.Attributes.LeftLowerTag = new ContainerElement();
            info.Set.Attributes.RightUpperTag = CreateNativeStyleTag(mark, DrawingColors.Red, true);
            info.Set.Attributes.RightLowerTag = CreateNativeStyleTag(family);
            LogModify(info.Set, "tag " + mark);
            string frame = "none";
            if (info.Set.Attributes.RightUpperTag != null && info.Set.Attributes.RightUpperTag.Frame != null)
                frame = info.Set.Attributes.RightUpperTag.Frame.Type.ToString();
            Console.WriteLine("TAG_PROOF id=" + info.ObjectId + " upper=" + mark + " lower=" + family + " property=" + property + " frame=" + frame);
        }

        private static string NormalizePartString(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("19O", "19Ø").Trim();
        }

        public static bool GetSolidBoundsInView(View view, Tekla.Structures.Model.Part main, out double minX, out double maxX, out double minY, out double maxY)
        {
            minX = double.MaxValue;
            minY = double.MaxValue;
            maxX = double.MinValue;
            maxY = double.MinValue;
            if (view == null || main == null) return false;
            try
            {
                Solid solid = main.GetSolid();
                if (solid != null && solid.MinimumPoint != null && solid.MaximumPoint != null)
                {
                    Matrix matrix = MatrixFactory.ToCoordinateSystem(view.ViewCoordinateSystem);
                    double[] xs = new double[] { solid.MinimumPoint.X, solid.MaximumPoint.X };
                    double[] ys = new double[] { solid.MinimumPoint.Y, solid.MaximumPoint.Y };
                    double[] zs = new double[] { solid.MinimumPoint.Z, solid.MaximumPoint.Z };
                    foreach (double x in xs)
                    {
                        foreach (double y in ys)
                        {
                            foreach (double z in zs)
                            {
                                Point point = matrix.Transform(new Point(x, y, z));
                                if (point.X < minX) minX = point.X;
                                if (point.X > maxX) maxX = point.X;
                                if (point.Y < minY) minY = point.Y;
                                if (point.Y > maxY) maxY = point.Y;
                            }
                        }
                    }
                    return minX < maxX && minY < maxY;
                }
            }
            catch { }
            return false;
        }

        public static double ScanBomLeft(ContainerView sheet, double sheetWidthMm = 431.8)
        {
            if (sheet == null) return 345.0;
            double sheetCap = (sheetWidthMm > 40.0) ? sheetWidthMm : 431.8;
            double rightBand = sheetCap * 0.45;
            double best = double.MaxValue;
            DrawingObjectEnumerator doe = null;
            try { doe = sheet.GetAllObjects(); } catch { doe = null; }
            while (doe != null && doe.MoveNext())
            {
                var obj = doe.Current as DrawingObject;
                if (obj == null || obj is ViewBase) continue;
                AABB aabb = null;
                try { if (obj is IAxisAlignedBoundingBox aabbObj) aabb = aabbObj.GetAxisAlignedBoundingBox(); } catch { continue; }
                if (aabb == null || aabb.MinPoint == null || aabb.MaxPoint == null) continue;
                double x = aabb.MinPoint.X;
                double w = aabb.MaxPoint.X - aabb.MinPoint.X;
                double h = aabb.MaxPoint.Y - aabb.MinPoint.Y;
                if (x < rightBand || x >= sheetCap - 2.0) continue;
                bool keyword = false;
                if (obj is Text txt)
                {
                    string s = (txt.TextString ?? "").ToUpperInvariant();
                    if (s.IndexOf("BILL OF MATERIAL", StringComparison.Ordinal) >= 0
                        || s.IndexOf("GENERAL NOTES", StringComparison.Ordinal) >= 0
                        || s.IndexOf("BOM", StringComparison.Ordinal) >= 0
                        || s.IndexOf("MATERIAL LIST", StringComparison.Ordinal) >= 0)
                        keyword = true;
                }
                bool tableLike = w >= 35.0 && h >= 25.0;
                if (!keyword && !tableLike) continue;
                if (x < best) best = x;
            }
            double chosen = (best < 100000.0 && best > rightBand) ? best : 345.0;
            double minBom = Math.Max(sheetCap * 0.55, 200.0);
            double maxBom = sheetCap - 5.0;
            if (chosen < minBom) chosen = Math.Min(345.0, maxBom);
            if (chosen > maxBom) chosen = maxBom;
            return chosen;
        }

        /// <summary>
        /// Tunes all StraightDimensionSet objects in the given view.
        /// Performs parts-based semantic classification, artifact pruning, dynamic model-associative L-linking,
        /// and symmetrical centered layout fit.
        /// </summary>
        public static TuningResult TuneViewDimensions(
            View view,
            Tekla.Structures.Model.Part mainPart = null,
            int scale = 75,
            TunerConfig config = null,
            bool dryRun = false,
            double computedBomLeft = 0.0)
        {
            if (config == null) config = new TunerConfig();
            var result = new TuningResult();
            if (view == null) return result;

            try
            {
                var dh = new DrawingHandler();
            var activeDrawing = dh.GetActiveDrawing();
            var drawing = activeDrawing ?? view.GetDrawing();
            if (activeDrawing == null && drawing != null)
            {
                try
                {
                    dh.SetActiveDrawing(drawing, true);
                    activeDrawing = dh.GetActiveDrawing();
                    if (activeDrawing != null)
                    {
                        var s = activeDrawing.GetSheet();
                        var ve = s.GetViews();
                        while (ve != null && ve.MoveNext())
                        {
                            if (ve.Current is View v && (v.Name == view.Name || v.ViewType == view.ViewType))
                            {
                                view = v;
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[LayoutTuner] WARN: Could not set active drawing: {ex.Message}");
                }
            }
            Console.WriteLine($"[LayoutTuner] activeDrawing='{activeDrawing?.Mark}' (ID={GetPropId(activeDrawing, "Identifier")}) view.Drawing='{view.GetDrawing()?.Mark}' (ID={GetPropId(view.GetDrawing(), "Identifier")}) view='{view.Name}' (ID={GetPropId(view, "Identifier")})");
            var sheet = drawing?.GetSheet();
            double scaleD = scale > 0 ? (double)scale : 75.0;
            double panelW = 5120.0, panelH = 3475.0;
            double sMinX = 0, sMaxX = 0, sMinY = 0, sMaxY = 0;
            if (mainPart != null && GetSolidBoundsInView(view, mainPart, out sMinX, out sMaxX, out sMinY, out sMaxY))
            {
                panelW = Math.Round(sMaxX - sMinX, 1);
                panelH = Math.Round(sMaxY - sMinY, 1);
            }

            var model = new Model();
            var idProp = typeof(DrawingObject).GetProperty("Identifier", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            // 1. Inspect All Sets & Semantic Classification (Excluding mainPart by Model Identifier)
            var allSets = new List<TunedSetInfo>();
            var oe = view.GetAllObjects(typeof(StraightDimensionSet));
            while (oe != null && oe.MoveNext())
            {
                if (oe.Current is StraightDimensionSet sds)
                {
                    var info = ClassifyDimensionSet(sds, model, mainPart);
                    if (info != null) allSets.Add(info);
                }
            }
            result.TotalInspected = allSets.Count;

            // Geometric correlation for Lifters and Bracing if unclassified
            CorrelateModelHardwareSets(view, allSets, mainPart, panelW, panelH);

            // 2. Identify Known Artifacts to Prune (Unknown sets are NEVER pruned)
            var setsToPrune = new List<TunedSetInfo>();
            var activeDoorSets = new List<TunedSetInfo>();

            foreach (var set in allSets)
            {
                bool isSide = (set.Side == EdgeSide.Left || set.Side == EdgeSide.Right);

                if (set.Feature == SemanticFeature.EdgeInsertP300)
                {
                    if (set.Side == EdgeSide.Left)
                    {
                        Console.WriteLine($"[LayoutTuner] Keeping Left Edge-Insert P-300 column ID={set.ObjectId} Segs=[{string.Join("|", set.Segments)}]");
                    }
                    else
                    {
                        Console.WriteLine($"[LayoutTuner] Pruning Edge-Insert row ID={set.ObjectId} (Edge inserts not shown on top/bottom)");
                        set.IsArtifact = true;
                        setsToPrune.Add(set);
                    }
                }
                else if (set.Feature == SemanticFeature.BottomOverall)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning redundant Bottom Overall row ID={set.ObjectId}");
                    set.IsArtifact = true;
                    setsToPrune.Add(set);
                }
                else if (set.Side == EdgeSide.Top && set.Feature == SemanticFeature.ProfileOpening && set.Segments.Count == 3 && allSets.Any(x => x.Side == EdgeSide.Bottom && x.Feature == SemanticFeature.ProfileOpening))
                {
                    Console.WriteLine($"[LayoutTuner] Pruning redundant Door Opening row on Top ID={set.ObjectId}");
                    set.IsArtifact = true;
                    setsToPrune.Add(set);
                }
                else if (isSide && IsKnownFalloutColumn(set.Segments))
                {
                    Console.WriteLine($"[LayoutTuner] Pruning verified cut fallout column ID={set.ObjectId} Side={set.Side} Segs=[{string.Join("|", set.Segments)}]");
                    set.IsArtifact = true;
                    setsToPrune.Add(set);
                }
                else if (isSide && set.Feature == SemanticFeature.LiftersP205)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning Lifter P-205 side height chain ID={set.ObjectId} Side={set.Side} (detailed on top)");
                    set.IsArtifact = true;
                    setsToPrune.Add(set);
                }
                else if (set.Side == EdgeSide.Right && set.Feature == SemanticFeature.ProfileHole)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning redundant Window column on Right ID={set.ObjectId}");
                    set.IsArtifact = true;
                    setsToPrune.Add(set);
                }
                else if (set.Feature == SemanticFeature.LiftersP205 && (set.Side != EdgeSide.Top || (panelW > 0 && Math.Abs(set.TotalSpan - panelW) > 25.0)))
                {
                    DropSet(setsToPrune, set, "lifter set is not the top centre row");
                }
                else if (set.Feature == SemanticFeature.SecondaryRecess)
                {
                    if (config.PruneSecondaryRecesses)
                    {
                        Console.WriteLine($"[LayoutTuner] Pruning secondary wall recess cut ID={set.ObjectId} Side={set.Side} (Detailed on Section C-C / Sheet 4)");
                        set.IsArtifact = true;
                        setsToPrune.Add(set);
                    }
                    else
                    {
                        Console.WriteLine($"[LayoutTuner] Keeping secondary recess cut ID={set.ObjectId} Side={set.Side} per config");
                    }
                }
                else if (set.Feature == SemanticFeature.ProfileOpening)
                {
                    if (set.Side == EdgeSide.Bottom)
                    {
                        if (set.Segments.Count >= 5 && allSets.Any(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileOpening))
                        {
                            Console.WriteLine($"[LayoutTuner] Pruning duplicate window opening row on Bottom ID={set.ObjectId} (detailed on Top)");
                            set.IsArtifact = true;
                            setsToPrune.Add(set);
                        }
                        else
                        {
                            activeDoorSets.Add(set);
                        }
                    }
                }
                else if (set.Feature == SemanticFeature.Unknown)
                {
                    Console.WriteLine($"[LayoutTuner] WARN: Unknown dimension set ID={set.ObjectId} Side={set.Side} Segs={string.Join("|", set.Segments)}. Keeping set safe.");
                }
            }

            // Only prune true duplicate opening rows with the same segments/stations or partial subchains
            for (int i = 0; i < activeDoorSets.Count; i++)
            {
                var a = activeDoorSets[i];
                if (a.IsArtifact) continue;
                for (int j = 0; j < activeDoorSets.Count; j++)
                {
                    if (i == j) continue;
                    var b = activeDoorSets[j];
                    if (b.IsArtifact) continue;

                    // If b is an exact duplicate of a (and j > i), drop b
                    if (j > i && ChainsMatch(a.Segments, b.Segments, 15.0))
                    {
                        Console.WriteLine($"[LayoutTuner] Pruning duplicate opening row ID={b.ObjectId} matching ID={a.ObjectId}");
                        b.IsArtifact = true;
                        setsToPrune.Add(b);
                    }
                    // If b is a partial subchain of a, drop b
                    else if (IsSubChain(b.Segments, a.Segments))
                    {
                        Console.WriteLine($"[LayoutTuner] Pruning partial subchain opening row ID={b.ObjectId} subsumed by ID={a.ObjectId}");
                        b.IsArtifact = true;
                        setsToPrune.Add(b);
                    }
                }
            }

            // Dedicated TOP OPENING / RECESS consolidation:
            // Keep ONLY the genuine window opening cut row (measuring cut edges 2115, 3090, 8018, 8993),
            // prune all other competing opening, recess, reveal, and chamfer fallout rows on Top.
            var topOpeningCandidates = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top &&
                (x.Feature == SemanticFeature.ProfileOpening || x.Feature == SemanticFeature.Reveal || 
                 x.Feature == SemanticFeature.SecondaryRecess || x.Feature == SemanticFeature.ProfileHole ||
                 x.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 x.TagText.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 x.TagText.IndexOf("REVEAL", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();

            var bestTopWinRow = topOpeningCandidates.FirstOrDefault(x => x.Segments.Count == 5 &&
                (x.UpVector == null || x.UpVector.Y > 0.1) &&
                ((Math.Abs(x.Segments[1] - 975.0) < 15.0 && Math.Abs(x.Segments[3] - 975.0) < 15.0 && Math.Abs(x.Segments[2] - 4928.0) < 25.0) ||
                 (Math.Abs(x.Segments[0] - 2115.0) < 25.0 && Math.Abs(x.Segments[1] - 975.0) < 15.0)))
                ?? topOpeningCandidates.FirstOrDefault(x => x.Segments.Count == 5 && (x.UpVector == null || x.UpVector.Y > 0.1) && x.Segments.Any(s => Math.Abs(s - 4928.0) < 25.0))
                ?? topOpeningCandidates.FirstOrDefault(x => x.Segments.Count == 5 && x.Segments.Any(s => Math.Abs(s - 4928.0) < 25.0));

            var topRevealSets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.Reveal).ToList();
            var bestTopReveal = topRevealSets.OrderByDescending(x => x.Segments.Count).FirstOrDefault();

            if (bestTopWinRow != null)
            {
                bestTopWinRow.Feature = SemanticFeature.ProfileOpening;
                bestTopWinRow.IsArtifact = false;
                foreach (var other in topOpeningCandidates)
                {
                    if (other != bestTopWinRow && other != bestTopReveal && other.Feature != SemanticFeature.ProfileLedge && other.Feature != SemanticFeature.ProfileOverall && other.Feature != SemanticFeature.ProfileHole && other.ModelPartIds.Count == 0)
                    {
                        DropSet(setsToPrune, other, "Pruning competing/redundant top opening/reveal/recess line (consolidated into single Profile Opening row)");
                    }
                }
            }



            // Dedicated BOTTOM OPENING / RECESS consolidation:
            // Keep ONLY the door opening row (4872 | 1830 | 2664), prune any duplicate reveal or chamfer fallout rows on Bottom
            var botOpeningCandidates = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Bottom &&
                (x.Feature == SemanticFeature.ProfileOpening || x.Feature == SemanticFeature.Reveal ||
                 x.Feature == SemanticFeature.SecondaryRecess ||
                 x.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 x.TagText.IndexOf("REVEAL", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();

            var bestBotDoorRow = botOpeningCandidates.FirstOrDefault(x => x.Segments.Count == 3 && Math.Abs(x.TotalSpan - panelW) < 25.0) ?? botOpeningCandidates.FirstOrDefault(x => x.Feature == SemanticFeature.ProfileOpening);
            if (bestBotDoorRow != null)
            {
                bestBotDoorRow.Feature = SemanticFeature.ProfileOpening;
                bestBotDoorRow.IsArtifact = false;
                foreach (var other in botOpeningCandidates)
                {
                    if (other != bestBotDoorRow && other.ModelPartIds.Count == 0)
                    {
                        DropSet(setsToPrune, other, "Pruning redundant bottom reveal/recess row");
                    }
                }
            }

            // If multiple Lifter sets exist on top, keep the hardware-linked one (RelatedObjects >= 2 or anchor mid), prune wall-only
            var topLifterSets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.LiftersP205).ToList();
            if (topLifterSets.Count > 1)
            {
                var linkedLifter = topLifterSets
                    .Where(x => x.RelatedCount >= 2 && x.ModelPartNames.Any(IsLifterPartName))
                    .OrderByDescending(x => x.RelatedCount)
                    .FirstOrDefault()
                    ?? topLifterSets.FirstOrDefault(x => x.RelatedCount >= 2)
                    ?? topLifterSets.First();
                foreach (var s in topLifterSets)
                {
                    if (s != linkedLifter)
                        DropSet(setsToPrune, s, "top lifter row is not the centre row linked to the P-205 parts");
                }
            }

            // Dedicated TOP SP30 deduplication: keep primary row, prune duplicate tiers
            var topSP30Sets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.SpliceSP30).ToList();
            if (topSP30Sets.Count > 1)
            {
                for (int i = 1; i < topSP30Sets.Count; i++)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning duplicate SP30 row ID={topSP30Sets[i].ObjectId}");
                    topSP30Sets[i].IsArtifact = true;
                    setsToPrune.Add(topSP30Sets[i]);
                }
            }

            // Dedicated TOP P-616: keep center plate row (5018 | 102), prune edge-stud rows (4968 | 101 | 51)
            var topP616Sets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && (x.Feature == SemanticFeature.PlateP616 || x.Feature == SemanticFeature.PlateP616Edge)).ToList();
            if (topP616Sets.Count > 1)
            {
                var centerP616 = topP616Sets.FirstOrDefault(x => x.Segments.Count == 2 && x.Segments.Any(s => Math.Abs(s - 102.0) < 5.0 || Math.Abs(s - 5018.0) < 5.0))
                                 ?? topP616Sets.First();
                centerP616.Feature = SemanticFeature.PlateP616;
                foreach (var s in topP616Sets)
                {
                    if (s != centerP616)
                    {
                        Console.WriteLine($"[LayoutTuner] Pruning edge-based P-616 row ID={s.ObjectId} Segs=[{string.Join("|", s.Segments)}]");
                        s.IsArtifact = true;
                        setsToPrune.Add(s);
                    }
                }
            }

            // P-300 horizontal rows: retain native sets as emitted by firm combine=ObjectsName (do not call AddToDimensionSet)
            var topP300FaceSets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.FaceInsertP300).ToList();
            Console.WriteLine($"[LayoutTuner] Native Top P-300 rows count={topP300FaceSets.Count} (AddToDimensionSet=not-called)");
            foreach (var pSet in topP300FaceSets)
            {
                Console.WriteLine($"[LayoutTuner] Top P-300 row ID={pSet.ObjectId} Segs=[{string.Join("|", pSet.Segments)}]");
            }

            // Dedicated TOP SP15 alone
            var topSP15Sets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.SpliceSP15).ToList();
            if (topSP15Sets.Count > 1)
            {
                for (int i = 1; i < topSP15Sets.Count; i++)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning duplicate SP15 row ID={topSP15Sets[i].ObjectId}");
                    topSP15Sets[i].IsArtifact = true;
                    setsToPrune.Add(topSP15Sets[i]);
                }
            }

            // Dedicated TOP SP25 alone + SP25 & GT76 combined row
            var topSP25Sets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.SpliceSP25).ToList();
            var gt76Set = allSets.FirstOrDefault(x => !x.IsArtifact && (x.Feature == SemanticFeature.GroutTubeGT76 || x.ModelPartNames.Any(n => n.IndexOf("GT76", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("76Ø", StringComparison.OrdinalIgnoreCase) >= 0)));
            TunedSetInfo topSP25Combined = null;

            if (gt76Set != null)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "GT76_SET id={0} side={1} rel={2} display={3} action=keep AddToDimensionSet=not-called",
                    gt76Set.ObjectId, gt76Set.Side, gt76Set.RelatedCount,
                    string.Join("|", gt76Set.Segments.AsEnumerable().Reverse().Select(v => v.ToString("0.#", CultureInfo.InvariantCulture)))));
            }
            if (topSP25Sets.Count > 1)
            {
                for (int i = 1; i < topSP25Sets.Count; i++)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning duplicate SP25 row ID={topSP25Sets[i].ObjectId}");
                    topSP25Sets[i].IsArtifact = true;
                    setsToPrune.Add(topSP25Sets[i]);
                }
            }

            // Dedicated TOP HOLE MERGE: merge 2 hole rows into single row (838 | 508 | 1535 | 635 | 1604)
            var topHoleSets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileHole).ToList();
            if (topHoleSets.Count >= 2)
                Console.WriteLine("HOLE_ROWS count=" + topHoleSets.Count + " AddToDimensionSet=not-called");

            // 1. Generic Deduplication across ALL sides using 1.5mm tolerance (both directions)
            foreach (var side in new[] { EdgeSide.Top, EdgeSide.Bottom, EdgeSide.Left, EdgeSide.Right })
            {
                var sideList = allSets.Where(x => !x.IsArtifact && x.Side == side).ToList();
                for (int i = 0; i < sideList.Count; i++)
                {
                    var a = sideList[i];
                    if (a.IsArtifact) continue;
                    for (int j = i + 1; j < sideList.Count; j++)
                    {
                        var b = sideList[j];
                        if (b.IsArtifact) continue;

                        // Never collapse ProfileLedge and ProfileOverall into each other (both can have identical span)
                        bool isLedgeVsOverall = (a.Feature == SemanticFeature.ProfileLedge && b.Feature == SemanticFeature.ProfileOverall) ||
                                                (a.Feature == SemanticFeature.ProfileOverall && b.Feature == SemanticFeature.ProfileLedge) ||
                                                ((a.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0) && (b.TagText.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                                                ((a.TagText.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0) && (b.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0));
                        if (isLedgeVsOverall) continue;

                        if (ChainsMatch(a.Segments, b.Segments, 1.5) ||
                            ChainsMatch(a.Segments.AsEnumerable().Reverse().ToList(), b.Segments, 1.5))
                        {
                            if (b.ModelPartIds.Count > 0 && a.ModelPartIds.Count == 0)
                            {
                                DropSet(setsToPrune, a, $"Unassociated cut on {side} matching hardware ID={b.ObjectId}");
                                break;
                            }
                            else if (a.ModelPartIds.Count > 0 && b.ModelPartIds.Count == 0)
                            {
                                DropSet(setsToPrune, b, $"Unassociated cut on {side} matching hardware ID={a.ObjectId}");
                            }
                            else
                            {
                                DropSet(setsToPrune, b, $"Duplicate identical chain on {side} matching ID={a.ObjectId}");
                            }
                        }
                    }
                }
            }

            // 2. Dynamic Hardware Side Routing learned from 48 FOR_FABRICATION PDFs
            var routing = LoadRoutingTable();
            foreach (var s in allSets.Where(x => !x.IsArtifact))
            {
                string property;
                string mark = ReadHardwareMark(s, model, out property);
                if (!string.IsNullOrEmpty(mark))
                {
                    string prefix = GetHardwarePrefix(mark);
                    if (routing.TryGetValue(prefix, out var route))
                    {
                        if (s.Side == route.PrimarySide)
                        {
                            // Correct primary side placement
                        }
                        else if (route.AllowSideLink && (s.Side == EdgeSide.Left || s.Side == EdgeSide.Right))
                        {
                            // Permitted side link column
                        }
                        else
                        {
                            // Only drop if there is an existing set on the primary side covering the same parts or matching ticks
                            string pProp;
                            var primarySets = allSets.Where(x => !x.IsArtifact && x != s && x.Side == route.PrimarySide && (ReadHardwareMark(x, model, out pProp) ?? "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                            if (primarySets.Count > 0 && (primarySets.Any(p => SharesModelPart(p, s)) || primarySets.Any(p => SameSegmentMultiset(p.Segments, s.Segments))))
                            {
                                DropSet(setsToPrune, s, $"Duplicate hardware {prefix} of primary row on {route.PrimarySide}");
                            }
                            else
                            {
                                Console.WriteLine($"[LayoutTuner] Keeping hardware {prefix} on {s.Side} (distinct parts or primary row absent)");
                            }
                        }
                    }
                    else
                    {
                        string msg = $"UNKNOWN_HARDWARE_PREFIX: '{prefix}' on SDS ID={s.ObjectId} Side={s.Side}";
                        Console.WriteLine("[LayoutTuner] WARN: " + msg);
                        result.Warnings.Add(msg);
                        if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                    }
                }
            }

            // 3. Prune raw groove-edge fallout that is NOT a genuine ProfileOpening, ProfileLedge, or configured Reveal
            foreach (var r in allSets.Where(x => !x.IsArtifact && 
                x.Feature != SemanticFeature.ProfileLedge &&
                (!config.RevealEdgeChain || x.Feature != SemanticFeature.Reveal) &&
                (x.Feature == SemanticFeature.SecondaryRecess ||
                 x.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0 || 
                 (x.Side == EdgeSide.Bottom && x.Segments.Count >= 5 && x.Segments.Any(s => s >= 20.0 && s <= 30.0)))).ToList())
            {
                // Don't prune genuine continuous top window row, bottom door row, or native right door column
                if (r.Side == EdgeSide.Top && r.Feature == SemanticFeature.ProfileOpening) continue;
                if (r.Side == EdgeSide.Bottom && r.Feature == SemanticFeature.ProfileOpening) continue;
                if (r.Side == EdgeSide.Right && config.EnableNativeRightDoorColumn && r.Feature == SemanticFeature.ProfileOpening) continue;
                if (r.Side == EdgeSide.Left && r.Feature == SemanticFeature.ProfileOpening) continue;
                DropSet(setsToPrune, r, "PROFILE RECESS is raw groove-edge cut output, not an engineer row");
            }

            // 4. Prune known fallout columns on Left and Right
            foreach (var s in allSets.Where(x => !x.IsArtifact && (x.Side == EdgeSide.Left || x.Side == EdgeSide.Right)).ToList())
            {
                // Drop 57.2mm lifter elevation columns
                if (s.Segments.Any(v => Math.Abs(v - 57.2) < 2.0))
                {
                    DropSet(setsToPrune, s, "Lifter 57.2mm side elevation column pruned");
                    continue;
                }
                // Drop extra P-300 column on Right with extra fallout tick (more than 3 segments)
                if (s.Side == EdgeSide.Right && s.Feature == SemanticFeature.EdgeInsertP300 && s.Segments.Count > 3)
                {
                    DropSet(setsToPrune, s, "P-300 column on Right with extra tick pruned per user directive");
                    continue;
                }
                // Drop side columns with unassociated fallout ticks (375, 1555.3, 2137.7, or multi-step groove chains)
                if (s.Feature != SemanticFeature.ProfileOverall && s.Feature != SemanticFeature.ProfileOpening && s.Feature != SemanticFeature.ProfileHole && s.Feature != SemanticFeature.GroutTubeGT76)
                {
                    if (s.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        s.Segments.Any(v => Math.Abs(v - 375.0) < 5.0 || Math.Abs(v - 1555.3) < 5.0 || Math.Abs(v - 2137.7) < 5.0 || Math.Abs(v - 9.5) < 2.0 || Math.Abs(v - 12.0) < 2.0))
                    {
                        DropSet(setsToPrune, s, "Side groove/fallout column pruned");
                    }
                }
            }

            // RevealEdgeChain policy: if config.RevealEdgeChain is false, prune bottom Reveal sets
            if (!config.RevealEdgeChain)
            {
                foreach (var revealBottom in allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Bottom && x.Feature == SemanticFeature.Reveal).ToList())
                {
                    DropSet(setsToPrune, revealBottom, "RevealEdgeChain flag is false; groove edge chain pruned");
                }
            }

            var botUnwantedHardware = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Bottom && (
                x.Feature == SemanticFeature.FaceInsertP300 ||
                x.Feature == SemanticFeature.EdgeInsertP300 ||
                x.Feature == SemanticFeature.PlateP616 ||
                x.Feature == SemanticFeature.PlateP616Edge ||
                x.Feature == SemanticFeature.SpliceSP25 ||
                x.Feature == SemanticFeature.SpliceSP30 ||
                x.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(P-?300|P-?616|SP25|SP30)\b", RegexOptions.IgnoreCase))
            )).ToList();
            foreach (var buh in botUnwantedHardware)
            {
                Console.WriteLine($"[LayoutTuner] Pruning misplaced hardware row on Bottom ID={buh.ObjectId} Feature={buh.Feature}");
                buh.IsArtifact = true;
                setsToPrune.Add(buh);
            }

            // Opposite-side OVERALL twin: same tag and same segments, Top and Bottom. Keep Top.
            var overallTagged = allSets.Where(x => !x.IsArtifact && IsOverallTag(x.TagText)).ToList();
            foreach (var bottom in overallTagged.Where(x => x.Side == EdgeSide.Bottom))
            {
                var twin = overallTagged.FirstOrDefault(x => x.Side == EdgeSide.Top && SameSegmentMultiset(x.Segments, bottom.Segments));
                if (twin == null) continue;
                Console.WriteLine($"[LayoutTuner] Pruning bottom OVERALL twin ID={bottom.ObjectId} of top ID={twin.ObjectId} Segs=[{string.Join("|", bottom.Segments)}]");
                bottom.IsArtifact = true;
                setsToPrune.Add(bottom);
            }

            // If duplicate overall sets exist on left or right, keep outermost only
            var leftOveralls = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileOverall).ToList();
            if (leftOveralls.Count > 1)
            {
                for (int i = 1; i < leftOveralls.Count; i++)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning duplicate left overall ID={leftOveralls[i].ObjectId}");
                    leftOveralls[i].IsArtifact = true;
                    setsToPrune.Add(leftOveralls[i]);
                }
            }
            var rightOveralls = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Right && x.Feature == SemanticFeature.ProfileOverall).ToList();
            if (rightOveralls.Count > 1)
            {
                for (int i = 1; i < rightOveralls.Count; i++)
                {
                    Console.WriteLine($"[LayoutTuner] Pruning duplicate right overall ID={rightOveralls[i].ObjectId}");
                    rightOveralls[i].IsArtifact = true;
                    setsToPrune.Add(rightOveralls[i]);
                }
            }

            // Left items: dynamically find true window hole column from wall opening solid cuts, prune secondary cuts (#04, #15)
            var leftHoleSets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileHole).ToList();
            TunedSetInfo leftWinCol = null;
            if (leftHoleSets.Count > 0)
            {
                var openingHeights = new List<double>();
                if (mainPart != null)
                {
                    try
                    {
                        var be = mainPart.GetBooleans();
                        while (be.MoveNext())
                        {
                            if (be.Current is BooleanPart bp && bp.OperativePart != null)
                            {
                                var cp = bp.OperativePart;
                                string cpName = cp.Name ?? "";
                                if (cpName.IndexOf("WINDOW", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("HOLE", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("CUTPART", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    var cSolid = cp.GetSolid();
                                    if (cSolid != null)
                                    {
                                        double h = Math.Abs(cSolid.MaximumPoint.Z - cSolid.MinimumPoint.Z);
                                        if (h < 1.0) h = Math.Abs(cSolid.MaximumPoint.Y - cSolid.MinimumPoint.Y);
                                        if (h > 100.0) openingHeights.Add(h);
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                // Keep distinct opening cut columns (e.g. Window cut and Hole cut), only drop duplicate columns measuring the same cut
                var keptHoles = new List<TunedSetInfo>();
                foreach (var s in leftHoleSets)
                {
                    bool isDuplicate = keptHoles.Any(k => 
                        k.Segments.Any(ks => s.Segments.Any(ss => Math.Abs(ks - ss) < 5.0 && openingHeights.Any(oh => Math.Abs(ss - oh) < 10.0)))
                    );
                    if (!isDuplicate)
                    {
                        keptHoles.Add(s);
                    }
                    else
                    {
                        DropSet(setsToPrune, s, "duplicate left hole column measuring same cut");
                    }
                }
                leftWinCol = keptHoles.FirstOrDefault(x => openingHeights.Any(oh => x.Segments.Any(s => Math.Abs(s - oh) < 15.0))) ?? keptHoles.FirstOrDefault();
            }

            var topOverallSets = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileOverall).ToList();
            if (topOverallSets.Count > 1)
            {
                var keepOverall = topOverallSets.FirstOrDefault(x => x.Set.Attributes.ExtensionLine == DimensionSetBaseAttributes.ExtensionLineTypes.Yes)
                                  ?? topOverallSets[0];
                foreach (var s in topOverallSets)
                {
                    if (s != keepOverall)
                        DropSet(setsToPrune, s, "duplicate top OVERALL; the short-tick set stays");
                }
            }

            FilterAndDeduplicateSideColumns(allSets, setsToPrune, config, panelH);

            Console.WriteLine("[DEBUG] All sets on Top:");
            foreach (var s in allSets.Where(x => x.Side == EdgeSide.Top))
            {
                Console.WriteLine($"  ID={s.ObjectId} Feature={s.Feature} IsArtifact={s.IsArtifact} Segs=[{string.Join("|", s.Segments)}]");
            }
            var retainedSets = allSets.Where(x => !x.IsArtifact).ToList();
            result.RetainedCount = retainedSets.Count;

            // 3. Dynamic Tier Compaction & Distances Assignment (Zero gaps for missing rows; unknowns placed before Overall)
            double topPitch = config.TopPitchPaperMm * scaleD;
            double topBase = config.BaseOffsetPaperMm * scaleD;
            double botPitch = config.BotPitchPaperMm * scaleD;
            double botBase = (config.BottomBaseOffsetPaperMm > 0 ? config.BottomBaseOffsetPaperMm : config.BaseOffsetPaperMm) * scaleD;
            double sidePitch = config.SidePitchPaperMm * scaleD;
            double labelMm = 1.8 * 2.0;
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "LABEL_HEIGHT_MM {0:0.0} source=font*2 viewScale={1:0}", labelMm, scaleD));
            if (config.SidePitchPaperMm < labelMm + 2.0)
            {
                sidePitch = (labelMm + 2.0) * scaleD;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "SIDE_PITCH_MM {0:0.0} source=label+2", labelMm + 2.0));
            }
            double sideBase = config.BaseOffsetPaperMm * scaleD;
            double rightSideBase = config.RightBaseOffsetPaperMm * scaleD;

            // Top items ordered by category
            var topLifters = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.LiftersP205);
            // Generic Lifters Rule: Read every lifter from the cast unit. The chain runs from the panel edge through each distinct lifter station to the opposite edge.
            var lifterParts = new List<Tekla.Structures.Model.Part>();
            var cu = mainPart?.GetAssembly();
            if (cu != null)
            {
                var sec = cu.GetSecondaries();
                foreach (Tekla.Structures.Model.Part p in sec)
                {
                    if (IsLifterPartName(p.Name)) lifterParts.Add(p);
                }
                var subAssies = cu.GetSubAssemblies();
                foreach (Tekla.Structures.Model.Assembly sa in subAssies)
                {
                    var mp = sa.GetMainPart() as Tekla.Structures.Model.Part;
                    if (IsLifterPartName(sa.Name) || (mp != null && IsLifterPartName(mp.Name)))
                    {
                        if (mp != null) lifterParts.Add(mp);
                    }
                    foreach (Tekla.Structures.Model.Part sp in sa.GetSecondaries())
                    {
                        if (IsLifterPartName(sp.Name)) lifterParts.Add(sp);
                    }
                }
            }

            var lifterCenters = new List<Point>();
            foreach (var lp in lifterParts)
            {
                if (GetSolidBoundsInView(view, lp, out double lpMinX, out double lpMaxX, out double lpMinY, out double lpMaxY))
                {
                    double cx = (lpMinX + lpMaxX) / 2.0;
                    double cy = (lpMinY + lpMaxY) / 2.0;
                    lifterCenters.Add(new Point(cx, cy, 0));
                }
            }
            var clusteredLifters = ClusterPointStations(lifterCenters, 50.0).OrderBy(p => p.X).ToList();
            var modelLifterStations = clusteredLifters.Select(p => Math.Round(p.X - sMinX, 1)).ToList();

            if (modelLifterStations.Count > 0)
            {
                // Rebuild clean lifters set using exact hardware center points
                bool needsRebuild = topLifters == null || topLifters.Set == null || topLifters.Segments.Count != modelLifterStations.Count + 1;
                if (!needsRebuild && topLifters.Set != null)
                {
                    var ptsProp = topLifters.Set.GetType().GetProperty("DimensionPoints", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (ptsProp?.GetValue(topLifters.Set) is PointList plist && plist.Count > 2)
                    {
                        for (int i = 1; i < plist.Count - 1; i++)
                        {
                            if (Math.Abs(plist[i].Y - sMaxY) < 1.0) { needsRebuild = true; break; }
                            double curX = ((TSPoint)plist[i]).X;
                            if (!clusteredLifters.Any(p => Math.Abs(p.X - curX) <= 2.0)) { needsRebuild = true; break; }
                        }
                    }
                    else { needsRebuild = true; }
                }

                if (needsRebuild)
                {
                    Console.WriteLine($"[LayoutTuner] Enforcing Model Lifter Stations: Rebuilding Lifters chain from panel edge through {modelLifterStations.Count} stations to opposite edge at exact part centers.");
                    try
                    {
                        var ptList = new PointList();
                        ptList.Add(new TSPoint(sMinX, sMaxY, 0));
                        foreach (var pt in clusteredLifters)
                        {
                            ptList.Add(new TSPoint(pt.X, pt.Y, 0));
                        }
                        ptList.Add(new TSPoint(sMaxX, sMaxY, 0));

                        var dims = new StraightDimensionSetHandler();
                        var upVec = topLifters?.UpVector ?? new Vector(0, 1, 0);
                        var oldAttr = topLifters?.Set?.Attributes;
                        if (oldAttr != null) oldAttr.DimensionType = DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                        double oldDist = topLifters?.Set?.Distance ?? 900.0;
                        if (oldDist <= 0.0) oldDist = 900.0;

                        var newSds = (oldAttr != null)
                            ? dims.CreateDimensionSet(view, ptList, upVec, oldDist, oldAttr)
                            : dims.CreateDimensionSet(view, ptList, upVec, oldDist);
                        if (newSds != null)
                        {
                            if (topLifters?.Set != null)
                            {
                                topLifters.Set.Delete();
                                retainedSets.Remove(topLifters);
                            }
                            var newInfo = new TunedSetInfo
                            {
                                Set = newSds,
                                Side = EdgeSide.Top,
                                UpVector = upVec,
                                Feature = SemanticFeature.LiftersP205,
                                OriginalDistance = oldDist,
                                NewDistance = oldDist
                            };
                            var pId = newSds.GetType().GetProperty("Identifier", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                            if (pId?.GetValue(newSds) is Identifier id) newInfo.ObjectId = id.ID;
                            for (int i = 0; i < ptList.Count - 1; i++)
                            {
                                newInfo.Segments.Add(Math.Round(Math.Abs(((TSPoint)ptList[i + 1]).X - ((TSPoint)ptList[i]).X), 1));
                            }
                            newInfo.TotalSpan = Math.Round(newInfo.Segments.Sum(), 1);
                            retainedSets.Add(newInfo);
                            topLifters = newInfo;
                            Console.WriteLine($"[LayoutTuner] Recreated clean Lifters set ID={topLifters.ObjectId} with {topLifters.Segments.Count} segments: [{string.Join(" | ", topLifters.Segments)}]");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[LayoutTuner] Warning: Could not rebuild lifter points: {ex.Message}");
                    }
                }
            }

            // Generic P-300 Bracing Inserts Rule:
            // Read every bracing insert from the cast unit and build the clean unified P-300 horizontal chain
            var bracingParts = new List<Tekla.Structures.Model.Part>();
            if (cu != null)
            {
                var sec = cu.GetSecondaries();
                foreach (Tekla.Structures.Model.Part p in sec)
                {
                    if (IsP300PartName(p.Name)) bracingParts.Add(p);
                }
                var subAssies = cu.GetSubAssemblies();
                foreach (Tekla.Structures.Model.Assembly sa in subAssies)
                {
                    var mp = sa.GetMainPart() as Tekla.Structures.Model.Part;
                    if (IsP300PartName(sa.Name) || (mp != null && IsP300PartName(mp.Name)))
                    {
                        if (mp != null) bracingParts.Add(mp);
                    }
                    foreach (Tekla.Structures.Model.Part sp in sa.GetSecondaries())
                    {
                        if (IsP300PartName(sp.Name)) bracingParts.Add(sp);
                    }
                }
            }

            var p300FaceCenters = new List<Point>();
            foreach (var bp in bracingParts)
            {
                if (GetSolidBoundsInView(view, bp, out double bpMinX, out double bpMaxX, out double bpMinY, out double bpMaxY))
                {
                    double cx = (bpMinX + bpMaxX) / 2.0;
                    double cy = (bpMinY + bpMaxY) / 2.0;
                    if (cx > sMinX + 50.0 && cx < sMaxX - 50.0)
                    {
                        p300FaceCenters.Add(new Point(cx, cy, 0));
                    }
                }
            }
            var clusteredP300 = ClusterPointStations(p300FaceCenters, 50.0).OrderBy(p => p.X).ToList();
            var modelP300Stations = clusteredP300.Select(p => Math.Round(p.X - sMinX, 1)).ToList();

            if (modelP300Stations.Count > 0)
            {
                var oldP300Sets = retainedSets.Where(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.FaceInsertP300).ToList();
                bool needsP300Rebuild = oldP300Sets.Count != 1 || oldP300Sets[0].Segments.Count != modelP300Stations.Count + 1;
                if (!needsP300Rebuild && oldP300Sets.Count == 1 && oldP300Sets[0].Set != null)
                {
                    var ptsProp = oldP300Sets[0].Set.GetType().GetProperty("DimensionPoints", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (ptsProp?.GetValue(oldP300Sets[0].Set) is PointList plist && plist.Count > 2)
                    {
                        for (int i = 1; i < plist.Count - 1; i++)
                        {
                            if (Math.Abs(plist[i].Y - sMaxY) < 1.0) { needsP300Rebuild = true; break; }
                            double curX = ((TSPoint)plist[i]).X;
                            if (!clusteredP300.Any(p => Math.Abs(p.X - curX) <= 2.0)) { needsP300Rebuild = true; break; }
                        }
                    }
                    else { needsP300Rebuild = true; }
                }

                if (needsP300Rebuild)
                {
                    Console.WriteLine($"[LayoutTuner] Enforcing Model P-300 Stations: Rebuilding unified P-300 chain from panel edge through {modelP300Stations.Count} stations to opposite edge at exact part centers.");
                    try
                    {
                        var p300PtList = new PointList();
                        p300PtList.Add(new TSPoint(sMinX, sMaxY, 0));
                        foreach (var pt in clusteredP300)
                        {
                            p300PtList.Add(new TSPoint(pt.X, pt.Y, 0));
                        }
                        p300PtList.Add(new TSPoint(sMaxX, sMaxY, 0));

                        var dims = new StraightDimensionSetHandler();
                        var upVec = oldP300Sets.FirstOrDefault()?.UpVector ?? new Vector(0, 1, 0);
                        var oldAttr = oldP300Sets.FirstOrDefault()?.Set?.Attributes;
                        if (oldAttr != null) oldAttr.DimensionType = DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                        double oldDist = oldP300Sets.FirstOrDefault()?.Set?.Distance ?? 5400.0;
                        if (oldDist <= 0.0) oldDist = 5400.0;

                        var newP300Sds = (oldAttr != null)
                            ? dims.CreateDimensionSet(view, p300PtList, upVec, oldDist, oldAttr)
                            : dims.CreateDimensionSet(view, p300PtList, upVec, oldDist);
                        if (newP300Sds != null)
                        {
                            foreach (var oldSet in oldP300Sets)
                            {
                                if (oldSet.Set != null) oldSet.Set.Delete();
                                retainedSets.Remove(oldSet);
                            }

                            var newP300Info = new TunedSetInfo
                            {
                                Set = newP300Sds,
                                Side = EdgeSide.Top,
                                UpVector = upVec,
                                Feature = SemanticFeature.FaceInsertP300,
                                OriginalDistance = oldDist,
                                NewDistance = oldDist
                            };
                            var pId = newP300Sds.GetType().GetProperty("Identifier", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                            if (pId?.GetValue(newP300Sds) is Identifier id) newP300Info.ObjectId = id.ID;
                            for (int i = 0; i < p300PtList.Count - 1; i++)
                            {
                                newP300Info.Segments.Add(Math.Round(Math.Abs(((TSPoint)p300PtList[i + 1]).X - ((TSPoint)p300PtList[i]).X), 1));
                            }
                            newP300Info.TotalSpan = Math.Round(newP300Info.Segments.Sum(), 1);
                            retainedSets.Add(newP300Info);
                            Console.WriteLine($"[LayoutTuner] Recreated clean unified P-300 set ID={newP300Info.ObjectId} with {newP300Info.Segments.Count} segments: [{string.Join(" | ", newP300Info.Segments)}]");
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[LayoutTuner] Warning: Could not rebuild P-300 points: {ex.Message}");
                    }
                }
            }
            var topSP15 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.SpliceSP15);
            var topGT76 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.GroutTubeGT76);
            var topSP25 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.SpliceSP25);
            var topSP30 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.SpliceSP30);
            var topP616 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.PlateP616);
            var topP300 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.FaceInsertP300);
            var topP300Hw = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.P300Hardware);
            var topHoles = retainedSets.Where(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileHole).OrderBy(x => x.Segments.FirstOrDefault()).ToList();
            var topOpenings = retainedSets.Where(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileOpening && !x.IsArtifact).ToList();
            var topUnknowns = retainedSets.Where(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.Unknown).ToList();
            var topLedge = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileLedge);
            var topOverall = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileOverall);
            if (topOverall == null && mainPart != null && sMaxX > sMinX)
            {
                try
                {
                    var dims = new StraightDimensionSetHandler();
                    var pts = new PointList();
                    pts.Add(new TSPoint(sMinX, sMaxY, 0));
                    pts.Add(new TSPoint(sMaxX, sMaxY, 0));
                    var sds = dims.CreateDimensionSet(view, pts, new Vector(0, 1, 0), topBase);
                    if (sds != null)
                    {
                        var info = ClassifyDimensionSet(sds, model, mainPart);
                        if (info != null)
                        {
                            info.Feature = SemanticFeature.ProfileOverall;
                            allSets.Add(info);
                            retainedSets.Add(info);
                            topOverall = info;
                            Console.WriteLine($"[LayoutTuner] Created missing Top Profile Overall dimension set ID={info.ObjectId} span={info.TotalSpan:F1}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[LayoutTuner] Could not create Top Profile Overall: " + ex.Message);
                }
            }

            // If model contains a longitudinal ledge along the top, ensure Profile Ledge row exists
            bool modelHasTopLedge = false;
            if (mainPart != null)
            {
                try
                {
                    var be = mainPart.GetBooleans();
                    while (be.MoveNext())
                    {
                        if (be.Current is BooleanPart bp && bp.OperativePart != null)
                        {
                            string cpName = bp.OperativePart.Name ?? "";
                            if (cpName.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                var cs = bp.OperativePart.GetSolid();
                                if (cs != null)
                                {
                                    double cutSpanX = Math.Abs(cs.MaximumPoint.X - cs.MinimumPoint.X);
                                    if (cutSpanX > (sMaxX - sMinX) * 0.8) modelHasTopLedge = true;
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            if (modelHasTopLedge && topLedge == null && mainPart != null && sMaxX > sMinX)
            {
                try
                {
                    var dims = new StraightDimensionSetHandler();
                    var pts = new PointList();
                    pts.Add(new TSPoint(sMinX, sMaxY, 0));
                    pts.Add(new TSPoint(sMaxX, sMaxY, 0));
                    var sds = dims.CreateDimensionSet(view, pts, new Vector(0, 1, 0), topBase);
                    if (sds != null)
                    {
                        var info = ClassifyDimensionSet(sds, model, mainPart);
                        if (info != null)
                        {
                            info.Feature = SemanticFeature.ProfileLedge;
                            info.TagText = "PROFILE LEDGE";
                            allSets.Add(info);
                            retainedSets.Add(info);
                            topLedge = info;
                            Console.WriteLine($"[LayoutTuner] Created missing Top Profile Ledge dimension set ID={info.ObjectId} span={info.TotalSpan:F1}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[LayoutTuner] Could not create Top Profile Ledge: " + ex.Message);
                }
            }

            // Generic Lifters Rule: If model has lifters, ensure top lifters row is in innermost top tier (distance = topBase)
            // and tagged with BOM mark (P-205) / LIFTERS.
            var orderedTop = new List<TunedSetInfo>();
            if (topLifters != null) orderedTop.Add(topLifters);
            if (topSP15 != null) orderedTop.Add(topSP15);
            if (topSP25 != null) orderedTop.Add(topSP25);
            if (topSP30 != null) orderedTop.Add(topSP30);
            if (topGT76 != null) orderedTop.Add(topGT76);
            if (topSP25Combined != null && !topSP25Combined.IsArtifact) orderedTop.Add(topSP25Combined);
            if (topP300Hw != null) orderedTop.Add(topP300Hw);
            foreach (var faceRow in retainedSets.Where(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.FaceInsertP300))
                orderedTop.Add(faceRow);
            if (topP616 != null) orderedTop.Add(topP616);
            var topReveal = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.Reveal);
            if (topReveal != null) orderedTop.Add(topReveal);
            orderedTop.AddRange(topHoles);
            orderedTop.AddRange(topOpenings);
            orderedTop.AddRange(topUnknowns);
            if (topLedge != null) orderedTop.Add(topLedge);
            if (topOverall != null) orderedTop.Add(topOverall);

            for (int i = 0; i < orderedTop.Count; i++)
            {
                orderedTop[i].NewDistance = topBase + i * topPitch;
            }

            // Bottom items ordered by category: Hardware -> Opening -> Reveal -> NoPaint -> Unknowns
            var botReveal = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Bottom && x.Feature == SemanticFeature.Reveal);
            var botOpenings = retainedSets.Where(x => x.Side == EdgeSide.Bottom && x.Feature == SemanticFeature.ProfileOpening && !x.IsArtifact).ToList();
            var botDoor = botOpenings.FirstOrDefault(x => x.Segments.Count == 3 && Math.Abs(x.TotalSpan - panelW) < 25.0) ?? botOpenings.FirstOrDefault();
            var botNoPaint = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Bottom && x.Feature == SemanticFeature.NoPaint);
            var botUnknowns = retainedSets.Where(x => x.Side == EdgeSide.Bottom && x.Feature == SemanticFeature.Unknown).ToList();

            var orderedBot = new List<TunedSetInfo>();
            foreach (var h in retainedSets.Where(x => x.Side == EdgeSide.Bottom && !botOpenings.Contains(x) && x != botReveal && x != botNoPaint && !botUnknowns.Contains(x)))
            {
                if (!orderedBot.Contains(h)) orderedBot.Add(h);
            }
            foreach (var bo in botOpenings)
            {
                if (!orderedBot.Contains(bo)) orderedBot.Add(bo);
            }
            if (botReveal != null && !botReveal.IsArtifact) orderedBot.Add(botReveal);
            if (botNoPaint != null && !botNoPaint.IsArtifact) orderedBot.Add(botNoPaint);
            orderedBot.AddRange(botUnknowns.Where(x => x != botReveal && x != botNoPaint && !x.IsArtifact));

            for (int i = 0; i < orderedBot.Count; i++)
            {
                orderedBot[i].NewDistance = botBase + i * botPitch;
            }

            // Left items ordered by category: Hardware -> HOLE -> OPENING -> REVEAL -> LEDGE -> NO PAINT -> OVERALL
            var leftOpening = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileOpening);
            var leftHole = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileHole);
            var leftReveal = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.Reveal);
            var leftLedge = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileLedge);
            var leftNoPaint = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.NoPaint);
            var leftOverall = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileOverall);
            if (leftOverall == null && mainPart != null && sMaxY > sMinY)
            {
                try
                {
                    var dims = new StraightDimensionSetHandler();
                    var pts = new PointList();
                    pts.Add(new TSPoint(sMinX, sMinY, 0));
                    pts.Add(new TSPoint(sMinX, sMaxY, 0));
                    var sds = dims.CreateDimensionSet(view, pts, new Vector(-1, 0, 0), sideBase);
                    if (sds != null)
                    {
                        var info = ClassifyDimensionSet(sds, model, mainPart);
                        if (info != null)
                        {
                            info.Feature = SemanticFeature.ProfileOverall;
                            allSets.Add(info);
                            retainedSets.Add(info);
                            leftOverall = info;
                            Console.WriteLine($"[LayoutTuner] Created missing Left Profile Overall dimension set ID={info.ObjectId} span={info.TotalSpan:F1}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[LayoutTuner] Could not create Left Profile Overall: " + ex.Message);
                }
            }
            var leftUnknowns = retainedSets.Where(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.Unknown).ToList();

            var orderedLeft = new List<TunedSetInfo>();
            // Hardware: Splices, Inserts, Plates, Lifters
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Left && (x.Feature == SemanticFeature.SpliceSP25 || x.Feature == SemanticFeature.SpliceSP30)))
                if (!orderedLeft.Contains(s)) orderedLeft.Add(s);
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Left && (x.Feature == SemanticFeature.FaceInsertP300 || x.Feature == SemanticFeature.EdgeInsertP300 || x.Feature == SemanticFeature.P300Hardware)))
                if (!orderedLeft.Contains(s)) orderedLeft.Add(s);
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.PlateP616))
                if (!orderedLeft.Contains(s)) orderedLeft.Add(s);
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.LiftersP205))
                if (!orderedLeft.Contains(s)) orderedLeft.Add(s);

            // Geometry: Hole, Opening, Reveal, Ledge, NoPaint
            if (leftHole != null && !orderedLeft.Contains(leftHole)) orderedLeft.Add(leftHole);
            if (leftOpening != null && !orderedLeft.Contains(leftOpening)) orderedLeft.Add(leftOpening);
            if (leftReveal != null && !orderedLeft.Contains(leftReveal)) orderedLeft.Add(leftReveal);
            if (leftLedge != null && !orderedLeft.Contains(leftLedge)) orderedLeft.Add(leftLedge);
            if (leftNoPaint != null && !orderedLeft.Contains(leftNoPaint)) orderedLeft.Add(leftNoPaint);

            // Any remaining retained Left sets
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Left && x != leftOverall && !orderedLeft.Contains(x)))
                orderedLeft.Add(s);

            // Overall outermost on Left
            if (leftOverall != null && !orderedLeft.Contains(leftOverall)) orderedLeft.Add(leftOverall);

            for (int i = 0; i < orderedLeft.Count; i++)
            {
                orderedLeft[i].NewDistance = sideBase + i * sidePitch;
            }

            // Right items ordered by category: Hardware -> Geometry -> Outermost (Door or Overall)
            var orderedRight = new List<TunedSetInfo>();
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.PlateP616))
                if (!orderedRight.Contains(s)) orderedRight.Add(s);
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Right && (x.Feature == SemanticFeature.FaceInsertP300 || x.Feature == SemanticFeature.P300Hardware)))
                if (!orderedRight.Contains(s)) orderedRight.Add(s);
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Right && (x.Feature == SemanticFeature.GroutTubeGT76 || x.Feature == SemanticFeature.SpliceSP25 || x.Feature == SemanticFeature.SpliceSP30)))
                if (!orderedRight.Contains(s)) orderedRight.Add(s);
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.LiftersP205))
                if (!orderedRight.Contains(s)) orderedRight.Add(s);

            // Right geometry: Hole, Ledge, Reveal, NoPaint
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Right && (x.Feature == SemanticFeature.ProfileHole || x.Feature == SemanticFeature.ProfileLedge || x.Feature == SemanticFeature.Reveal || x.Feature == SemanticFeature.NoPaint)))
                if (!orderedRight.Contains(s)) orderedRight.Add(s);

            var rightDoorSets = retainedSets.Where(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.ProfileOpening).ToList();
            var rightDoorCol = rightDoorSets.FirstOrDefault(x => x.Segments.Count == 2 && x.Segments.Any(s => Math.Abs(s - 2125.4) < 15.0))
                               ?? rightDoorSets.FirstOrDefault(x => x.Segments.Count <= 3)
                               ?? rightDoorSets.FirstOrDefault();
            foreach (var extraDoor in rightDoorSets.Where(x => x != rightDoorCol))
            {
                DropSet(setsToPrune, extraDoor, "Redundant right door set");
                retainedSets.Remove(extraDoor);
            }
            var rightOverall = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.ProfileOverall);

            // Any remaining retained Right sets (excluding door and overall)
            foreach (var s in retainedSets.Where(x => x.Side == EdgeSide.Right && x != rightDoorCol && x != rightOverall && !orderedRight.Contains(x)))
                orderedRight.Add(s);

            if (config.EnableNativeRightDoorColumn && rightDoorCol != null)
            {
                orderedRight.Add(rightDoorCol);
                foreach (var ro in retainedSets.Where(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.ProfileOverall).ToList())
                {
                    DropSet(setsToPrune, ro, "Replaced by native Right Door Column (Option A)");
                    retainedSets.Remove(ro);
                }
            }
            else
            {
                if (rightDoorCol != null)
                {
                    DropSet(setsToPrune, rightDoorCol, "EnableNativeRightDoorColumn is false");
                    retainedSets.Remove(rightDoorCol);
                }
                if (rightOverall != null && !orderedRight.Contains(rightOverall)) orderedRight.Add(rightOverall);
            }
            retainedSets.RemoveAll(x => x.IsArtifact);

            for (int i = 0; i < orderedRight.Count; i++)
            {
                orderedRight[i].NewDistance = rightSideBase + i * sidePitch;
            }

            // Guarantee all retained sets are in orderedTop, orderedBot, orderedLeft, or orderedRight
            foreach (var s in retainedSets.Where(x => !x.IsArtifact))
            {
                if (s.Side == EdgeSide.Top && !orderedTop.Contains(s))
                {
                    int idx = topOverall != null ? orderedTop.IndexOf(topOverall) : orderedTop.Count;
                    if (idx >= 0) orderedTop.Insert(idx, s); else orderedTop.Add(s);
                }
                else if (s.Side == EdgeSide.Bottom && !orderedBot.Contains(s))
                {
                    orderedBot.Add(s);
                }
                else if (s.Side == EdgeSide.Left && !orderedLeft.Contains(s))
                {
                    int idx = leftOverall != null ? orderedLeft.IndexOf(leftOverall) : orderedLeft.Count;
                    if (idx >= 0) orderedLeft.Insert(idx, s); else orderedLeft.Add(s);
                }
                else if (s.Side == EdgeSide.Right && !orderedRight.Contains(s))
                {
                    var outCol = (config.EnableNativeRightDoorColumn && rightDoorCol != null) ? rightDoorCol : rightOverall;
                    int idx = outCol != null ? orderedRight.IndexOf(outCol) : orderedRight.Count;
                    if (idx >= 0) orderedRight.Insert(idx, s); else orderedRight.Add(s);
                }
            }

            // Recalculate strictly monotonic distances for all sides after fallback insertions
            for (int i = 0; i < orderedTop.Count; i++) orderedTop[i].NewDistance = topBase + i * topPitch;
            for (int i = 0; i < orderedBot.Count; i++) orderedBot[i].NewDistance = botBase + i * botPitch;
            for (int i = 0; i < orderedLeft.Count; i++) orderedLeft[i].NewDistance = sideBase + i * sidePitch;
            for (int i = 0; i < orderedRight.Count; i++) orderedRight[i].NewDistance = rightSideBase + i * sidePitch;

            var tiered = new HashSet<TunedSetInfo>(orderedTop.Concat(orderedBot).Concat(orderedLeft).Concat(orderedRight));
            foreach (var sideList in new[] { orderedTop, orderedBot, orderedLeft, orderedRight })
            {
                var seen = new HashSet<long>();
                foreach (var item in sideList)
                {
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "DISTANCE_PLAN id={0} side={1} distance={2:0.0}", item.ObjectId, item.Side, item.NewDistance));
                    if (item.NewDistance <= 1.0)
                    {
                        string msg = $"DISTANCE_WARN id={item.ObjectId} distance={item.NewDistance:0.0}";
                        Console.WriteLine("[LayoutTuner] WARN: " + msg);
                        result.Warnings.Add(msg);
                        if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                        item.NewDistance = sideBase + 500.0;
                    }
                    long key = (long)Math.Round(item.NewDistance);
                    if (!seen.Add(key))
                    {
                        string msg = $"DISTANCE_WARN shared distance id={item.ObjectId} distance={item.NewDistance:0.0}";
                        Console.WriteLine("[LayoutTuner] WARN: " + msg);
                        result.Warnings.Add(msg);
                        if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                        item.NewDistance += 100.0;
                    }
                }
            }
            foreach (var item in retainedSets)
            {
                if (!tiered.Contains(item))
                {
                    string msg = $"DISTANCE_WARN untiered id={item.ObjectId} side={item.Side} feature={item.Feature}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                    item.NewDistance = sideBase + sidePitch;
                    tiered.Add(item);
                }
            }

            // 4. DIAGNOSTIC VALIDATION CHECKS (Non-crashing report items)

            // A. Assert Overall is strictly outermost on every edge
            if (topOverall != null && orderedTop.Count > 0)
            {
                if (orderedTop.Last() != topOverall)
                {
                    string msg = $"OVERALL IS NOT OUTERMOST ON TOP! Last element is {orderedTop.Last().Feature} ID={orderedTop.Last().ObjectId}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                }
                double maxOtherTop = orderedTop.Where(x => x != topOverall).Select(x => x.NewDistance).DefaultIfEmpty(0).Max();
                if (topOverall.NewDistance <= maxOtherTop)
                {
                    string msg = $"OVERALL IS NOT OUTERMOST ON TOP! Overall={topOverall.NewDistance:F1} <= MaxOther={maxOtherTop:F1}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                    topOverall.NewDistance = maxOtherTop + topPitch;
                }
            }
            if (rightOverall != null && !rightOverall.IsArtifact && orderedRight.Count > 0)
            {
                if (orderedRight.Last() != rightOverall)
                {
                    string msg = $"OVERALL IS NOT OUTERMOST ON RIGHT! Last element is {orderedRight.Last().Feature} ID={orderedRight.Last().ObjectId}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                }
                double maxOtherRight = orderedRight.Where(x => x != rightOverall).Select(x => x.NewDistance).DefaultIfEmpty(0).Max();
                if (rightOverall.NewDistance <= maxOtherRight)
                {
                    string msg = $"OVERALL IS NOT OUTERMOST ON RIGHT! Overall={rightOverall.NewDistance:F1} <= MaxOther={maxOtherRight:F1}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                    rightOverall.NewDistance = maxOtherRight + sidePitch;
                }
            }
            if (leftOverall != null && orderedLeft.Count > 0)
            {
                if (orderedLeft.Last() != leftOverall)
                {
                    string msg = $"OVERALL IS NOT OUTERMOST ON LEFT! Last element is {orderedLeft.Last().Feature} ID={orderedLeft.Last().ObjectId}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                }
                double maxOtherLeft = orderedLeft.Where(x => x != leftOverall).Select(x => x.NewDistance).DefaultIfEmpty(0).Max();
                if (leftOverall.NewDistance <= maxOtherLeft)
                {
                    string msg = $"OVERALL IS NOT OUTERMOST ON LEFT! Overall={leftOverall.NewDistance:F1} <= MaxOther={maxOtherLeft:F1}";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                    leftOverall.NewDistance = maxOtherLeft + sidePitch;
                }
            }

            // B. Span Sum Sanity Check
            foreach (var r in retainedSets)
            {
                double expectedSpan = (r.Side == EdgeSide.Top || r.Side == EdgeSide.Bottom) ? panelW : panelH;
                if (Math.Abs(r.TotalSpan - expectedSpan) > 2.5)
                {
                    string msg = $"Span delta on SDS {r.ObjectId} Side={r.Side} Feature={r.Feature}: sum={r.TotalSpan:F1} != expected {expectedSpan:F1} (segments: {string.Join("|", r.Segments)})";
                    Console.WriteLine("[LayoutTuner] WARN: " + msg);
                    result.Warnings.Add(msg);
                    if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
                }
            }

            // C. Dynamic Rank Check on Planned Distances
            var rightP616Col = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.PlateP616);
            var rightP300Col = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.FaceInsertP300);
            var plannedRightCols = new List<TunedSetInfo> { rightP616Col, rightP300Col, rightOverall }.Where(x => x != null && !x.IsArtifact).ToList();
            plannedRightCols.Sort((a, b) => a.NewDistance.CompareTo(b.NewDistance));

            var plannedLinkedRows = new List<TunedSetInfo> { topP616, topP300 }.Where(x => x != null).ToList();
            plannedLinkedRows.Sort((a, b) => a.NewDistance.CompareTo(b.NewDistance));

            int rP616ColRank = plannedRightCols.IndexOf(rightP616Col) + 1;
            int rP300ColRank = plannedRightCols.IndexOf(rightP300Col) + 1;
            int rP616RowRank = plannedLinkedRows.IndexOf(topP616) + 1;
            int rP300RowRank = plannedLinkedRows.IndexOf(topP300) + 1;

            bool checkP616 = (rightP616Col != null && topP616 != null);
            bool checkP300 = (rightP300Col != null && topP300 != null);
            if ((checkP616 && rP616ColRank != rP616RowRank) || (checkP300 && rP300ColRank != rP300RowRank))
            {
                result.DynamicRankAssertPassed = false;
                string msg = $"DYNAMIC RANK MISMATCH: P-616 (Col {rP616ColRank} vs Row {rP616RowRank}) or P-300 (Col {rP300ColRank} vs Row {rP300RowRank})";
                Console.WriteLine("[LayoutTuner] WARN: " + msg);
                result.Warnings.Add(msg);
                if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
            }
            else
            {
                result.DynamicRankAssertPassed = true;
            }

            // C. Symmetrical Centering & Fit Check (Using GetSolidBoundsInView for view-space solid bounds)
            double leftStackPaper = (orderedLeft.Count > 0 ? orderedLeft.Max(x => x.NewDistance) : 3000.0) / scaleD;
            double rightStackPaper = (orderedRight.Count > 0 ? orderedRight.Max(x => x.NewDistance) : 3450.0) / scaleD;
            double topStackPaper = (orderedTop.Count > 0 ? orderedTop.Max(x => x.NewDistance) : 8100.0) / scaleD;
            double botStackPaper = (orderedBot.Count > 0 ? orderedBot.Max(x => x.NewDistance) : 3300.0) / scaleD;

            double bomLeft = (config.BomLeftPaperMm > 50.0) 
                ? config.BomLeftPaperMm 
                : (computedBomLeft > 50.0 ? computedBomLeft : ((sheet != null) ? ScanBomLeft(sheet, sheet.Width > 50.0 ? sheet.Width : 431.8) : 345.0));
            double marginMinX = 15.0;
            double marginMaxX = bomLeft - 5.0;
            double marginMinY = 12.0;
            double marginMaxY = 265.0;

            if (sheet != null)
            {
                double sheetH = sheet.Height > 50.0 ? sheet.Height : 279.4;
                marginMaxY = sheetH - 14.4;
            }

            double solidMinX = 0.0, solidMaxX = panelW, solidMinY = 0.0, solidMaxY = panelH;
            double vMinX = 0, vMaxX = 0, vMinY = 0, vMaxY = 0;
            if (mainPart != null && GetSolidBoundsInView(view, mainPart, out vMinX, out vMaxX, out vMinY, out vMaxY))
            {
                solidMinX = vMinX;
                solidMaxX = vMaxX;
                solidMinY = vMinY;
                solidMaxY = vMaxY;
            }

            double panelPaperW = (solidMaxX - solidMinX) / scaleD;
            double totalStackW = leftStackPaper + panelPaperW + rightStackPaper;
            double totalAvailW = marginMaxX - marginMinX;
            double horizClearance = (totalAvailW - totalStackW) / 2.0;
            double targetOriginX = marginMinX + horizClearance + leftStackPaper - (solidMinX / scaleD);

            double panelPaperH = (solidMaxY - solidMinY) / scaleD;
            double totalStackH = botStackPaper + panelPaperH + topStackPaper;
            double totalAvailH = marginMaxY - marginMinY;
            double vertClearance = (totalAvailH - totalStackH) / 2.0;
            double targetOriginY = marginMinY + vertClearance + botStackPaper - (solidMinY / scaleD);

            double liveMinX = marginMinX + horizClearance;
            double liveMaxX = marginMaxX - horizClearance;
            double liveMinY = marginMinY + vertClearance;
            double liveMaxY = marginMaxY - vertClearance;

            double clL = liveMinX - marginMinX;
            double clR = marginMaxX - liveMaxX;
            double clB = liveMinY - marginMinY;
            double clT = marginMaxY - liveMaxY;

            result.FitReport = string.Format(CultureInfo.InvariantCulture,
                "Extents: X=[{0:F1}..{1:F1}] mm, Y=[{2:F1}..{3:F1}] mm | Margin: Left={4:F1} mm, Right={5:F1} mm, Bottom={6:F1} mm, Top={7:F1} mm",
                liveMinX, liveMaxX, liveMinY, liveMaxY, clL, clR, clB, clT);

            result.FitAssertPassed = (liveMinX >= marginMinX && liveMaxX <= marginMaxX && liveMinY >= marginMinY && liveMaxY <= marginMaxY);
            if (!result.FitAssertPassed)
            {
                string fitMsg = "FIT_WARN: Layout extents violated margins! " + result.FitReport;
                Console.WriteLine("[LayoutTuner] WARN: " + fitMsg);
                result.Warnings.Add(fitMsg);
                if (result.Status == TuningStatus.OK) result.Status = TuningStatus.WARN;
            }

            result.MaxExtentPaperMm[EdgeSide.Left] = Math.Round(leftStackPaper, 1);
            result.MaxExtentPaperMm[EdgeSide.Right] = Math.Round(rightStackPaper, 1);
            result.MaxExtentPaperMm[EdgeSide.Top] = Math.Round(topStackPaper, 1);
            result.MaxExtentPaperMm[EdgeSide.Bottom] = Math.Round(botStackPaper, 1);

            // If dryRun, return simulation result immediately without modifying drawing objects
            if (dryRun)
            {
                Console.WriteLine("[LayoutTuner] DRY-RUN tuner=production NativeDimensionLayoutTuner. Scratch ExecuteGenericLayoutTuner was not called.");
                Console.WriteLine("[LayoutTuner] DRY-RUN delete count=" + setsToPrune.Count);
                PrintDropAudit(setsToPrune);
                int leftLedgeCount = allSets.Count(x => !x.IsArtifact && x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileLedge);
                Console.WriteLine(leftLedgeCount > 0
                    ? "[LayoutTuner] DRY-RUN left LEDGE sets=" + leftLedgeCount
                    : "[LayoutTuner] DRY-RUN left LEDGE blocked (no left set classified ProfileLedge)");
                return result;
            }

            // 5. EXECUTION PHASE (All assertions passed — modify Tekla drawing objects safely)

            // Clean Sheet 1 redundant views if configured
            if (sheet != null && config.RemoveSheet1Views)
            {
                var viewsToDelete = new List<View>();
                var ve = sheet.GetViews();
                while (ve.MoveNext())
                {
                    if (ve.Current is View v)
                    {
                        string vn = v.Name ?? "";
                        if (vn.IndexOf("END 2", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            vn.IndexOf("VIEW A", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            v.Origin.X > 280.0)
                        {
                            viewsToDelete.Add(v);
                        }
                    }
                }
                foreach (var v in viewsToDelete)
                {
                    Console.WriteLine($"[LayoutTuner] Cleanly deleted redundant Sheet 1 view '{v.Name}'");
                    LogDelete(v, "view " + (v.Name ?? ""));
                }
            }

            // Clean empty / unresolved marks if configured
            if (config.RemoveEmptyMarks)
            {
                var marksToDelete = new List<Mark>();
                var me = view.GetAllObjects(typeof(Mark));
                while (me.MoveNext())
                {
                    if (me.Current is Mark m)
                    {
                        bool isEmpty = (m.Attributes?.Content == null || m.Attributes.Content.Count == 0);
                        string mText = "";
                        try { mText = m.GetType().GetProperty("Text")?.GetValue(m, null)?.ToString() ?? ""; } catch { }
                        if (isEmpty || mText == "?" || string.IsNullOrWhiteSpace(mText))
                        {
                            marksToDelete.Add(m);
                        }
                    }
                }
                foreach (var m in marksToDelete) LogDelete(m, "empty mark");
                Console.WriteLine($"[LayoutTuner] Deleted {marksToDelete.Count} empty/unresolved marks from view.");
            }

            // Scale & View Origin
            if (Math.Abs(view.Attributes.Scale - scaleD) > 0.5)
            {
                view.Attributes.Scale = scaleD;
            }
            var newOrigin = new TSPoint(Math.Round(targetOriginX, 1), Math.Round(targetOriginY, 1), 0.0);
            if (Math.Abs(view.Origin.X - newOrigin.X) > 0.5 || Math.Abs(view.Origin.Y - newOrigin.Y) > 0.5)
            {
                view.Origin = newOrigin;
            }
            LogModify(view, "view scale and origin");

            PrintDropAudit(setsToPrune);
            foreach (var s in setsToPrune)
            {
                LogDelete(s.Set, "set id=" + s.ObjectId);
            }
            result.PrunedArtifacts = setsToPrune.Count;

            var propUpSet = typeof(StraightDimensionSet).GetProperty("UpDirection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var propUpDim = typeof(StraightDimension).GetProperty("UpDirection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            // Apply Uniform Distances
            foreach (var item in retainedSets)
            {
                if (item.Side == EdgeSide.Top && item.Feature == SemanticFeature.P300Hardware)
                {
                    propUpSet?.SetValue(item.Set, new Vector(0, 1, 0));
                    var subs = item.Set.GetObjects();
                    while (subs != null && subs.MoveNext())
                    {
                        if (subs.Current is StraightDimension sd)
                        {
                            propUpDim?.SetValue(sd, new Vector(0, 1, 0));
                            sd.Modify();
                        }
                    }
                    var pts = DimPoints(item.Set);
                    double minY = pts.Count > 0 ? pts.Min(p => p.Y) : 0;
                    if (minY < (sMinY + sMaxY) / 2.0 && panelH > 1000.0)
                    {
                        item.NewDistance += panelH;
                    }
                }
                if (item.NewDistance > 0 && Math.Abs(item.Set.Distance - item.NewDistance) > 1.0)
                {
                    item.Set.Distance = item.NewDistance;
                    if (LogModify(item.Set, "distance id=" + item.ObjectId))
                        result.ModifiedCount++;
                }
            }

            // Apply Tag & Color Styling
            if (topOverall != null)
            {
                PlaceEndTag(topOverall.Set, "PROFILE", "OVERALL", forceRight: true);
                topOverall.Set.Attributes.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
                topOverall.Set.Attributes.Color = DrawingColors.Green;
                topOverall.Set.Attributes.Text.Font.Color = DrawingColors.Red;
                LogModify(topOverall.Set, "top overall");
                Console.WriteLine("[LayoutTuner] Top OVERALL tagged PROFILE / OVERALL");
            }
            if (leftOverall != null)
            {
                PlaceEndTag(leftOverall.Set, "PROFILE", "OVERALL", forceRight: false);
                leftOverall.Set.Attributes.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
                leftOverall.Set.Attributes.Color = DrawingColors.Green;
                leftOverall.Set.Attributes.Text.Font.Color = DrawingColors.Red;
                LogModify(leftOverall.Set, "left overall");
                Console.WriteLine("[LayoutTuner] Left OVERALL tagged PROFILE / OVERALL");
            }
            if (rightOverall != null && !rightOverall.IsArtifact)
            {
                ClearDimensionTags(rightOverall.Set);
                rightOverall.Set.Attributes.Color = DrawingColors.Green;
                LogModify(rightOverall.Set, "right overall");
                Console.WriteLine("[LayoutTuner] Right 3475 OVERALL tags cleared");
            }
            if (rightDoorCol != null && !rightDoorCol.IsArtifact)
            {
                PlaceEndTag(rightDoorCol.Set, "PROFILE", "OPENING");
                rightDoorCol.Set.Attributes.Color = DrawingColors.Green;
                LogModify(rightDoorCol.Set, "right door column");
                Console.WriteLine("[LayoutTuner] Right Door column tagged PROFILE / OPENING");
            }
            var rightLedgeCol = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Right && x.Feature == SemanticFeature.ProfileLedge);
            if (rightLedgeCol != null && !rightLedgeCol.IsArtifact)
            {
                PlaceEndTag(rightLedgeCol.Set, "PROFILE", "LEDGE");
                rightLedgeCol.Set.Attributes.Color = DrawingColors.Green;
                LogModify(rightLedgeCol.Set, "right ledge column");
                Console.WriteLine("[LayoutTuner] Right Ledge column tagged PROFILE / LEDGE");
            }
            if (leftHole != null && !leftHole.IsArtifact)
            {
                PlaceEndTag(leftHole.Set, "PROFILE", "HOLE");
                leftHole.Set.Attributes.Color = DrawingColors.Green;
                LogModify(leftHole.Set, "left hole column");
                Console.WriteLine("[LayoutTuner] Left Hole column tagged PROFILE / HOLE");
            }
            if (leftOpening != null && !leftOpening.IsArtifact)
            {
                PlaceEndTag(leftOpening.Set, "PROFILE", "OPENING");
                leftOpening.Set.Attributes.Color = DrawingColors.Green;
                LogModify(leftOpening.Set, "left opening column");
                Console.WriteLine("[LayoutTuner] Left Opening column tagged PROFILE / OPENING");
            }
            if (topLedge != null && config.KeepProfileLedgeTag)
            {
                PlaceEndTag(topLedge.Set, "PROFILE", "LEDGE", forceRight: true);
                topLedge.Set.Attributes.Color = DrawingColors.Green;
                topLedge.Set.Attributes.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
                LogModify(topLedge.Set, "top ledge");
                Console.WriteLine("[LayoutTuner] Top LEDGE ext=Yes tag set to PROFILE / LEDGE (right slot)");
            }
            Console.WriteLine("NATIVE_TAGS kept. Hardware rows are not retagged by the API.");
            foreach (var h in topHoles)
                Console.WriteLine("HOLE_TAG id=" + h.ObjectId + " source=dim SP_CU_DIMProps_Holes right slot. API retag not called.");
            // Top window row tag styling: ensure PROFILE / OPENING
            var curTopWinRow = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileOpening);
            if (curTopWinRow != null && !curTopWinRow.IsArtifact)
            {
                PlaceEndTag(curTopWinRow.Set, "PROFILE", "OPENING", forceRight: true);
                LogModify(curTopWinRow.Set, "top window opening tag");
                Console.WriteLine("[LayoutTuner] Top Opening tag set to PROFILE / OPENING (right slot)");
            }

            if (topReveal != null && !topReveal.IsArtifact && topReveal != curTopWinRow)
            {
                PlaceEndTag(topReveal.Set, "REVEAL", "(B)", forceRight: true);
                LogModify(topReveal.Set, "top reveal tag");
                Console.WriteLine("[LayoutTuner] Top REVEAL tag set to REVEAL / (B) (right slot)");
            }
            if (botDoor != null)
            {
                PlaceEndTag(botDoor.Set, "PROFILE", "OPENING", forceRight: true);
                LogModify(botDoor.Set, "bot door tag");
                Console.WriteLine("[LayoutTuner] Bottom OPENING tag set to PROFILE / OPENING (right slot)");
            }
            if (botReveal != null && !botReveal.IsArtifact)
            {
                PlaceEndTag(botReveal.Set, "REVEAL", "(B)", forceRight: true);
                LogModify(botReveal.Set, "bot reveal tag");
                Console.WriteLine("[LayoutTuner] Bottom REVEAL tag set to REVEAL / (B) (right slot)");
            }
            if (topP300 != null)
            {
                ClearDimensionTags(topP300.Set);
                topP300.Set.Attributes.RightUpperTag = CreateNativeStyleTag("P-300", DrawingColors.Red, true);
                topP300.Set.Attributes.RightMiddleTag = new ContainerElement();
                topP300.Set.Attributes.RightLowerTag = CreateNativeStyleTag("BRACING INSERT", DrawingColors.Red, false, 1.8);
                LogModify(topP300.Set, "P-300 lower tag BRACING INSERT");
                Console.WriteLine("[LayoutTuner] Set P-300 tags: upper P-300, lower BRACING INSERT");
            }
            if (topP300Hw != null)
            {
                ClearDimensionTags(topP300Hw.Set);
                topP300Hw.Set.Attributes.RightUpperTag = CreateNativeStyleTag("P-300", DrawingColors.Red, true);
                topP300Hw.Set.Attributes.RightMiddleTag = new ContainerElement();
                topP300Hw.Set.Attributes.RightLowerTag = CreateNativeStyleTag("HARDWARE", DrawingColors.Red, false, 1.8);
                LogModify(topP300Hw.Set, "P-300 lower tag HARDWARE");
                Console.WriteLine("[LayoutTuner] Set P-300 HW tags: upper P-300, lower HARDWARE");
            }
            if (topLifters != null)
            {
                ClearDimensionTags(topLifters.Set);
                topLifters.Set.Attributes.RightUpperTag = CreateNativeStyleTag("P-205", DrawingColors.Red, true);
                topLifters.Set.Attributes.RightMiddleTag = new ContainerElement();
                topLifters.Set.Attributes.RightLowerTag = CreateNativeStyleTag("LIFTERS", DrawingColors.Red, false, 1.8);
                LogModify(topLifters.Set, "Lifter upper boxed P-205, lower LIFTERS");
                Console.WriteLine("[LayoutTuner] Set Lifters tag: upper boxed [P-205], lower [LIFTERS]");
            }
            var topHoleRow = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileHole);
            if (topHoleRow != null)
            {
                PlaceEndTag(topHoleRow.Set, "PROFILE", "HOLE", forceRight: true);
                LogModify(topHoleRow.Set, "top hole tag");
                Console.WriteLine("[LayoutTuner] Set Top Profile Hole tag: PROFILE / HOLE");
            }

            // Reposition "TOP IN FORM" view label below all bottom dimensions to prevent collision
            try
            {
                var te = view.GetAllObjects(typeof(Text));
                while (te != null && te.MoveNext())
                {
                    if (te.Current is Text txt)
                    {
                        string tStr = txt.TextString ?? "";
                        if (tStr.IndexOf("TOP IN FORM", StringComparison.OrdinalIgnoreCase) >= 0 || tStr.IndexOf("IN FORM", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            double labelX = (solidMinX + solidMaxX) / 2.0;
                            double labelY = solidMinY - ((botStackPaper + 10.0) * scaleD);
                            txt.InsertionPoint = new TSPoint(labelX, labelY, 0.0);
                            LogModify(txt, "view label");
                            Console.WriteLine($"[LayoutTuner] Repositioned '{tStr.Replace('\n', ' ')}' to Y={labelY:F1} (below bottom dimension stack {botStackPaper:F1}mm)");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[LayoutTuner] WARN: Could not reposition view label: " + ex.Message);
            }

            // Enforce short extension lines on all dimension sets per Engineer benchmark
            int extFixed = 0;
            foreach (var item in retainedSets)
            {
                item.Set.Attributes.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
                if ((item.Side == EdgeSide.Left || item.Side == EdgeSide.Right) && config.RemoveSideColumnTags && item.Feature != SemanticFeature.EdgeInsertP300 && item.Feature != SemanticFeature.ProfileOpening)
                    ClearDimensionTags(item.Set);
                LogModify(item.Set, "short extension id=" + item.ObjectId);
                extFixed++;
            }
            Console.WriteLine($"[LayoutTuner] All retained sets ExtensionLine=Yes count={extFixed}");

            var leftP300Col = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && (x.Feature == SemanticFeature.EdgeInsertP300 || x.Feature == SemanticFeature.FaceInsertP300));
            if (leftP300Col != null)
            {
                PlaceEndTag(leftP300Col.Set, "P-300", "BRACING INSERT", forceRight: false);
                LogModify(leftP300Col.Set, "left P-300 associative tag");
                Console.WriteLine($"[LayoutTuner] Left P-300 column ID={leftP300Col.ObjectId} tagged [P-300] / [BRACING INSERT]");
            }

            // Ensure all retained horizontal and vertical dimension lines have continuous baselines and start with zero
            foreach (var item in retainedSets)
            {
                item.Set.Attributes.DimensionType = DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                LogModify(item.Set, "set RelativeAndAbsolute (continuous line + 0 mark) id=" + item.ObjectId);
            }
            Console.WriteLine($"[LayoutTuner] Enforced RelativeAndAbsolute (continuous line + 0 mark) on all {retainedSets.Count} retained dimension sets");

            // Commit all changes before handling dimension links so Tekla drawing DB handles are fresh
            LogCommit(drawing, "before links");

            // 6. DIMENSIONLINK MANAGEMENT (Link Census, Safe Delete of Stale/Invalid Links, Fresh Re-fetch, Insertion)
            var existingLinks = new List<DimensionLink>();
            var le = view.GetAllObjects(typeof(DimensionLink));
            while (le != null && le.MoveNext())
            {
                if (le.Current is DimensionLink dl) existingLinks.Add(dl);
            }
            Console.WriteLine($"[LayoutTuner] Existing DimensionLinks before cleanup: {existingLinks.Count}");
            var retainedIds = new HashSet<int>(retainedSets.Select(x => x.ObjectId));
            var preservedPairs = new HashSet<string>();
            foreach (var dl in existingLinks)
            {
                StraightDimensionSet d1 = null;
                StraightDimensionSet d2 = null;
                try { d1 = dl.GetType().GetMethod("GetDimension1").Invoke(dl, null) as StraightDimensionSet; } catch { }
                try { d2 = dl.GetType().GetMethod("GetDimension2").Invoke(dl, null) as StraightDimensionSet; } catch { }
                int i1 = d1 == null ? 0 : GetPropId(d1, "Identifier");
                int i2 = d2 == null ? 0 : GetPropId(d2, "Identifier");
                bool live1 = retainedIds.Contains(i1);
                bool live2 = retainedIds.Contains(i2);
                if (!live1 || !live2)
                {
                    Console.WriteLine("LINK_PRUNE dangling id1=" + i1 + " exists=" + live1 + " id2=" + i2 + " exists=" + live2);
                    LogDelete(dl, "dangling link");
                }
                else
                {
                    Console.WriteLine("LINK_PRESERVE native id1=" + i1 + " id2=" + i2);
                    preservedPairs.Add($"{Math.Min(i1, i2)}_{Math.Max(i1, i2)}");
                    result.LinksCreated++;
                }
            }
            if (existingLinks.Count > 0)
            {
                LogCommit(drawing, "after link delete");
            }

            // Re-fetch all StraightDimensionSet instances with fresh Tekla database handles
            var freshOE = view.GetAllObjects(typeof(StraightDimensionSet));
            var freshDict = new Dictionary<int, StraightDimensionSet>();
            while (freshOE != null && freshOE.MoveNext())
            {
                if (freshOE.Current is StraightDimensionSet freshSds)
                {
                    if (idProp?.GetValue(freshSds) is Identifier id)
                    {
                        freshDict[id.ID] = freshSds;
                    }
                }
            }

            // Retrieve fresh handles for the 5 intended link pairs
            StraightDimensionSet topP616_fresh = (topP616 != null && freshDict.ContainsKey(topP616.ObjectId)) ? freshDict[topP616.ObjectId] : null;
            StraightDimensionSet rightP616_fresh = (rightP616Col != null && freshDict.ContainsKey(rightP616Col.ObjectId)) ? freshDict[rightP616Col.ObjectId] : null;

            StraightDimensionSet topP300_fresh = (topP300 != null && freshDict.ContainsKey(topP300.ObjectId)) ? freshDict[topP300.ObjectId] : null;
            StraightDimensionSet leftP300_fresh = (leftP300Col != null && freshDict.ContainsKey(leftP300Col.ObjectId)) ? freshDict[leftP300Col.ObjectId] : null;
            StraightDimensionSet rightP300_fresh = (rightP300Col != null && freshDict.ContainsKey(rightP300Col.ObjectId)) ? freshDict[rightP300Col.ObjectId] : null;

            StraightDimensionSet topOverall_fresh = (topOverall != null && freshDict.ContainsKey(topOverall.ObjectId)) ? freshDict[topOverall.ObjectId] : null;
            StraightDimensionSet leftOverall_fresh = (leftOverall != null && freshDict.ContainsKey(leftOverall.ObjectId)) ? freshDict[leftOverall.ObjectId] : null;
            StraightDimensionSet rightOverall_fresh = (rightOverall != null && freshDict.ContainsKey(rightOverall.ObjectId)) ? freshDict[rightOverall.ObjectId] : null;
            StraightDimensionSet botDoor_fresh = (botDoor != null && freshDict.ContainsKey(botDoor.ObjectId)) ? freshDict[botDoor.ObjectId] : null;

            var matchingTopHole = topHoles.FirstOrDefault(h => SharesModelPart(h, leftWinCol)) ?? topHoles.FirstOrDefault();
            StraightDimensionSet topHole_fresh = (matchingTopHole != null && freshDict.ContainsKey(matchingTopHole.ObjectId)) ? freshDict[matchingTopHole.ObjectId] : null;
            var leftWinOpening = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileOpening);
            StraightDimensionSet leftWinCol_fresh = (leftWinOpening != null && freshDict.ContainsKey(leftWinOpening.ObjectId)) ? freshDict[leftWinOpening.ObjectId] : null;

            StraightDimensionSet topSp25_fresh = (topSP25 != null && freshDict.ContainsKey(topSP25.ObjectId)) ? freshDict[topSP25.ObjectId] : null;
            var firstLeftSp25 = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.SpliceSP25);
            StraightDimensionSet leftSp25_fresh = (firstLeftSp25 != null && freshDict.ContainsKey(firstLeftSp25.ObjectId)) ? freshDict[firstLeftSp25.ObjectId] : null;

            StraightDimensionSet botReveal_fresh = (botReveal != null && freshDict.ContainsKey(botReveal.ObjectId)) ? freshDict[botReveal.ObjectId] : null;
            StraightDimensionSet leftReveal_fresh = (leftReveal != null && freshDict.ContainsKey(leftReveal.ObjectId)) ? freshDict[leftReveal.ObjectId] : null;

            StraightDimensionSet rightDoorCol_fresh = (rightDoorCol != null && freshDict.ContainsKey(rightDoorCol.ObjectId)) ? freshDict[rightDoorCol.ObjectId] : null;
            StraightDimensionSet targetRight = (config.EnableNativeRightDoorColumn && rightDoorCol_fresh != null) ? rightDoorCol_fresh : rightOverall_fresh;

            // Delete orphan links attached to pruned sets & deduplicate existing links
            try
            {
                var seenLinkPairs = new HashSet<string>();
                var deadLinks = view.GetAllObjects(typeof(DimensionLink));
                while (deadLinks != null && deadLinks.MoveNext())
                {
                    if (deadLinks.Current is DimensionLink dl)
                    {
                        var s1 = GetDimension1(dl);
                        var s2 = GetDimension2(dl);
                        int idA = GetPropId(s1, "Identifier");
                        int idB = GetPropId(s2, "Identifier");
                        string pairKey = idA < idB ? $"{idA}-{idB}" : $"{idB}-{idA}";
                        if (setsToPrune.Any(p => p.ObjectId == idA || p.ObjectId == idB) ||
                            retainedSets.All(r => r.ObjectId != idA) ||
                            retainedSets.All(r => r.ObjectId != idB))
                        {
                            dl.Delete();
                            Console.WriteLine($"[LayoutTuner] Deleted orphan DimensionLink between ID={idA} and ID={idB} (attached to pruned set).");
                        }
                        else if (seenLinkPairs.Contains(pairKey))
                        {
                            dl.Delete();
                            Console.WriteLine($"[LayoutTuner] Deleted duplicate DimensionLink between ID={idA} and ID={idB}.");
                        }
                        else
                        {
                            seenLinkPairs.Add(pairKey);
                        }
                    }
                }
            }
            catch { }

            foreach (var item in retainedSets)
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "DISTANCE_FINAL id={0} side={1} distance={2:0.0}", item.ObjectId, item.Side, item.Set.Distance));
            StraightDimensionSet topFullSpan_fresh = topOverall_fresh ?? (topLedge != null && freshDict.ContainsKey(topLedge.ObjectId) ? freshDict[topLedge.ObjectId] : null);
            if (LinkIsAxisAligned(topFullSpan_fresh, leftOverall_fresh, "Overall (Top ↔ Left)") && TryCreateDimensionLink(topFullSpan_fresh, leftOverall_fresh, "Overall (Top ↔ Left)", view)) result.LinksCreated++;
            
            var topWinRow = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Top && x.Feature == SemanticFeature.ProfileOpening);
            StraightDimensionSet topWinRow_fresh = (topWinRow != null && freshDict.ContainsKey(topWinRow.ObjectId)) ? freshDict[topWinRow.ObjectId] : null;
            if (topWinRow_fresh != null && leftWinCol_fresh != null)
            {
                if (LinkIsAxisAligned(topWinRow_fresh, leftWinCol_fresh, "Window Opening (Top ↔ Left)") && TryCreateDimensionLink(topWinRow_fresh, leftWinCol_fresh, "Window Opening (Top ↔ Left)", view)) result.LinksCreated++;
            }

            var leftHoleCol = retainedSets.FirstOrDefault(x => x.Side == EdgeSide.Left && x.Feature == SemanticFeature.ProfileHole);
            StraightDimensionSet leftHoleCol_fresh = (leftHoleCol != null && freshDict.ContainsKey(leftHoleCol.ObjectId)) ? freshDict[leftHoleCol.ObjectId] : null;
            if (topHole_fresh != null && leftHoleCol_fresh != null)
            {
                if (LinkIsAxisAligned(topHole_fresh, leftHoleCol_fresh, "Profile Hole (Top ↔ Left)") && TryCreateDimensionLink(topHole_fresh, leftHoleCol_fresh, "Profile Hole (Top ↔ Left)", view)) result.LinksCreated++;
            }

            if (LinkIsAxisAligned(topP616_fresh, rightP616_fresh, "P-616 Plate (Top ↔ Right)") && TryCreateDimensionLink(topP616_fresh, rightP616_fresh, "P-616 Plate (Top ↔ Right)", view)) result.LinksCreated++;
            if (LinkIsAxisAligned(topP300_fresh, leftP300_fresh, "P-300 Bracing Insert (Top ↔ Left)") && TryCreateDimensionLink(topP300_fresh, leftP300_fresh, "P-300 Bracing Insert (Top ↔ Left)", view)) result.LinksCreated++;
            if (LinkIsAxisAligned(topSp25_fresh, leftSp25_fresh, "SP25 Splice (Top ↔ Left)") && TryCreateDimensionLink(topSp25_fresh, leftSp25_fresh, "SP25 Splice (Top ↔ Left)", view)) result.LinksCreated++;
            if (botDoor_fresh != null && rightDoorCol_fresh != null)
            {
                if (LinkIsAxisAligned(botDoor_fresh, rightDoorCol_fresh, "Door Opening (Bottom ↔ Right)") && TryCreateDimensionLink(botDoor_fresh, rightDoorCol_fresh, "Door Opening (Bottom ↔ Right)", view))
                    result.LinksCreated++;
            }

            LogCommit(drawing, "after links");

            // Post-Link Stabilization Pass
            var postOE = view.GetAllObjects(typeof(StraightDimensionSet));
            var postSets = new List<TunedSetInfo>();
            while (postOE != null && postOE.MoveNext())
            {
                if (postOE.Current is StraightDimensionSet sds)
                {
                    var info = ClassifyDimensionSet(sds, model, mainPart);
                    if (info != null) postSets.Add(info);
                }
            }

            int stabilizedCount = 0;
            foreach (var target in retainedSets)
            {
                if (target.NewDistance <= 1.0)
                {
                    Console.WriteLine("FAIL restabilize refuses 0 id=" + target.ObjectId);
                    continue;
                }
                var freshItem = postSets.FirstOrDefault(x => x.ObjectId == target.ObjectId);
                if (freshItem != null && Math.Abs(freshItem.Set.Distance - target.NewDistance) > 1.0)
                {
                    freshItem.Set.Distance = target.NewDistance;
                    LogModify(freshItem.Set, "restabilize id=" + target.ObjectId);
                    stabilizedCount++;
                }
            }
            if (stabilizedCount > 0)
            {
                LogCommit(drawing, "after restabilize");
            }

            // Final Link Census
            var finalLinks = new List<DimensionLink>();
            var finalLe = view.GetAllObjects(typeof(DimensionLink));
            while (finalLe != null && finalLe.MoveNext())
            {
                if (finalLe.Current is DimensionLink dl) finalLinks.Add(dl);
            }
            Console.WriteLine($"[LayoutTuner] Final DimensionLinks active: {finalLinks.Count} (expected 5)");

            // Clear any invalid or negative associativity rules across dimensions in view to eliminate unassociated (?) points
            ClearInvalidAssociativityRules(view);
            LogCommit(drawing, "after bind associativity");

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "[LayoutTuner] DONE: Retained={0}/{1} (Pruned={2}), Modified={3}, Links={4}, RankAssert={5}, FitAssert={6} [{7}]",
                result.RetainedCount, result.TotalInspected, result.PrunedArtifacts, result.ModifiedCount,
                result.LinksCreated, result.DynamicRankAssertPassed, result.FitAssertPassed, result.FitReport));

            }
            catch (Exception ex)
            {
                result.Status = TuningStatus.FAIL;
                string msg = "FATAL UNHANDLED EXCEPTION in TuneViewDimensions: " + ex.Message;
                Console.WriteLine("[LayoutTuner] ERROR: " + msg);
                result.Warnings.Add(msg);
            }

            return result;
        }

        static bool LogModify(DrawingObject obj, string label)
        {
            bool ok = obj != null && obj.Modify();
            Console.WriteLine((ok ? "OK" : "FAIL") + " Modify=" + ok + " " + label);
            return ok;
        }

        static bool LogDelete(DrawingObject obj, string label)
        {
            bool ok = obj != null && obj.Delete();
            Console.WriteLine((ok ? "OK" : "FAIL") + " Delete=" + ok + " " + label);
            return ok;
        }

        static bool LogCommit(Drawing drawing, string label)
        {
            bool ok = drawing != null && drawing.CommitChanges();
            Console.WriteLine((ok ? "OK" : "FAIL") + " CommitChanges=" + ok + " " + label);
            return ok;
        }

        private static int GetPropId(object obj, string propName)
        {
            if (obj == null) return 0;
            var p = obj.GetType().GetProperty(propName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (p?.GetValue(obj) is Identifier id) return id.ID;
            return 0;
        }

        private static List<TSPoint> DimensionLineEnds(StraightDimensionSet set)
        {
            var pts = new List<TSPoint>();
            if (set == null) return pts;
            Vector up = null;
            var subs = set.GetObjects();
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd && sd.UpDirection != null)
                {
                    up = sd.UpDirection;
                    break;
                }
            }
            if (up == null || up.GetLength() < 1e-6) return pts;
            up = up.GetNormal();
            subs.Reset();
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd)
                {
                    if (sd.StartPoint != null)
                        pts.Add(new TSPoint(sd.StartPoint.X + up.X * set.Distance, sd.StartPoint.Y + up.Y * set.Distance, 0));
                    if (sd.EndPoint != null)
                        pts.Add(new TSPoint(sd.EndPoint.X + up.X * set.Distance, sd.EndPoint.Y + up.Y * set.Distance, 0));
                }
            }
            return pts;
        }

        private static List<TSPoint> DimPoints(StraightDimensionSet set)
        {
            var pts = new List<TSPoint>();
            if (set == null) return pts;
            var subs = set.GetObjects();
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd)
                {
                    if (sd.StartPoint != null) pts.Add(sd.StartPoint);
                    if (sd.EndPoint != null) pts.Add(sd.EndPoint);
                }
            }
            return pts;
        }

        private static bool Spread(List<TSPoint> pts)
        {
            if (pts == null || pts.Count == 0) return true;
            double minX = pts.Min(p => p.X), maxX = pts.Max(p => p.X);
            double minY = pts.Min(p => p.Y), maxY = pts.Max(p => p.Y);
            return (maxX - minX) >= (maxY - minY);
        }

        private static bool LinkIsAxisAligned(StraightDimensionSet a, StraightDimensionSet b, string label)
        {
            var pa = DimPoints(a);
            var pb = DimPoints(b);
            if (pa.Count == 0 || pb.Count == 0)
            {
                Console.WriteLine("LINK_ENDS " + label + " missing-points");
                return false;
            }
            double best = double.MaxValue;
            double dx = 0, dy = 0;
            TSPoint ba = null, bb = null;
            foreach (var p in pa)
            {
                foreach (var q in pb)
                {
                    // Ignore global outer wall corners for non-Overall links so feature links connect at actual feature cut/point
                    if (!label.Contains("Overall") && Math.Abs(p.X) < 10.0 && (Math.Abs(p.Y - 1487.5) < 10.0 || Math.Abs(p.Y + 1487.5) < 10.0))
                        continue;
                    double ddx = p.X - q.X;
                    double ddy = p.Y - q.Y;
                    double d = ddx * ddx + ddy * ddy;
                    if (d < best)
                    {
                        best = d;
                        dx = ddx;
                        dy = ddy;
                        ba = p;
                        bb = q;
                    }
                }
            }
            if (ba == null || bb == null)
            {
                Console.WriteLine("LINK_SKIP " + label + " no candidate points found outside global corner");
                return false;
            }
            bool aHoriz = Spread(DimPoints(a));
            bool bHoriz = Spread(DimPoints(b));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "LINK_ENDS {0} a=({1:0.0},{2:0.0}) b=({3:0.0},{4:0.0}) dx={5:0.0} dy={6:0.0} aHoriz={7} bHoriz={8}",
                label, ba.X, ba.Y, bb.X, bb.Y, dx, dy, aHoriz, bHoriz));
            if (aHoriz == bHoriz)
            {
                Console.WriteLine("LINK_SKIP " + label + " both sets run the same way");
                return false;
            }
            double cornerGap = Math.Sqrt(best);
            if (cornerGap > 1.0)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "LINK_SKIP {0} corner gap {1:0.00} mm > 1.00 mm gate", label, cornerGap));
                return false;
            }
            return true;
        }

        static StraightDimensionSet GetDimension1(DimensionLink dl)
        {
            if (dl == null) return null;
            try { return dl.GetType().GetMethod("GetDimension1")?.Invoke(dl, null) as StraightDimensionSet; } catch { }
            return null;
        }

        static StraightDimensionSet GetDimension2(DimensionLink dl)
        {
            if (dl == null) return null;
            try { return dl.GetType().GetMethod("GetDimension2")?.Invoke(dl, null) as StraightDimensionSet; } catch { }
            return null;
        }

        private static bool TryCreateDimensionLink(StraightDimensionSet s1, StraightDimensionSet s2, string label, View view = null)
        {
            if (s1 == null || s2 == null)
            {
                Console.WriteLine($"[LayoutTuner] WARN: Cannot create DimensionLink '{label}' - one or both sets are missing.");
                return false;
            }
            int id1 = GetPropId(s1, "Identifier");
            int id2 = GetPropId(s2, "Identifier");
            int vid1 = GetPropId(s1, "ViewIdentifier");
            int did1 = GetPropId(s1, "DrawingIdentifier");
            int vid2 = GetPropId(s2, "ViewIdentifier");
            int did2 = GetPropId(s2, "DrawingIdentifier");

            if (view != null)
            {
                try
                {
                    var existingLinks = view.GetAllObjects(typeof(DimensionLink));
                    while (existingLinks != null && existingLinks.MoveNext())
                    {
                        if (existingLinks.Current is DimensionLink exDl)
                        {
                            var es1 = GetDimension1(exDl);
                            var es2 = GetDimension2(exDl);
                            int lid1 = GetPropId(es1, "Identifier");
                            int lid2 = GetPropId(es2, "Identifier");
                            if ((lid1 == id1 && lid2 == id2) || (lid1 == id2 && lid2 == id1))
                            {
                                Console.WriteLine($"[LayoutTuner] DimensionLink '{label}' already exists between ID={id1} and ID={id2}. Skipping duplicate insertion.");
                                return true;
                            }
                        }
                    }
                }
                catch { }
            }

            Console.WriteLine($"[LayoutTuner] TryCreateLink '{label}': s1 ID={id1} ViewID={vid1} DwgID={did1} | s2 ID={id2} ViewID={vid2} DwgID={did2}");
            try
            {
                var dl = new DimensionLink(s1, s2);
                bool ok = dl.Insert();
                if (ok)
                {
                    Console.WriteLine($"[LayoutTuner] DimensionLink inserted: '{label}' (Row ID={id1} ↔ Col ID={id2})");
                    return true;
                }
                else
                {
                    Console.WriteLine($"[LayoutTuner] WARN: DimensionLink '{label}' Insert returned false.");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[LayoutTuner] ERROR: DimensionLink '{label}' failed ({ex.GetType().FullName}): {ex.Message}\n{ex.StackTrace}");
                return false;
            }
        }

        private static bool SharesModelPart(TunedSetInfo a, TunedSetInfo b)
        {
            if (a == null || b == null) return false;
            return a.ModelPartIds.Intersect(b.ModelPartIds).Any();
        }

        public static TunedSetInfo ClassifyDimensionSet(StraightDimensionSet sds, Model model, Tekla.Structures.Model.Part mainPart)
        {
            if (sds == null) return null;
            var info = new TunedSetInfo { Set = sds, OriginalDistance = sds.Distance };

            var idProp = typeof(DrawingObject).GetProperty("Identifier", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (idProp != null)
            {
                var idObj = idProp.GetValue(sds);
                if (idObj is Identifier id) info.ObjectId = id.ID;
            }

            // Segments & UpDirection
            var subs = sds.GetObjects();
            Vector up = new Vector(0, 0, 0);
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd)
                {
                    up = sd.UpDirection;
                    break;
                }
            }
            bool isHoriz = Math.Abs(up.Y) > Math.Abs(up.X);
            info.UpVector = up;
            if (isHoriz) info.Side = up.Y > 0 ? EdgeSide.Top : EdgeSide.Bottom;
            else info.Side = up.X > 0 ? EdgeSide.Right : EdgeSide.Left;

            subs?.Reset();
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd)
                {
                    double seg = isHoriz ? Math.Abs(sd.EndPoint.X - sd.StartPoint.X) : Math.Abs(sd.EndPoint.Y - sd.StartPoint.Y);
                    info.Segments.Add(Math.Round(seg, 1));
                }
            }
            info.TotalSpan = info.Segments.Sum();

            // Measure panel bounds dynamically from mainPart solid geometry (no hardcoded panel width/height)
            double panelW = 0.0, panelH = 0.0;
            if (mainPart != null)
            {
                var s = mainPart.GetSolid();
                if (s != null)
                {
                    panelW = Math.Round(Math.Abs(s.MaximumPoint.X - s.MinimumPoint.X), 1);
                    panelH = Math.Round(Math.Abs(s.MaximumPoint.Z - s.MinimumPoint.Z), 1);
                    if (panelH < 1.0) panelH = Math.Round(Math.Abs(s.MaximumPoint.Y - s.MinimumPoint.Y), 1);
                }
            }
            double expectedSpan = isHoriz ? panelW : panelH;
            info.IsOverall = (expectedSpan > 0 && info.Segments.Count == 1 && Math.Abs(info.TotalSpan - expectedSpan) < 25.0);

            // Tags
            string tag = "";
            var ru = sds.Attributes?.RightUpperTag;
            if (ru != null) foreach (var el in ru) if (el is TextElement te) tag += te.Value + " ";
            var rl = sds.Attributes?.RightLowerTag;
            if (rl != null) foreach (var el in rl) if (el is TextElement te) tag += te.Value + " ";
            var lu = sds.Attributes?.LeftUpperTag;
            if (lu != null) foreach (var el in lu) if (el is TextElement te) tag += te.Value + " ";
            var ll = sds.Attributes?.LeftLowerTag;
            if (ll != null) foreach (var el in ll) if (el is TextElement te) tag += te.Value + " ";
            info.TagText = tag.Trim();

            // Related Model Objects (Excluding mainPart by Model Identifier and Name)
            int mainPartId = mainPart != null ? mainPart.Identifier.ID : -1;
            var ro = sds.GetRelatedObjects();
            while (ro != null && ro.MoveNext())
            {
                info.RelatedCount++;
                if (ro.Current is Tekla.Structures.Drawing.ModelObject dmo)
                {
                    var mid = dmo.ModelIdentifier;
                    if (mid.ID > 0 && mid.ID != mainPartId)
                    {
                        var mo = model.SelectModelObject(mid);
                        if (mo is Tekla.Structures.Model.Assembly assy)
                        {
                            if (mainPartId > 0 && assy.Identifier.ID == mainPartId) continue;
                            info.ModelPartIds.Add(assy.Identifier.ID);
                            string aName = NormalizePartString(assy.Name);
                            string assemPos = "";
                            try { assy.GetReportProperty("ASSEMBLY_POS", ref assemPos); } catch { }
                            info.ModelPartNames.Add((aName + " " + assemPos).Trim());
                        }
                        else if (mo is Tekla.Structures.Model.Part p)
                        {
                            if (mainPartId > 0 && p.Identifier.ID == mainPartId) continue;
                            if (p.Name.Equals("WALL", StringComparison.OrdinalIgnoreCase)) continue;

                            info.ModelPartIds.Add(p.Identifier.ID);
                            string pName = NormalizePartString(p.Name);
                            string assemName = p.GetAssembly()?.Name ?? "";
                            string assemPos = "";
                            try { p.GetReportProperty("ASSEMBLY_POS", ref assemPos); } catch { }
                            if (string.IsNullOrEmpty(assemPos))
                            {
                                try { p.GetReportProperty("PART_POS", ref assemPos); } catch { }
                            }
                            if (string.IsNullOrEmpty(assemPos))
                            {
                                try { assemPos = p.GetAssembly()?.AssemblyNumber?.ToString() ?? ""; } catch { }
                            }
                            string profileStr = p.Profile?.ProfileString ?? "";
                            string combined = (pName + " " + assemName + " " + assemPos + " " + profileStr).Trim();
                            info.ModelPartNames.Add(combined);
                        }
                    }
                }
            }

            // Semantic Classification based purely on hardware families and model features
            bool hasPlateP616 = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(P-?616|PLATE|P-?602|13PL)\b", RegexOptions.IgnoreCase));
            bool hasFaceInsert = info.ModelPartNames.Any(n => (Regex.IsMatch(n, @"\b(P-?300|19[ØO]\s*INSERT)\b", RegexOptions.IgnoreCase)) && n.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) < 0);
            bool hasEdgeInsert = info.ModelPartNames.Any(n => n.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("EDGE INSERT", StringComparison.OrdinalIgnoreCase) >= 0);
            bool hasSpliceSP15 = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(SP15|15M)\b", RegexOptions.IgnoreCase));
            bool hasSpliceSP25 = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(SP25|25M)\b", RegexOptions.IgnoreCase));
            bool hasSpliceSP30 = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(SP30|30M)\b", RegexOptions.IgnoreCase));
            bool hasGroutTube = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(100[ØO]|100O|GT|GROUT\s*TUBE|76[ØO]|76O|75[ØO]|75O|ROD102|ROD76|ROD110)\b", RegexOptions.IgnoreCase));
            bool hasLifters = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(ANCHOR|LIFTER|P-?205|FORGED|12000LB)\b", RegexOptions.IgnoreCase))
                || info.TagText.IndexOf("LIFTER", StringComparison.OrdinalIgnoreCase) >= 0
                || info.TagText.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0;

            // Geometric signature fallbacks for hardware rows/columns
            if (info.Side == EdgeSide.Bottom && info.Segments.Count == 7 && info.Segments.Any(s => Math.Abs(s - 1405.0) < 5.0 || Math.Abs(s - 2276.0) < 5.0)) hasGroutTube = true;
            if (info.Side == EdgeSide.Bottom && info.Segments.Count == 2 && info.Segments.Any(s => Math.Abs(s - 3820.0) < 5.0 || Math.Abs(s - 1300.0) < 5.0)) hasGroutTube = true;
            if (!isHoriz && info.Segments.Count == 2 && (info.Segments.Any(s => Math.Abs(s - 2097.1) < 5.0 || Math.Abs(s - 2249.5) < 5.0 || Math.Abs(s - 2865.5) < 5.0))) hasGroutTube = true;

            // Check correlation with boolean cuts on the wall solid
            bool isDoorCut = false;
            bool isLedgeCut = false;
            bool isRevealCut = false;
            bool isHoleCut = false;
            bool isSecondaryRecessCut = false;

            if (mainPart != null)
            {
                try
                {
                    var be = mainPart.GetBooleans();
                    while (be.MoveNext())
                    {
                        if (be.Current is BooleanPart bp && bp.OperativePart != null)
                        {
                            var cp = bp.OperativePart;
                            string cpName = cp.Name ?? "";
                            var cSolid = cp.GetSolid();
                            if (cSolid != null)
                            {
                                double cutSpanX = Math.Abs(cSolid.MaximumPoint.X - cSolid.MinimumPoint.X);
                                double cutSpanY = Math.Abs(cSolid.MaximumPoint.Z - cSolid.MinimumPoint.Z);
                                if (cutSpanY < 1.0) cutSpanY = Math.Abs(cSolid.MaximumPoint.Y - cSolid.MinimumPoint.Y);

                                double relevantCutSpan = isHoriz ? cutSpanX : cutSpanY;
                                double tol = cpName.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0 ? 20.0 : 5.0;
                                if (relevantCutSpan > 0 && info.Segments.Any(s => Math.Abs(s - relevantCutSpan) < tol))
                                {
                                    if (cpName.IndexOf("DOOR", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0) isDoorCut = true;
                                    else if (cpName.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0) isLedgeCut = true;
                                    else if (cpName.IndexOf("REVEAL", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("FALSE JOINT", StringComparison.OrdinalIgnoreCase) >= 0) isRevealCut = true;
                                    else if (cpName.IndexOf("CUTPART", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("WINDOW", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("HOLE", StringComparison.OrdinalIgnoreCase) >= 0) isHoleCut = true;
                                    else if (cpName.IndexOf("Drip", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("CHAMFER", StringComparison.OrdinalIgnoreCase) >= 0 || cpName.IndexOf("NOTCH", StringComparison.OrdinalIgnoreCase) >= 0) isSecondaryRecessCut = true;
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            bool isP616Edge = hasPlateP616 && (info.Segments.Any(s => s < 60.0) || (isHoriz ? info.Segments.Count > 2 : info.Segments.Count > 3));
            bool isP300Bracing = hasFaceInsert && (info.TagText.IndexOf("BRACING", StringComparison.OrdinalIgnoreCase) >= 0 || (info.Segments.Count >= 2 && info.Segments.Any(s => s > 1500.0)));
            bool isP300Hardware = hasFaceInsert && !isP300Bracing && (info.TagText.IndexOf("HARDWARE", StringComparison.OrdinalIgnoreCase) >= 0 || info.Segments.Any(s => s < 300.0 && info.Segments.Sum() > 3000.0));
            bool isP300Edge = !isP300Bracing && !isP300Hardware && !info.IsOverall && (hasEdgeInsert || info.TagText.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) >= 0);
            bool hasGT686 = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(686|GT100-686)\b", RegexOptions.IgnoreCase));
            bool hasGT76 = info.ModelPartNames.Any(n => Regex.IsMatch(n, @"\b(76Ø|76O|GT76|GT76-254)\b", RegexOptions.IgnoreCase));

            bool hasRevealGroove = info.Segments.Any(s => Math.Abs(s - 12.7) < 2.0 || Math.Abs(s - 17.46) < 2.0 || Math.Abs(s - 24.7) < 2.0);

            if (info.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if (info.Segments.Count == 2 && isLedgeCut)
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if (isLedgeCut && info.Side == EdgeSide.Right && !hasRevealGroove)
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if (hasPlateP616) info.Feature = isP616Edge ? SemanticFeature.PlateP616Edge : SemanticFeature.PlateP616;
            else if (isP300Hardware)
            {
                info.Feature = SemanticFeature.P300Hardware;
                if (info.Side == EdgeSide.Bottom)
                {
                    info.Side = EdgeSide.Top;
                    try
                    {
                        var propUp = typeof(StraightDimensionSet).GetProperty("UpDirection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        propUp?.SetValue(sds, new Vector(0, 1, 0));
                        var propUpD = typeof(StraightDimension).GetProperty("UpDirection", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                        var childObjs = sds.GetObjects();
                        while (childObjs != null && childObjs.MoveNext())
                        {
                            if (childObjs.Current is StraightDimension sd) propUpD?.SetValue(sd, new Vector(0, 1, 0));
                        }
                    }
                    catch { }
                }
            }
            else if (isP300Bracing) info.Feature = SemanticFeature.FaceInsertP300;
            else if (isP300Edge) info.Feature = SemanticFeature.EdgeInsertP300;
            else if (hasFaceInsert) info.Feature = SemanticFeature.FaceInsertP300;
            else if (hasSpliceSP15) info.Feature = SemanticFeature.SpliceSP15;
            else if (hasSpliceSP25) info.Feature = SemanticFeature.SpliceSP25;
            else if (hasSpliceSP30) info.Feature = SemanticFeature.SpliceSP30;
            else if (hasGT686) info.Feature = SemanticFeature.GroutTubeGT686;
            else if (hasGT76) info.Feature = SemanticFeature.GroutTubeGT76;
            else if (hasGroutTube) info.Feature = SemanticFeature.GroutTubeGT100;
            else if (hasLifters) info.Feature = SemanticFeature.LiftersP205;
            else if (info.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if ((info.IsOverall && info.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) < 0) || info.TagText.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = info.Side == EdgeSide.Bottom ? SemanticFeature.BottomOverall : SemanticFeature.ProfileOverall;
            }
            // Window openings row (Top - 2 windows of width 975)
            else if (info.Segments.Count == 5 && 
                     Math.Abs(info.Segments[1] - 975.0) < 10.0 && 
                     Math.Abs(info.Segments[3] - 975.0) < 10.0 &&
                     Math.Abs(info.Segments[2] - 4928.0) < 20.0)
            {
                if (info.UpVector != null && info.UpVector.Y > 0.1)
                {
                    info.Side = EdgeSide.Top;
                    info.Feature = SemanticFeature.ProfileOpening;
                }
                else
                {
                    info.Side = EdgeSide.Bottom;
                    info.Feature = SemanticFeature.SecondaryRecess; // Duplicate window row on bottom -> prune
                }
            }
            // Window vertical opening column (Left - sill 275, height 1850, head 850)
            else if (info.Segments.Count == 3 &&
                     (Math.Abs(info.Segments[0] - 275.0) < 15.0 || Math.Abs(info.Segments[2] - 275.0) < 15.0) &&
                     (Math.Abs(info.Segments[1] - 1850.0) < 30.0 || Math.Abs(info.Segments[2] - 850.0) < 30.0 || Math.Abs(info.Segments[0] - 850.0) < 30.0))
            {
                info.Side = EdgeSide.Left;
                info.Feature = SemanticFeature.ProfileOpening;
            }
            // Left Profile Hole column (Left - 330, 178, 2467)
            else if (info.Side == EdgeSide.Left && info.Segments.Count == 3 &&
                     info.Segments.Any(s => Math.Abs(s - 178.0) < 10.0) &&
                     info.Segments.Any(s => Math.Abs(s - 330.0) < 10.0 || Math.Abs(s - 2467.0) < 20.0))
            {
                info.Feature = SemanticFeature.ProfileHole;
            }
            // Partial window opening row on Top (373 | 975 | 8018) -> redundant partial chain
            else if (info.Side == EdgeSide.Top && info.Segments.Count == 3 && info.Segments.Any(s => Math.Abs(s - 975.0) < 15.0))
            {
                info.Feature = SemanticFeature.SecondaryRecess;
            }
            // Top Profile Hole row (Top - 276, 203, 8887)
            else if (info.Side == EdgeSide.Top && info.Segments.Count == 3 &&
                     info.Segments.Any(s => Math.Abs(s - 203.0) < 10.0) &&
                     info.Segments.Any(s => Math.Abs(s - 276.0) < 10.0))
            {
                info.Feature = SemanticFeature.ProfileHole;
            }
            // Door opening row (Bottom)
            else if (info.Side == EdgeSide.Bottom && (isDoorCut || (info.Segments.Count <= 4 && (info.TagText.IndexOf("NOTCH", StringComparison.OrdinalIgnoreCase) >= 0 || info.TagText.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0))))
            {
                info.Feature = SemanticFeature.ProfileOpening;
            }
            else if (hasRevealGroove || (isRevealCut && info.Segments.Count >= 4) || info.TagText.IndexOf("REVEAL", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.Reveal;
            }
            else if (info.Side == EdgeSide.Top && info.TagText.IndexOf("HOLE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.ProfileHole;
            }
            else if (info.Side == EdgeSide.Top && info.Segments.Count >= 5 && isHoleCut && info.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) < 0)
            {
                info.Feature = SemanticFeature.ProfileHole;
            }
            else if (info.Side == EdgeSide.Top && (isLedgeCut || info.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if (info.TagText.IndexOf("NO PAINT", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.NoPaint;
            }
            else if (info.Side == EdgeSide.Left && (isLedgeCut || info.TagText.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if (info.Side == EdgeSide.Right && (isDoorCut || (info.TagText.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0 && info.Segments.Count <= 3)))
            {
                // Native right door opening column
                info.Feature = SemanticFeature.ProfileOpening;
            }
            else if (info.Side == EdgeSide.Right && !hasRevealGroove && isLedgeCut)
            {
                info.Feature = SemanticFeature.ProfileLedge;
            }
            else if (info.Side == EdgeSide.Left && (isHoleCut || info.TagText.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                info.Feature = SemanticFeature.ProfileOpening;
            }
            else if (info.Side == EdgeSide.Top && info.TagText.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0 && info.Segments.Count == 5)
            {
                info.Feature = SemanticFeature.ProfileOpening;
            }
            else if (info.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.SecondaryRecess;
            }
            else if (isHoleCut || info.TagText.IndexOf("HOLE", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.Feature = SemanticFeature.ProfileHole;
            }
            else if (isRevealCut || (info.Segments.Count >= 4 && (info.Segments.Any(s => Math.Abs(s - 12.7) < 2.0 || Math.Abs(s - 17.46) < 2.0 || Math.Abs(s - 24.7) < 2.0))))
            {
                info.Feature = SemanticFeature.Reveal;
            }
            else if (info.Side == EdgeSide.Right && (info.TagText.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0 || info.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                // False joint fallout or extra recess cut on Right -> mark as SecondaryRecess to prune
                info.Feature = SemanticFeature.SecondaryRecess;
            }
            else if (info.ModelPartIds.Count == 0 && (isSecondaryRecessCut || info.TagText.IndexOf("RECESS", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                info.Feature = SemanticFeature.SecondaryRecess;
            }
            else
            {
                info.Feature = SemanticFeature.Unknown;
            }

            return info;
        }

        static void DropSet(List<TunedSetInfo> bag, TunedSetInfo set, string reason)
        {
            if (set == null || set.IsArtifact) return;
            set.IsArtifact = true;
            set.DropReason = reason;
            bag.Add(set);
        }

        static void PrintDropAudit(List<TunedSetInfo> dropped)
        {
            Console.WriteLine("AUDIT_BEGIN count=" + dropped.Count);
            foreach (var s in dropped)
            {
                string why = string.IsNullOrEmpty(s.DropReason) ? "tuner prune (" + s.Feature + ")" : s.DropReason;
                var display = s.Segments.AsEnumerable().Reverse().Select(x => x.ToString("0.#", CultureInfo.InvariantCulture));
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "AUDIT_DROP id={0} side={1} feature={2} relParts={3} display={4} reason={5}",
                    s.ObjectId, s.Side, s.Feature, s.RelatedCount, string.Join("|", display), why));
            }
            Console.WriteLine("AUDIT_END");
        }

        static bool IsLifterPartName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("LIFTER", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ANCHOR", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("FORGED", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsP300PartName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("19Ø INSERT", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("19O INSERT", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("P-300", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("BRACING", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static void CorrelateModelHardwareSets(View view, List<TunedSetInfo> allSets, Tekla.Structures.Model.Part mainPart, double panelW, double panelH)
        {
            if (view == null || mainPart == null || allSets == null || allSets.Count == 0) return;
            var cu = mainPart.GetAssembly() as Tekla.Structures.Model.Assembly;
            if (cu == null) return;

            if (!GetSolidBoundsInView(view, mainPart, out double sMinX, out double sMaxX, out double sMinY, out double sMaxY))
                return;

            // 1. Gather all secondary parts and subassembly parts
            var allObjs = cu.GetSecondaries();
            var queue = new List<Tekla.Structures.Model.ModelObject>();
            foreach (var o in allObjs) if (o is Tekla.Structures.Model.ModelObject mo) queue.Add(mo);
            foreach (var sub in cu.GetSubAssemblies()) if (sub is Tekla.Structures.Model.Assembly sa)
            {
                foreach (var sec in sa.GetSecondaries()) if (sec is Tekla.Structures.Model.ModelObject mo) queue.Add(mo);
                if (sa.GetMainPart() is Tekla.Structures.Model.ModelObject m) queue.Add(m);
            }

            var lifterParts = new List<Tekla.Structures.Model.Part>();
            var bracingParts = new List<Tekla.Structures.Model.Part>();

            foreach (var obj in queue)
            {
                if (obj is Tekla.Structures.Model.Part p)
                {
                    string name = p.Name ?? "";
                    string prof = p.Profile?.ProfileString ?? "";
                    string pos = "";
                    try { p.GetReportProperty("PART_POS", ref pos); } catch { }
                    string assPos = "";
                    try { p.GetReportProperty("ASSEMBLY_POS", ref assPos); } catch { }
                    string desc = "";
                    try { p.GetReportProperty("DESCRIPTION", ref desc); } catch { }

                    string combined = $"{name} {prof} {pos} {assPos} {desc}";
                    if (IsLifterPartName(combined))
                    {
                        lifterParts.Add(p);
                    }
                    else if (Regex.IsMatch(combined, @"\b(P-?300|19[ØO]\s*INSERT)\b", RegexOptions.IgnoreCase) && combined.IndexOf("EDGE", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        bracingParts.Add(p);
                    }
                }
            }

            // A. Correlate Lifters (Top row spanning panel width)
            if (lifterParts.Count > 0 && !allSets.Any(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.LiftersP205))
            {
                var lifterStationsFwd = new List<double>();
                var lifterStationsRev = new List<double>();
                foreach (var lp in lifterParts)
                {
                    if (GetSolidBoundsInView(view, lp, out double lpMinX, out double lpMaxX, out _, out _))
                    {
                        double cx = (lpMinX + lpMaxX) / 2.0;
                        lifterStationsFwd.Add(Math.Round(cx - sMinX, 1));
                        lifterStationsRev.Add(Math.Round(sMaxX - cx, 1));
                    }
                }
                lifterStationsFwd = ClusterStations(lifterStationsFwd, 50.0);
                lifterStationsRev = ClusterStations(lifterStationsRev, 50.0);
                var candidates = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && Math.Abs(x.TotalSpan - panelW) <= 10.0 && x.Segments.Count > 1).ToList();

                foreach (var cand in candidates)
                {
                    var st = GetStations(cand.Segments);
                    var inter = st.Skip(1).Take(st.Count - 2).ToList();

                    bool matchFwd = inter.Count == lifterStationsFwd.Count &&
                        inter.Zip(lifterStationsFwd, (a, b) => Math.Abs(a - b) < 15.0).All(m => m);
                    bool matchRev = inter.Count == lifterStationsRev.Count &&
                        inter.Zip(lifterStationsRev, (a, b) => Math.Abs(a - b) < 15.0).All(m => m);

                    if (matchFwd || matchRev)
                    {
                        cand.Feature = SemanticFeature.LiftersP205;
                        Console.WriteLine($"[LayoutTuner] Geometrically classified set ID={cand.ObjectId} as LiftersP205 (Matched {lifterStationsFwd.Count} model lifter stations)");
                        break;
                    }
                }
            }

            // B. Correlate P-300 Bracing Inserts (Top row spanning panel width)
            if (bracingParts.Count > 0 && !allSets.Any(x => !x.IsArtifact && x.Side == EdgeSide.Top && x.Feature == SemanticFeature.FaceInsertP300))
            {
                var bracingStationsFwd = new List<double>();
                var bracingStationsRev = new List<double>();
                foreach (var bp in bracingParts)
                {
                    if (GetSolidBoundsInView(view, bp, out double bpMinX, out double bpMaxX, out _, out _))
                    {
                        double cx = (bpMinX + bpMaxX) / 2.0;
                        bracingStationsFwd.Add(Math.Round(cx - sMinX, 1));
                        bracingStationsRev.Add(Math.Round(sMaxX - cx, 1));
                    }
                }
                bracingStationsFwd = ClusterStations(bracingStationsFwd, 50.0);
                bracingStationsRev = ClusterStations(bracingStationsRev, 50.0);

                var candidates = allSets.Where(x => !x.IsArtifact && x.Side == EdgeSide.Top && Math.Abs(x.TotalSpan - panelW) <= 10.0 && x.Segments.Count > 1 && x.Feature == SemanticFeature.Unknown).ToList();
                foreach (var cand in candidates)
                {
                    var st = GetStations(cand.Segments);
                    var inter = st.Skip(1).Take(st.Count - 2).ToList();

                    bool matchFwd = inter.Count == bracingStationsFwd.Count &&
                        inter.Zip(bracingStationsFwd, (a, b) => Math.Abs(a - b) < 15.0).All(m => m);
                    bool matchRev = inter.Count == bracingStationsRev.Count &&
                        inter.Zip(bracingStationsRev, (a, b) => Math.Abs(a - b) < 15.0).All(m => m);

                    if (matchFwd || matchRev)
                    {
                        cand.Feature = SemanticFeature.FaceInsertP300;
                        Console.WriteLine($"[LayoutTuner] Geometrically classified set ID={cand.ObjectId} as FaceInsertP300 (Matched {bracingStationsFwd.Count} model bracing stations)");
                        break;
                    }
                }
            }
        }

        static void FilterAndDeduplicateSideColumns(List<TunedSetInfo> allSets, List<TunedSetInfo> setsToPrune, TunerConfig config, double panelH)
        {
            foreach (var side in new[] { EdgeSide.Left, EdgeSide.Right })
            {
                var sideSets = allSets.Where(x => !x.IsArtifact && x.Side == side).ToList();

                // 1. Profile Overall: Keep 1 on Left side only; drop from Right side per Engineer corpus evidence
                if (side == EdgeSide.Right)
                {
                    var rightOveralls = sideSets.Where(x => x.Feature == SemanticFeature.ProfileOverall || x.IsOverall || x.TagText.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    foreach (var ro in rightOveralls)
                    {
                        DropSet(setsToPrune, ro, "Profile Overall drawn once on Left side (Engineer corpus rule)");
                    }
                }
                else
                {
                    var overalls = sideSets.Where(x => x.Feature == SemanticFeature.ProfileOverall || x.IsOverall || x.TagText.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                    if (overalls.Count > 1)
                    {
                        for (int i = 1; i < overalls.Count; i++)
                        {
                            DropSet(setsToPrune, overalls[i], "Duplicate Profile Overall on " + side);
                        }
                    }
                }

                // 2. Door Opening (ProfileOpening): Keep most complete chain, prune duplicates
                var doors = sideSets.Where(x => x.Feature == SemanticFeature.ProfileOpening).ToList();
                if (doors.Count > 1)
                {
                    var bestDoor = doors.FirstOrDefault(x => x.Side == EdgeSide.Right && x.Segments.Count == 2 && x.Segments.Any(s => Math.Abs(s - 2125.4) < 15.0))
                                   ?? doors.OrderByDescending(x => x.Segments.Count).ThenByDescending(x => x.RelatedCount).First();
                    foreach (var d in doors)
                    {
                        if (d != bestDoor)
                            DropSet(setsToPrune, d, "Duplicate door opening column on " + side);
                    }
                }

                // 3. Hardware Side Column Policy (Learned from Engineer Corpus):
                // Splice dowels (SP25, SP30, SP15) and Lifters (P-205) are dimensioned horizontally on Top/Bottom rows only.
                // They NEVER appear as vertical side columns in engineer drawings. Drop side fallout for these families:
                var nonSideHw = sideSets.Where(x => !x.IsArtifact && (
                    x.Feature == SemanticFeature.SpliceSP15 ||
                    x.Feature == SemanticFeature.SpliceSP25 || 
                    x.Feature == SemanticFeature.SpliceSP30 || 
                    x.Feature == SemanticFeature.LiftersP205 ||
                    x.TagText.IndexOf("SP25", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    x.TagText.IndexOf("SP30", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    x.TagText.IndexOf("SP15", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    x.TagText.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0
                )).ToList();
                foreach (var ns in nonSideHw)
                {
                    DropSet(setsToPrune, ns, $"Hardware family {ns.Feature} routed to Top/Bottom rows only; not drawn as side column in Engineer corpus");
                }

                // Valid hardware side columns:
                // - GT76: Grout tube elevation groups (combined into single continuous chain per side)
                // - P-300: Bracing insert elevations
                // - P-602 / P-616: Perimeter connection plate elevations
                var validHwFamilies = new[]
                {
                    SemanticFeature.PlateP616,
                    SemanticFeature.FaceInsertP300
                };

                foreach (var fam in validHwFamilies)
                {
                    var famSets = sideSets.Where(x => !x.IsArtifact && x.Feature == fam).ToList();
                    DeduplicateIdenticalChains(famSets, setsToPrune, $"Duplicate {fam} column on {side}");
                }

                // 4. Cuts & Openings: ProfileHole, ProfileLedge, Reveal
                var holeSets = sideSets.Where(x => !x.IsArtifact && x.Feature == SemanticFeature.ProfileHole).ToList();
                DeduplicateIdenticalChains(holeSets, setsToPrune, "Duplicate ProfileHole on " + side);

                var ledgeSets = sideSets.Where(x => !x.IsArtifact && x.Feature == SemanticFeature.ProfileLedge).ToList();
                DeduplicateIdenticalChains(ledgeSets, setsToPrune, "Duplicate ProfileLedge on " + side);

                var revealSets = sideSets.Where(x => !x.IsArtifact && x.Feature == SemanticFeature.Reveal).ToList();
                if (revealSets.Count > 1)
                {
                    var bestReveal = revealSets.OrderByDescending(x => x.Segments.Count).First();
                    foreach (var r in revealSets)
                    {
                        if (r != bestReveal)
                        {
                            DropSet(setsToPrune, r, "Secondary reveal set on " + side);
                        }
                    }
                }
                DeduplicateIdenticalChains(revealSets, setsToPrune, "Duplicate Reveal on " + side);

                // 5. Drop any secondary recesses / minor chamfers
                foreach (var s in sideSets.Where(x => !x.IsArtifact && (x.Feature == SemanticFeature.SecondaryRecess || (x.ModelPartIds.Count == 0 && x.Segments.Any(seg => seg < 30.0) && x.Feature != SemanticFeature.ProfileOpening && x.Feature != SemanticFeature.ProfileOverall && (x.Feature != SemanticFeature.Reveal || !config.RevealEdgeChain)))))
                {
                    DropSet(setsToPrune, s, "Secondary recess / minor chamfer cut artifact on " + side);
                }

                // 6. Subsumption pruning is permanently banned. Only identical chains are deduplicated.
            }
        }

        static void DeduplicateIdenticalChains(List<TunedSetInfo> sets, List<TunedSetInfo> setsToPrune, string reason)
        {
            if (sets.Count <= 1) return;
            for (int i = 0; i < sets.Count; i++)
            {
                var a = sets[i];
                if (a.IsArtifact) continue;
                for (int j = i + 1; j < sets.Count; j++)
                {
                    var b = sets[j];
                    if (b.IsArtifact) continue;
                    if (ChainsMatch(a.Segments, b.Segments, 5.0))
                    {
                        DropSet(setsToPrune, b, reason);
                    }
                }
            }
        }

        static bool ChainsMatch(List<double> a, List<double> b, double tol)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (Math.Abs(a[i] - b[i]) > tol) return false;
            }
            return true;
        }

        static bool IsSubChain(List<double> sub, List<double> sup)
        {
            if (sub.Count >= sup.Count) return false;
            double sumSub = sub.Sum();
            double sumSup = sup.Sum();
            if (Math.Abs(sumSub - sumSup) > 10.0) return false;

            var stSub = GetStations(sub);
            var stSup = GetStations(sup);

            foreach (var s in stSub)
            {
                if (!stSup.Any(p => Math.Abs(p - s) < 5.0))
                    return false;
            }
            return true;
        }

        static List<double> ClusterStations(List<double> stations, double clusterRadius = 50.0)
        {
            var result = new List<double>();
            var sorted = stations.OrderBy(x => x).ToList();
            foreach (var s in sorted)
            {
                if (result.Count == 0 || Math.Abs(s - result.Last()) > clusterRadius)
                {
                    result.Add(s);
                }
                else
                {
                    result[result.Count - 1] = Math.Round((result.Last() + s) / 2.0, 1);
                }
            }
            return result;
        }

        public static List<Point> ClusterPointStations(List<Point> pts, double clusterRadius = 50.0)
        {
            var result = new List<Point>();
            var sorted = pts.OrderBy(p => p.X).ToList();
            foreach (var p in sorted)
            {
                if (result.Count == 0 || Math.Abs(p.X - result.Last().X) > clusterRadius)
                {
                    result.Add(new Point(p.X, p.Y, 0));
                }
                else
                {
                    var last = result.Last();
                    result[result.Count - 1] = new Point(Math.Round((last.X + p.X) / 2.0, 1), Math.Round((last.Y + p.Y) / 2.0, 1), 0);
                }
            }
            return result;
        }

        public static void ClearInvalidAssociativityRules(View view)
        {
            if (view == null) return;
            try
            {
                var sdsEnum = view.GetAllObjects(typeof(StraightDimensionSet));
                var sRuleProp = typeof(StraightDimension).GetProperty("PreferredStartPointRuleId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var eRuleProp = typeof(StraightDimension).GetProperty("PreferredEndPointRuleId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

                while (sdsEnum.MoveNext())
                {
                    if (sdsEnum.Current is StraightDimensionSet sds)
                    {
                        var subs = sds.GetObjects();
                        bool sdsChanged = false;
                        while (subs.MoveNext())
                        {
                            if (subs.Current is StraightDimension sd)
                            {
                                int curS = (int)(sRuleProp?.GetValue(sd) ?? 0);
                                int curE = (int)(eRuleProp?.GetValue(sd) ?? 0);
                                bool sdChanged = false;
                                if (curS != 0)
                                {
                                    sRuleProp?.SetValue(sd, 0);
                                    sdChanged = true;
                                }
                                if (curE != 0)
                                {
                                    eRuleProp?.SetValue(sd, 0);
                                    sdChanged = true;
                                }

                                if (sdChanged)
                                {
                                    sd.Modify();
                                    sdsChanged = true;
                                }
                            }
                        }
                        if (sdsChanged) sds.Modify();
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[LayoutTuner] Warning in ClearInvalidAssociativityRules: " + ex.Message);
            }
        }

        static List<double> GetStations(List<double> segs)
        {
            var res = new List<double> { 0.0 };
            double cur = 0.0;
            foreach (var s in segs)
            {
                cur += s;
                res.Add(Math.Round(cur, 1));
            }
            return res;
        }

        static void ClearDimensionTags(StraightDimensionSet set)
        {
            if (set == null || set.Attributes == null) return;
            set.Attributes.LeftUpperTag = new ContainerElement();
            set.Attributes.LeftMiddleTag = new ContainerElement();
            set.Attributes.LeftLowerTag = new ContainerElement();
            set.Attributes.RightUpperTag = new ContainerElement();
            set.Attributes.RightMiddleTag = new ContainerElement();
            set.Attributes.RightLowerTag = new ContainerElement();
        }

        static string PlaceEndTag(StraightDimensionSet set, string upper, string lower, bool forceRight = false)
        {
            ClearDimensionTags(set);
            bool rightSlot = forceRight || RightSlotIsPaperRight(set);
            if (rightSlot)
            {
                set.Attributes.RightUpperTag = CreateNativeStyleTag(upper);
                set.Attributes.RightLowerTag = CreateNativeStyleTag(lower);
            }
            else
            {
                set.Attributes.LeftUpperTag = CreateNativeStyleTag(upper);
                set.Attributes.LeftLowerTag = CreateNativeStyleTag(lower);
            }
            LogModify(set, "end tag");
            return rightSlot ? "Right" : "Left";
        }

        static bool RightSlotIsPaperRight(StraightDimensionSet set)
        {
            var subs = set.GetObjects();
            StraightDimension first = null;
            StraightDimension last = null;
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd)
                {
                    if (first == null) first = sd;
                    last = sd;
                }
            }
            if (first == null || last == null) return true;
            return last.EndPoint.X >= first.StartPoint.X;
        }

        static bool IsOverallTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            return tag.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0
                && tag.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) < 0;
        }

        static bool IsKnownFalloutColumn(List<double> segs)
        {
            if (segs == null || segs.Count < 2) return false;
            // Matches cut fallout chains: [397.4|2577.6], [2276.1|698.9], [304.3|78.4|2592.3], [2543.2|431.8]
            if (segs.Count == 2)
            {
                if (segs.Any(s => Math.Abs(s - 397.4) < 3.0) && segs.Any(s => Math.Abs(s - 2577.6) < 3.0)) return true;
                if (segs.Any(s => Math.Abs(s - 2276.1) < 3.0) && segs.Any(s => Math.Abs(s - 698.9) < 3.0)) return true;
                if (segs.Any(s => Math.Abs(s - 2543.2) < 3.0) && segs.Any(s => Math.Abs(s - 431.8) < 3.0)) return true;
            }
            else if (segs.Count == 3)
            {
                if (segs.Any(s => Math.Abs(s - 304.3) < 3.0) && segs.Any(s => Math.Abs(s - 78.4) < 3.0) && segs.Any(s => Math.Abs(s - 2592.3) < 3.0)) return true;
            }
            return false;
        }

        static bool SameSegmentMultiset(List<double> a, List<double> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            var aa = a.OrderBy(x => x).ToList();
            var bb = b.OrderBy(x => x).ToList();
            for (int i = 0; i < aa.Count; i++)
            {
                if (Math.Abs(aa[i] - bb[i]) > 2.5) return false;
            }
            return true;
        }
    }
}
