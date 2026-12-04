using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// --native-mark-test --mark W10-78 --backup-done
    /// Creates one native rebar mark and one dimension tied to a rebar, reads both back, deletes only those two
    /// and checks they are gone. Never calls save, and always closes without saving. It does commit changes to
    /// the open drawing, and Tekla writes files during a commit, so a model backup is required first.
    /// </summary>
    public static class NativeMarkTest
    {
        private const string MarkPreset = "SP_RebarMark_Straight";
        private const string DimensionPreset = "SP_REBAR_DIMProp_RT_Tag";
        private const double DimensionPaperMm = 12.0;

        /// <summary>One object the test made. Optional ones are alternatives: one working is enough.</summary>
        private sealed class Made
        {
            public DrawingObject Object;
            public int BarId;
            public string Label = "";
            public bool Optional;
            public bool Ok;
            public bool EdgeTag;
        }

        private sealed class Bar
        {
            public View View;
            public ReinforcementBase Drawn;
            public int Id;
            public string Position = "";
            public Point Middle;
            public List<Point> Centers = new List<Point>();
        }

        public static int Run(TSModel.Model model, string mark, bool backupDone, string outputDir)
        {
            if (!backupDone)
            {
                Console.WriteLine("[MarkTest] STOP: close Tekla, back up the whole model folder, then add --backup-done. Nothing was changed.");
                return 1;
            }
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, "[MarkTest]");
            if (drawing == null) return 1;

            var log = new StringBuilder();
            var problems = new List<string>();
            void Log(string line)
            {
                Console.WriteLine("[MarkTest] " + line);
                log.AppendLine(line);
            }
            void Problem(string line)
            {
                problems.Add(line);
                Log("PROBLEM " + line);
            }

            Log("test on " + drawing.Mark + " '" + drawing.Name + "' at "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "; this test never saves");
            List<PlacingViewInventory> before = null;
            bool opened = false;
            bool closed = true;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                before = PlacingAudit.Read(drawing.GetSheet());
                List<Bar> bars = ReadStraightBars(model, drawing.GetSheet());
                Log("straight bars found=" + bars.Count.ToString(CultureInfo.InvariantCulture));

                var made = new List<Made>();
                try
                {
                    TestMarks(bars, made, Log, Problem);
                    TestDimension(bars, made, Log, Problem);
                    TestEdgeTag(model, drawing.GetSheet(), made, Log, Problem);
                    if (!drawing.CommitChanges()) Problem("Tekla did not accept the new objects");
                    ReadBack(drawing, made, Log, Problem);
                    foreach (Made m in made.Where(m => m.EdgeTag)) Log("edge tag option: " + (m.Ok ? "WORKS" : "does not work"));
                    List<Made> marks = made.Where(m => m.Optional && !m.EdgeTag).ToList();
                    foreach (Made m in marks) Log("mark option '" + m.Label + "': " + (m.Ok ? "WORKS" : "does not work"));
                    if (!marks.Any(m => m.Ok)) Problem("mark: none of the options worked");
                }
                catch (Exception ex)
                {
                    Problem("create or read: " + ex.Message);
                }
                DeleteOwn(drawing, made, Log, Problem);
                foreach (string diff in PlacingCheck.StateDiff(before, PlacingAudit.Read(drawing.GetSheet())))
                    Problem("after delete: " + diff);
            }
            catch (Exception ex)
            {
                Problem(ex.Message);
            }
            finally
            {
                if (opened) closed = Close(handler, Log, Problem);
            }

            // Reopen and read: shows whether anything from the test was kept.
            if (opened && closed && before != null)
            {
                bool reopened = false;
                try
                {
                    reopened = handler.SetActiveDrawing(drawing, false);
                    if (!reopened) throw new InvalidOperationException("the page could not be reopened for the final check");
                    List<string> diffs = PlacingCheck.StateDiff(before, PlacingAudit.Read(drawing.GetSheet()));
                    foreach (string diff in diffs) Problem("after reopen: " + diff);
                    if (diffs.Count == 0) Log("after reopen: counts and texts are the same as before the test");
                }
                catch (Exception ex)
                {
                    Problem("after reopen: " + ex.Message);
                }
                finally
                {
                    if (reopened) Close(handler, Log, Problem);
                }
            }

            Log(problems.Count == 0 ? "RESULT PASS" : "RESULT FAIL problems=" + problems.Count.ToString(CultureInfo.InvariantCulture));
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "native_mark_test_" + safe + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine("[MarkTest] report " + path);
            return problems.Count == 0 ? 0 : 2;
        }

        private static bool Close(DrawingHandler handler, Action<string> log, Action<string> problem)
        {
            bool closed = false;
            try { closed = handler.CloseActiveDrawing(false); }
            catch (Exception ex) { log("close: " + ex.Message); }
            log("closed without saving=" + (closed ? "yes" : "NO"));
            if (!closed) problem("page is still open: close it in Tekla and choose Don't Save");
            return closed;
        }

        /// <summary>
        /// Three ways to make a bar mark on one straight bar, each at its own spot:
        /// a mark setting from the model folder, the firm setting through the constructor, and content built in code.
        /// </summary>
        private static void TestMarks(List<Bar> bars, List<Made> made, Action<string> log, Action<string> problem)
        {
            Bar bar = bars.Where(b => b.View.ViewType == View.ViewTypes.FrontView).OrderBy(b => b.Id).FirstOrDefault();
            if (bar == null)
            {
                problem("mark: no straight bar on the front view");
                return;
            }
            log("mark: bar=" + bar.Position);
            string standard = Describe(new Mark.MarkAttributes(bar.Drawn).Content);
            log("mark: content of 'standard' = " + standard);

            var model = new Mark.MarkAttributes(bar.Drawn);
            bool modelLoaded = model.LoadAttributes(ModelMarkSetting);
            log("mark option 1: model setting " + ModelMarkSetting + " loaded=" + (modelLoaded ? "yes" : "NO") + " content=" + Describe(model.Content));
            if (modelLoaded) InsertMark(bar, model, "model setting " + ModelMarkSetting, 1, made, log);

            var firm = new Mark.MarkAttributes(bar.Drawn, MarkPreset);
            string firmContent = Describe(firm.Content);
            log("mark option 2: " + MarkPreset + " through the constructor, content=" + firmContent);
            if (firmContent == standard) log("mark option 2: content is the same as 'standard', so the setting was not loaded");
            else InsertMark(bar, firm, MarkPreset + " through the constructor", 2, made, log);

            var built = new Mark.MarkAttributes(bar.Drawn);
            FontAttributes font = MarkFont();
            built.Content.Clear();
            built.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Diameter()) { Font = font });
            built.Content.Add(new TextElement(" - ", font));
            built.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Length()) { Font = font });
            built.Content.Add(new NewLineElement());
            built.Content.Add(new TextElement("x ", font));
            built.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Number()) { Font = font });
            built.Frame = new Frame(FrameTypes.Rectangular, DrawingColors.Green);
            log("mark option 3: built in code, content=" + Describe(built.Content));
            InsertMark(bar, built, "built in code", 3, made, log);
        }

        private const string ModelMarkSetting = "EXP_RB";

        /// <summary>Arial 1.8 mm red, as in the firm's SP_RebarMark_Straight.</summary>
        private static FontAttributes MarkFont()
        {
            var font = new FontAttributes();
            font.Name = "Arial";
            font.Height = 1.8;
            font.Color = DrawingColors.Red;
            return font;
        }

        private static void InsertMark(Bar bar, Mark.MarkAttributes attributes, string label, int slot, List<Made> made, Action<string> log)
        {
            Point tip = ToView(bar.Middle, bar.View);
            double step = 12.0 * Scale(bar.View);
            var mark = new Mark(bar.Drawn)
            {
                Attributes = attributes,
                InsertionPoint = new Point(tip.X + step, tip.Y + step * slot, 0.0),
                Placing = new LeaderLinePlacing(tip)
            };
            bool ok = mark.Insert();
            log("mark '" + label + "' created=" + (ok ? "yes" : "NO"));
            if (ok) made.Add(new Made { Object = mark, BarId = bar.Id, Label = label, Optional = true });
        }

        private static void TestDimension(List<Bar> bars, List<Made> made, Action<string> log, Action<string> problem)
        {
            foreach (Bar bar in bars.Where(b => b.View.ViewType == View.ViewTypes.SectionView && b.Centers.Count >= 2).OrderBy(b => b.Id))
            {
                List<Point> points = bar.Centers.Select(c => ToView(c, bar.View)).OrderBy(p => p.Y).ToList();
                double spanY = points[points.Count - 1].Y - points[0].Y;
                double spanX = points.Max(p => p.X) - points.Min(p => p.X);
                if (spanY < 100.0 || spanY <= spanX) continue;

                var attributes = new StraightDimensionSet.StraightDimensionSetAttributes(bar.Drawn, DimensionPreset);
                bool loaded = attributes.LoadAttributes(DimensionPreset);
                log("dimension: bar=" + bar.Position + " bars in set=" + bar.Centers.Count.ToString(CultureInfo.InvariantCulture)
                    + " preset " + DimensionPreset + " loaded=" + (loaded ? "yes" : "NO"));
                if (!loaded)
                {
                    problem("dimension: preset was not loaded");
                    return;
                }
                var list = new PointList();
                foreach (Point p in points) list.Add(new Point(p.X, p.Y, 0.0));
                StraightDimensionSet set = new StraightDimensionSetHandler().CreateDimensionSet(
                    bar.View, list, new Vector(1.0, 0.0, 0.0), DimensionPaperMm * Scale(bar.View), attributes);
                if (set != null) made.Add(new Made { Object = set, BarId = bar.Id, Label = "dimension " + DimensionPreset });
                else problem("dimension: Tekla did not create it");
                return;
            }
            problem("dimension: no suitable straight bar set on the section view");
        }

        /// <summary>
        /// Edge-chain label test: a dimension along a bent bar set that wraps through the wall (elevation), with
        /// RT_Tag loaded and its right tags rebuilt as Position / "x , " Number " x". Optional: run 2 falls back to
        /// RT_Tag when this does not work.
        /// </summary>
        private static void TestEdgeTag(TSModel.Model model, ContainerView sheet, List<Made> made, Action<string> log, Action<string> problem)
        {
            DrawingObjectEnumerator views = sheet.GetAllViews();
            while (views.MoveNext())
            {
                if (!(views.Current is View view) || view.ViewType != View.ViewTypes.FrontView) continue;
                Matrix toView = MatrixFactory.ToCoordinateSystem(view.ViewCoordinateSystem);
                DrawingObjectEnumerator en = view.GetAllObjects();
                while (en.MoveNext())
                {
                    if (!(en.Current is ReinforcementBase drawn)) continue;
                    var rebar = model.SelectModelObject(drawn.ModelIdentifier) as TSModel.Reinforcement;
                    ArrayList geoms = rebar?.GetRebarGeometries(false);
                    if (geoms == null || geoms.Count < 2) continue;
                    var shapes = geoms.Cast<TSModel.RebarGeometry>().Select(g => g.Shape.Points.Cast<Point>().Select(p => toView.Transform(p)).ToList()).ToList();
                    if (shapes[0].Count <= 2 || shapes[0].Max(p => p.Z) - shapes[0].Min(p => p.Z) < 50.0) continue;
                    var centres = shapes.Select(s => new Point(s.Average(p => p.X), s.Average(p => p.Y), 0.0)).ToList();
                    bool alongX = centres.Max(c => c.X) - centres.Min(c => c.X) >= centres.Max(c => c.Y) - centres.Min(c => c.Y);
                    var list = new PointList();
                    foreach (Point c in centres.OrderBy(c => alongX ? c.X : c.Y)) list.Add(c);
                    var attributes = new StraightDimensionSet.StraightDimensionSetAttributes(drawn, DimensionPreset);
                    FontAttributes font = MarkFont();
                    var upper = new ContainerElement();
                    upper.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Position()) { Font = font });
                    upper.Frame = new Frame(FrameTypes.Rectangular, DrawingColors.Green);
                    var lower = new ContainerElement();
                    lower.Add(new TextElement("x , ", font));
                    lower.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Number()) { Font = font });
                    lower.Add(new TextElement(" x", font));
                    attributes.RightUpperTag = upper;
                    attributes.RightLowerTag = lower;
                    string position = "";
                    rebar.GetReportProperty("REBAR_POS", ref position);
                    log("edge tag: bar=" + position + " bars=" + shapes.Count.ToString(CultureInfo.InvariantCulture) + " tags=" + Describe(upper) + " / " + Describe(lower));
                    StraightDimensionSet set = new StraightDimensionSetHandler().CreateDimensionSet(
                        view, list, alongX ? new Vector(0.0, 1.0, 0.0) : new Vector(-1.0, 0.0, 0.0), DimensionPaperMm * Scale(view), attributes);
                    if (set == null)
                    {
                        log("edge tag: Tekla did not create the dimension");
                        return;
                    }
                    made.Add(new Made { Object = set, BarId = rebar.Identifier.ID, Label = "edge tag built in code", Optional = true, EdgeTag = true });
                    return;
                }
            }
            log("edge tag: no bent bar set that wraps through the wall on the elevation");
        }

        /// <summary>
        /// Reads our objects from a fresh enumeration, not from the objects kept in memory. A failed optional mark
        /// is reported but is not a problem by itself; a failed dimension is.
        /// </summary>
        private static void ReadBack(Drawing drawing, List<Made> made, Action<string> log, Action<string> problem)
        {
            foreach (Made m in made)
            {
                var issues = new List<string>();
                DrawingObject found = Find(drawing, m.Object);
                if (found == null) issues.Add("not found after creating it");
                else
                {
                    log("'" + m.Label + "' related objects: " + Related(found));
                    List<int> linked = RelatedBars(found);
                    if (linked.Count != 1 || linked[0] != m.BarId)
                        issues.Add("not linked to bar " + m.BarId.ToString(CultureInfo.InvariantCulture) + " only");
                    if (found is Mark mark)
                    {
                        log("'" + m.Label + "' content after saving to the page: " + Describe(mark.Attributes.Content));
                        if (!HasField(mark.Attributes.Content)) issues.Add("no field that Tekla fills from the bar");
                    }
                    else if (found is StraightDimensionSet set)
                    {
                        var a = (StraightDimensionSet.StraightDimensionSetAttributes)set.Attributes;
                        log("'" + m.Label + "' right upper tag: " + Describe(a.RightUpperTag));
                        log("'" + m.Label + "' right lower tag: " + Describe(a.RightLowerTag));
                        if (!HasField(a.RightUpperTag)) issues.Add("the upper tag has no field that Tekla fills");
                        if (!HasField(a.RightLowerTag)) issues.Add("the lower tag has no field that Tekla fills");
                        // A tag built in code only counts when Tekla filled the mark from the bar.
                        if (m.EdgeTag && !HasValue(a.RightUpperTag, "RB")) issues.Add("the upper tag has no bar mark value");
                    }
                }
                m.Ok = issues.Count == 0;
                foreach (string issue in issues)
                {
                    if (m.Optional) log("'" + m.Label + "': " + issue);
                    else problem("'" + m.Label + "': " + issue);
                }
            }
        }

        private static void DeleteOwn(Drawing drawing, List<Made> made, Action<string> log, Action<string> problem)
        {
            foreach (Made m in made)
            {
                bool deleted = m.Object.Delete();
                log("'" + m.Label + "' delete returned " + (deleted ? "true" : "FALSE"));
                if (!deleted) problem("'" + m.Label + "': Tekla refused to delete it");
            }
            if (made.Count > 0 && !drawing.CommitChanges()) problem("Tekla did not accept the delete step");
            foreach (Made m in made)
            {
                bool gone = Find(drawing, m.Object) == null;
                log("'" + m.Label + "' gone after delete=" + (gone ? "yes" : "NO"));
                if (!gone) problem("'" + m.Label + "': still on the page although delete was accepted");
            }
        }

        private static DrawingObject Find(Drawing drawing, DrawingObject wanted)
        {
            DrawingObjectEnumerator views = drawing.GetSheet().GetAllViews();
            while (views.MoveNext())
            {
                if (!(views.Current is View view)) continue;
                DrawingObjectEnumerator en = view.GetAllObjects();
                while (en.MoveNext())
                {
                    if (en.Current is DrawingObject o && o.GetType() == wanted.GetType() && o.IsSameDatabaseObject(wanted))
                        return o;
                }
            }
            return null;
        }

        internal static string Related(DrawingObject o)
        {
            var names = new List<string>();
            DrawingObjectEnumerator en = o.GetRelatedObjects();
            while (en != null && en.MoveNext())
            {
                string name = en.Current.GetType().Name;
                if (en.Current is ReinforcementBase bar)
                    name += "(" + bar.ModelIdentifier.ID.ToString(CultureInfo.InvariantCulture) + ")";
                names.Add(name);
            }
            return names.Count == 0 ? "none" : string.Join(", ", names);
        }

        private static bool HasValue(ContainerElement content, string startsWith)
        {
            if (content == null) return false;
            foreach (object part in content)
            {
                if (part is ContainerElement inner && HasValue(inner, startsWith)) return true;
                if (part is PropertyElement p && (p.Value ?? "").Trim().StartsWith(startsWith, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static List<int> RelatedBars(DrawingObject o)
        {
            var ids = new List<int>();
            DrawingObjectEnumerator en = o.GetRelatedObjects();
            while (en != null && en.MoveNext())
            {
                if (en.Current is ReinforcementBase bar) ids.Add(bar.ModelIdentifier.ID);
            }
            return ids.Distinct().ToList();
        }

        /// <summary>
        /// True when the content has a field that Tekla fills from the model. Typed text does not count. The value
        /// is not checked: the W10-78 macro tags print "5x" but read back as empty (2026-12-01), so the printed
        /// text still has to be checked by eye.
        /// </summary>
        private static bool HasField(ContainerElement content)
        {
            if (content == null) return false;
            foreach (object part in content)
            {
                if (part is ContainerElement inner && HasField(inner)) return true;
                if (part is PropertyElement || part is UserDefinedElement || part is ReportTemplateElement) return true;
            }
            return false;
        }

        internal static string Describe(ContainerElement content)
        {
            if (content == null) return "(empty)";
            var parts = new List<string>();
            foreach (object part in content)
            {
                if (part is ContainerElement inner) parts.Add("[" + Describe(inner) + "]");
                else if (part is PropertyElement p) parts.Add(p.Name + "='" + p.Value + "'");
                else if (part is UserDefinedElement u) parts.Add(u.Name + "='" + u.Value + "'");
                else if (part is TextElement t) parts.Add("text '" + t.Value + "'");
                else parts.Add(part.GetType().Name);
            }
            return parts.Count == 0 ? "(empty)" : string.Join(" ", parts);
        }

        private static List<Bar> ReadStraightBars(TSModel.Model model, ContainerView sheet)
        {
            var bars = new List<Bar>();
            DrawingObjectEnumerator views = sheet.GetAllViews();
            while (views.MoveNext())
            {
                if (!(views.Current is View view)) continue;
                DrawingObjectEnumerator en = view.GetAllObjects();
                while (en.MoveNext())
                {
                    if (!(en.Current is ReinforcementBase drawn)) continue;
                    if (!(model.SelectModelObject(drawn.ModelIdentifier) is TSModel.Reinforcement rebar)) continue;
                    ArrayList shapes = rebar.GetRebarGeometries(false);
                    if (shapes == null || shapes.Count == 0) continue;
                    var bar = new Bar { View = view, Drawn = drawn, Id = drawn.ModelIdentifier.ID };
                    bool straight = true;
                    foreach (object item in shapes)
                    {
                        ArrayList pts = (item as TSModel.RebarGeometry)?.Shape?.Points;
                        if (pts == null || pts.Count != 2)
                        {
                            straight = false;
                            break;
                        }
                        var a = (Point)pts[0];
                        var b = (Point)pts[1];
                        bar.Centers.Add(new Point((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0, (a.Z + b.Z) / 2.0));
                    }
                    if (!straight) continue;
                    bar.Middle = bar.Centers[0];
                    rebar.GetReportProperty("REBAR_POS", ref bar.Position);
                    bars.Add(bar);
                }
            }
            return bars;
        }

        private static Point ToView(Point global, View view)
        {
            return MatrixFactory.ToCoordinateSystem(view.ViewCoordinateSystem).Transform(global);
        }

        private static double Scale(View view)
        {
            return Math.Max(1.0, view.Attributes.Scale);
        }
    }
}
