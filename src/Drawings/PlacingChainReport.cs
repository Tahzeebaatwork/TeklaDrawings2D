using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// --placing-chains --mark W10-78: lists every dimension set, mark and bar on the placing page, with points in
    /// view coordinates, tag contents and related objects. Never inserts, modifies, deletes, commits, updates or
    /// saves. A read error fails the whole report, so a half-read page never looks complete.
    /// </summary>
    public static class PlacingChainReport
    {
        public static int Run(TSModel.Model model, string mark, string outputDir)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, "[Chains]");
            if (drawing == null) return 1;

            var views = new List<object>();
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
                    catch (Exception ex) { Console.WriteLine("[Chains] close: " + ex.Message); }
                }
            }
            Console.WriteLine("[Chains] closed without saving=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            if (error != null)
            {
                Console.WriteLine("[Chains] RESULT FAIL " + error + " (no report written)");
                return 2;
            }

            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "placing_chains_" + safe + ".json");
            File.WriteAllText(path, JsonConvert.SerializeObject(new
            {
                drawing = drawing.Mark,
                name = drawing.Name,
                read = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                views
            }, Formatting.Indented));
            Console.WriteLine("[Chains] report " + path);
            Console.WriteLine(closed ? "[Chains] RESULT PASS" : "[Chains] RESULT FAIL page is still open");
            return closed ? 0 : 2;
        }

        private static object ReadView(TSModel.Model model, View view)
        {
            var sets = new List<object>();
            var marks = new List<object>();
            var bars = new List<object>();
            DrawingObjectEnumerator en = view.GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is StraightDimensionSet set) sets.Add(ReadSet(set));
                else if (en.Current is Mark m)
                    marks.Add(new { content = NativeMarkTest.Describe(m.Attributes.Content), related = NativeMarkTest.Related(m) });
                else if (en.Current is ReinforcementBase bar) bars.Add(ReadBar(model, view, bar));
            }
            string name = (view.Name ?? "").Trim();
            string type = view.ViewType.ToString();
            Console.WriteLine("[Chains] view '" + name + "' [" + type + "] scale=1:"
                + view.Attributes.Scale.ToString("0.##", CultureInfo.InvariantCulture)
                + " dimensionSets=" + sets.Count.ToString(CultureInfo.InvariantCulture)
                + " marks=" + marks.Count.ToString(CultureInfo.InvariantCulture)
                + " bars=" + bars.Count.ToString(CultureInfo.InvariantCulture));
            return new { name, type, scale = view.Attributes.Scale, origin = Xy(view.Origin), sets, marks, bars };
        }

        private static object ReadSet(StraightDimensionSet set)
        {
            var parts = new List<double[][]>();
            DrawingObjectEnumerator en = set.GetObjects();
            while (en.MoveNext())
            {
                if (en.Current is StraightDimension d) parts.Add(new[] { Xy(d.StartPoint), Xy(d.EndPoint) });
            }
            var a = (StraightDimensionSet.StraightDimensionSetAttributes)set.Attributes;
            return new
            {
                parts,
                distance = Math.Round(set.Distance, 1),
                combineFrom = a.CombinedDimension.MinimumNumberToCombine,
                tags = new
                {
                    leftUpper = NativeMarkTest.Describe(a.LeftUpperTag),
                    leftMiddle = NativeMarkTest.Describe(a.LeftMiddleTag),
                    leftLower = NativeMarkTest.Describe(a.LeftLowerTag),
                    rightUpper = NativeMarkTest.Describe(a.RightUpperTag),
                    rightMiddle = NativeMarkTest.Describe(a.RightMiddleTag),
                    rightLower = NativeMarkTest.Describe(a.RightLowerTag)
                },
                related = NativeMarkTest.Related(set)
            };
        }

        private static object ReadBar(TSModel.Model model, View view, ReinforcementBase drawn)
        {
            int id = drawn.ModelIdentifier.ID;
            var rebar = model.SelectModelObject(drawn.ModelIdentifier) as TSModel.Reinforcement;
            if (rebar == null)
                throw new InvalidOperationException("bar " + id.ToString(CultureInfo.InvariantCulture) + " was not found in the model");
            ArrayList geometries = rebar.GetRebarGeometries(false);
            if (geometries == null || geometries.Count == 0)
                throw new InvalidOperationException("bar " + id.ToString(CultureInfo.InvariantCulture) + " has no shape");
            string position = "";
            string size = "";
            rebar.GetReportProperty("REBAR_POS", ref position);
            rebar.GetReportProperty("SIZE", ref size);
            Matrix toView = MatrixFactory.ToCoordinateSystem(view.ViewCoordinateSystem);
            var shapes = geometries.Cast<TSModel.RebarGeometry>()
                .Select(g => g.Shape.Points.Cast<Point>().Select(p => Xyz(toView.Transform(p))).ToArray()).ToList();
            return new { id, position, size, count = shapes.Count, shapes };
        }

        private static double[] Xy(Point p)
        {
            return p == null ? null : new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1) };
        }

        private static double[] Xyz(Point p)
        {
            return new[] { Math.Round(p.X, 1), Math.Round(p.Y, 1), Math.Round(p.Z, 1) };
        }
    }
}
