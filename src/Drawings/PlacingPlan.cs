using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// --placing-plan --mark W10-78: dry run. Reads the placing page and writes what would be kept, deleted,
    /// added or reviewed. Never inserts, modifies, deletes, commits, updates or saves.
    /// </summary>
    public static class PlacingPlan
    {
        public static int Run(TSModel.Model model, string mark, string outputDir)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, "[Plan]");
            if (drawing == null) return 1;

            var views = new List<PlanView>();
            bool opened = false;
            bool closed = true;
            string error = null;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                DrawingObjectEnumerator en = drawing.GetSheet().GetAllViews();
                while (en.MoveNext())
                {
                    if (en.Current is View view) views.Add(ReadView(model, view));
                }
                if (views.Count == 0) throw new InvalidOperationException("no views were found");
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                if (opened)
                {
                    closed = false;
                    try { closed = handler.CloseActiveDrawing(false); }
                    catch (Exception ex) { Console.WriteLine("[Plan] close: " + ex.Message); }
                }
            }
            Console.WriteLine("[Plan] closed without saving=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            if (error != null)
            {
                Console.WriteLine("[Plan] RESULT FAIL " + error + " (no plan written)");
                return 2;
            }

            List<PlanAction> plan = PlacingPlanRules.Build(views);
            var text = new StringBuilder();
            text.AppendLine("DRY RUN for " + drawing.Mark + " '" + drawing.Name + "' at "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ". Nothing was changed.");
            foreach (var g in plan.GroupBy(a => a.Action).OrderBy(g => g.Key, StringComparer.Ordinal))
                text.AppendLine(g.Key + ": " + g.Count().ToString(CultureInfo.InvariantCulture));
            foreach (var view in plan.GroupBy(a => a.View))
            {
                text.AppendLine();
                text.AppendLine("=== " + view.Key);
                foreach (PlanAction a in view.OrderBy(a => a.Action, StringComparer.Ordinal))
                    text.AppendLine(a.Action.PadRight(15) + a.What + " | " + a.Why + (a.Label.Length > 0 ? " | label " + a.Label : ""));
            }
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string txt = Path.Combine(outputDir, "placing_plan_" + safe + ".txt");
            File.WriteAllText(txt, text.ToString());
            File.WriteAllText(Path.Combine(outputDir, "placing_plan_" + safe + ".json"), JsonConvert.SerializeObject(new { drawing = drawing.Mark, plan, views }, Formatting.Indented));
            Console.Write(text.ToString());
            Console.WriteLine("[Plan] report " + txt);
            Console.WriteLine(closed ? "[Plan] RESULT PASS (dry run, nothing changed)" : "[Plan] RESULT FAIL page is still open");
            return closed ? 0 : 2;
        }

        internal static PlanView ReadView(TSModel.Model model, View view, List<StraightDimensionSet> setObjects = null, Dictionary<int, ReinforcementBase> barObjects = null)
        {
            var result = new PlanView { Name = (view.Name ?? "").Trim(), Type = view.ViewType.ToString(), Scale = view.Attributes.Scale };
            Matrix toView = MatrixFactory.ToCoordinateSystem(view.ViewCoordinateSystem);
            int index = 0;
            DrawingObjectEnumerator en = view.GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is StraightDimensionSet set)
                {
                    var s = new PlanSet { Index = index++ };
                    DrawingObjectEnumerator parts = set.GetObjects();
                    while (parts.MoveNext())
                    {
                        if (!(parts.Current is StraightDimension d)) continue;
                        if (s.Up == null && d.UpDirection != null)
                        {
                            s.Up = new[] { d.UpDirection.X, d.UpDirection.Y };
                            s.Distance = d.Distance;
                        }
                        if (d.StartPoint != null) s.Points.Add(new[] { d.StartPoint.X, d.StartPoint.Y });
                        if (d.EndPoint != null) s.Points.Add(new[] { d.EndPoint.X, d.EndPoint.Y });
                    }
                    DrawingObjectEnumerator related = set.GetRelatedObjects();
                    while (related != null && related.MoveNext())
                    {
                        if (related.Current is ReinforcementBase linked) s.BarIds.Add(linked.ModelIdentifier.ID);
                    }
                    s.BarIds = s.BarIds.Distinct().ToList();
                    result.Sets.Add(s);
                    setObjects?.Add(set);
                }
                else if (en.Current is Mark mark)
                {
                    var pm = new PlanMark();
                    DrawingObjectEnumerator related = mark.GetRelatedObjects();
                    while (related != null && related.MoveNext())
                    {
                        if (related.Current is ReinforcementBase linked) pm.BarIds.Add(linked.ModelIdentifier.ID);
                    }
                    pm.BarIds = pm.BarIds.Distinct().ToList();
                    if (pm.BarIds.Count > 0) result.Marks.Add(pm);
                }
                else if (en.Current is ReinforcementBase drawn)
                {
                    int id = drawn.ModelIdentifier.ID;
                    var rebar = model.SelectModelObject(drawn.ModelIdentifier) as TSModel.Reinforcement;
                    if (rebar == null) throw new InvalidOperationException("bar " + id.ToString(CultureInfo.InvariantCulture) + " was not found in the model");
                    ArrayList geometries = rebar.GetRebarGeometries(false);
                    if (geometries == null || geometries.Count == 0) throw new InvalidOperationException("bar " + id.ToString(CultureInfo.InvariantCulture) + " has no shape");
                    var bar = new PlanBar { Id = id };
                    if (barObjects != null) barObjects[id] = drawn;
                    rebar.GetReportProperty("REBAR_POS", ref bar.Position);
                    rebar.GetReportProperty("SIZE", ref bar.Size);
                    foreach (TSModel.RebarGeometry g in geometries)
                        bar.Shapes.Add(g.Shape.Points.Cast<Point>().Select(p => toView.Transform(p)).Select(p => new[] { p.X, p.Y, p.Z }).ToArray());
                    result.Bars.Add(bar);
                }
            }
            Console.WriteLine("[Plan] view '" + result.Name + "' [" + result.Type + "] scale=1:" + result.Scale.ToString("0.##", CultureInfo.InvariantCulture)
                + " sets=" + result.Sets.Count.ToString(CultureInfo.InvariantCulture) + " bars=" + result.Bars.Count.ToString(CultureInfo.InvariantCulture));
            return result;
        }
    }
}
