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
    /// --probe-selected: read-only. Uses the drawing that is open in Tekla and the objects selected in it. Writes each
    /// object's type, view, position, content and linked model objects (with their centre in the view), plus every
    /// user property of the wall's main part and cast unit (to find the GENERAL NOTES values). Never inserts,
    /// modifies, deletes, commits or saves, and leaves the drawing open as it was.
    /// </summary>
    public static class SelectionProbe
    {
        public static int Run(TSModel.Model model, string outputDir, string tag = null)
        {
            var handler = new DrawingHandler();
            Drawing drawing = handler.GetActiveDrawing();
            if (drawing == null)
            {
                Console.WriteLine("[Probe] STOP: open the drawing in Tekla and select the objects first. Nothing was read.");
                return 1;
            }
            var log = new StringBuilder();
            void Log(string line)
            {
                Console.WriteLine("[Probe] " + line);
                log.AppendLine(line);
            }
            Log("probe on " + drawing.Mark + " '" + drawing.Name + "' at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ". Nothing is changed.");

            DrawingObjectEnumerator selected = handler.GetDrawingObjectSelector().GetSelected();
            int n = 0;
            while (selected != null && selected.MoveNext())
            {
                n++;
                try { Describe(model, selected.Current as DrawingObject, n, Log); }
                catch (Exception ex) { Log("#" + n + " could not be read: " + ex.Message); }
            }
            Log("selected objects: " + n + (n == 0 ? " (select the pink objects in the open drawing, then run again)" : ""));

            try { UserProperties(model, drawing, Log); }
            catch (Exception ex) { Log("user properties could not be read: " + ex.Message); }
            try
            {
                drawing.GetStringUserProperties(out Dictionary<string, string> texts);
                Log("drawing text user properties set: " + texts.Count);
                foreach (var kv in texts.OrderBy(k => k.Key, StringComparer.Ordinal)) Log("   uda " + kv.Key + " = '" + kv.Value + "'");
            }
            catch (Exception ex) { Log("drawing user properties could not be read: " + ex.Message); }

            // The sheet layout (BOM and notes tables are part of it, not selectable drawing objects).
            try
            {
                object layout = drawing.GetType().GetProperty("Layout")?.GetValue(drawing, null);
                if (layout != null) DumpProps("layout", layout, Log, 0, new HashSet<object>());
                else Log("layout: not exposed by this Tekla version");
            }
            catch (Exception ex) { Log("layout could not be read: " + ex.Message); }

            Directory.CreateDirectory(outputDir);
            string safeTag = string.IsNullOrWhiteSpace(tag) ? "selected" : tag.Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) safeTag = safeTag.Replace(c, '_');
            string path = Path.Combine(outputDir, "probe_" + safeTag + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine("[Probe] report " + path);
            Console.WriteLine("[Probe] RESULT PASS (read only, the drawing stays open)");
            return 0;
        }

        /// <summary>
        /// --probe-page --mark X: read-only, no selection needed. Opens the placing page, writes every property of the
        /// drawing (layout), the sheet, each view (caption settings), the section marks and the callouts on the
        /// elevation, every chain in the cut views (with what each point is tied to) and the texts on the sheet,
        /// then closes the page WITHOUT saving. Details go to the file only; the console gets a summary.
        /// </summary>
        public static int RunPage(TSModel.Model model, string mark, string outputDir)
        {
            const string tag = "[ProbePage]";
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line) => log.AppendLine(line);
            void Say(string line) { Console.WriteLine(tag + " " + line); log.AppendLine(line); }
            Say("page probe on " + drawing.Mark + " '" + drawing.Name + "' at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ". Nothing is changed or saved.");
            bool opened = false, ok = false;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                Drawing active = handler.GetActiveDrawing() ?? drawing;
                Log("===== DRAWING");
                DumpProps("drawing", active, Log, 0, new HashSet<object>());
                // Title block fields (DRAWN BY, ENGINEER, dates) come from drawing user properties: list every one set.
                try
                {
                    active.GetStringUserProperties(out Dictionary<string, string> texts);
                    active.GetIntegerUserProperties(out Dictionary<string, int> ints);
                    active.GetDoubleUserProperties(out Dictionary<string, double> doubles);
                    Say("drawing user properties set: " + (texts.Count + ints.Count + doubles.Count));
                    foreach (var kv in texts.OrderBy(k => k.Key, StringComparer.Ordinal)) Say("   uda " + kv.Key + " = '" + kv.Value + "'");
                    foreach (var kv in ints.OrderBy(k => k.Key, StringComparer.Ordinal)) Say("   uda " + kv.Key + " = " + kv.Value);
                    foreach (var kv in doubles.OrderBy(k => k.Key, StringComparer.Ordinal)) Say("   uda " + kv.Key + " = " + F(kv.Value));
                }
                catch (Exception ex) { Say("drawing user properties could not be read: " + ex.Message); }
                // GENERAL NOTES rows in the layout template read model UDAs: list the cast unit's and main part's.
                try { UserProperties(model, active, Say); }
                catch (Exception ex) { Say("model user properties could not be read: " + ex.Message); }
                ContainerView sheet = active.GetSheet();
                Log("===== SHEET");
                DumpProps("sheet", sheet, Log, 0, new HashSet<object>());
                int n = 0;
                DrawingObjectEnumerator sheetObjects = sheet.GetObjects();
                while (sheetObjects.MoveNext())
                {
                    if (sheetObjects.Current is View) continue;
                    Log("===== SHEET OBJECT");
                    try { Describe(model, sheetObjects.Current as DrawingObject, ++n, Log); }
                    catch (Exception ex) { Log("could not be read: " + ex.Message); }
                }
                Say("sheet objects (texts, notes, tables): " + n);

                DrawingObjectEnumerator views = sheet.GetAllViews();
                while (views.MoveNext())
                {
                    if (!(views.Current is View view)) continue;
                    string name = (view.Name ?? "") + " [" + view.ViewType + "]";
                    Log("===== VIEW " + name);
                    DumpProps("view", view, Log, 0, new HashSet<object>());
                    int sets = 0, sectionMarks = 0, callouts = 0;
                    DrawingObjectEnumerator objects = view.GetAllObjects();
                    while (objects.MoveNext())
                    {
                        DrawingObject o = objects.Current as DrawingObject;
                        bool want = false;
                        if (o is SectionMarkBase) { sectionMarks++; want = true; }
                        else if (o is Mark m && m.Placing is LeaderLinePlacing) { callouts++; want = callouts <= 2; }
                        else if (o is StraightDimensionSet) { sets++; want = view.ViewType != View.ViewTypes.FrontView || sets <= 2; }
                        if (!want) continue;
                        Log("===== " + name + " " + o.GetType().Name);
                        try { Describe(model, o, ++n, Log); }
                        catch (Exception ex) { Log("could not be read: " + ex.Message); }
                    }
                    Say("view " + name + ": chains " + sets + ", section marks " + sectionMarks + ", callouts " + callouts);
                }
                ok = true;
            }
            catch (Exception ex) { Say("FAIL " + ex.Message); }
            finally
            {
                if (opened) Say("closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }
            Directory.CreateDirectory(outputDir);
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            string path = Path.Combine(outputDir, "probe_page_" + safe + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine(tag + " report " + path);
            Console.WriteLine(tag + (ok ? " RESULT PASS (read only, nothing saved)" : " RESULT FAIL (nothing saved)"));
            return ok ? 0 : 2;
        }

        private static void Describe(TSModel.Model model, DrawingObject obj, int n, Action<string> log)
        {
            if (obj == null) { log("#" + n + " (not a drawing object)"); return; }
            ViewBase owner = null;
            try { owner = obj.GetView(); } catch { }
            View view = owner as View;
            log("#" + n + " " + obj.GetType().Name + " in " + (view != null ? "view '" + (view.Name ?? "") + "' [" + view.ViewType + "] scale 1:" + F(view.Attributes.Scale) : "sheet"));

            if (obj is IAxisAlignedBoundingBox has)
            {
                try
                {
                    RectangleBoundingBox b = has.GetAxisAlignedBoundingBox();
                    log("   box (view units) " + P(b.MinPoint) + " .. " + P(b.MaxPoint) + ", centre " + F((b.MinPoint.X + b.MaxPoint.X) / 2) + "," + F((b.MinPoint.Y + b.MaxPoint.Y) / 2));
                }
                catch (Exception ex) { log("   box: " + ex.Message); }
            }
            switch (obj)
            {
                case Symbol s:
                    log("   symbol file '" + s.SymbolInfo?.SymbolFile + "' index " + s.SymbolInfo?.SymbolIndex + " at " + P(s.InsertionPoint)
                        + " color " + s.Attributes.Color + " height " + F(s.Attributes.Height) + " angle " + F(s.Attributes.Angle));
                    break;
                case Mark m:
                    log("   mark at " + P(m.InsertionPoint) + " placing " + m.Placing?.GetType().Name + Leader(m.Placing)
                        + " content " + NativeMarkTest.Describe(m.Attributes.Content) + " frame " + m.Attributes.Frame?.Type + " color " + m.Attributes.Frame?.Color);
                    break;
                case Text t:
                    log("   text '" + (t.TextString ?? "").Replace("\n", " / ") + "' at " + P(t.InsertionPoint) + " placing " + t.Placing?.GetType().Name + Leader(t.Placing)
                        + " color " + t.Attributes.Font?.Color);
                    break;
                case StraightDimensionSet set:
                    var pts = new List<string>();
                    DrawingObjectEnumerator parts = set.GetObjects();
                    while (parts.MoveNext())
                        if (parts.Current is StraightDimension d) pts.Add(P(d.StartPoint) + "->" + P(d.EndPoint));
                    log("   chain " + string.Join(" ", pts) + " distance " + F(set.Distance));
                    log("   tags LU " + NativeMarkTest.Describe(set.Attributes.LeftUpperTag) + " | LL " + NativeMarkTest.Describe(set.Attributes.LeftLowerTag)
                        + " | RU " + NativeMarkTest.Describe(set.Attributes.RightUpperTag) + " | RL " + NativeMarkTest.Describe(set.Attributes.RightLowerTag));
                    // B2: each single dimension with what its points are tied to (corner of a part, a bar, or nothing).
                    DrawingObjectEnumerator singles = set.GetObjects();
                    int i = 0;
                    while (singles.MoveNext())
                    {
                        if (!(singles.Current is StraightDimension sd)) continue;
                        i++;
                        DumpProps("   dim" + i, sd, log, 2, new HashSet<object>());
                        var ties = new List<string>();
                        DrawingObjectEnumerator rel = null;
                        try { rel = sd.GetRelatedObjects(); } catch { }
                        while (rel != null && rel.MoveNext())
                            ties.Add(rel.Current is ModelObject tied ? rel.Current.GetType().Name + " " + tied.ModelIdentifier.ID : rel.Current?.GetType().Name);
                        log("   dim" + i + " related: " + (ties.Count == 0 ? "none" : string.Join(", ", ties)));
                    }
                    break;
                case ModelObject mo:
                    log("   drawn model object id " + mo.ModelIdentifier.ID);
                    Linked(model, view, mo, log);
                    break;
            }
            // Every public property (attributes included), so a before/after pair of probes shows exactly which
            // setting changed: view caption and scale (B6), per-line mark frames (B7), section symbol ends (B5),
            // tables (B3). Point and vector values print as numbers.
            DumpProps("   all", obj, log, 0, new HashSet<object>());
            if (obj is View ownView) log("   view origin " + P(ownView.Origin) + " size " + F(ownView.Width) + " x " + F(ownView.Height));
            DrawingObjectEnumerator related = null;
            try { related = obj.GetRelatedObjects(); } catch { }
            int k = 0;
            while (related != null && related.MoveNext())
            {
                k++;
                if (related.Current is ModelObject linked)
                {
                    log("   linked " + linked.GetType().Name + " id " + linked.ModelIdentifier.ID);
                    Linked(model, view, linked, log);
                }
                else log("   linked " + related.Current?.GetType().Name);
            }
            if (k == 0) log("   linked: none");
        }

        /// <summary>Name, profile and the centre of the linked model object in the view's coordinates.</summary>
        private static void Linked(TSModel.Model model, View view, ModelObject drawn, Action<string> log)
        {
            TSModel.ModelObject mo = model.SelectModelObject(drawn.ModelIdentifier);
            if (mo == null) { log("     not found in the model"); return; }
            string name = "", profile = "", pos = "";
            mo.GetReportProperty("NAME", ref name);
            mo.GetReportProperty("PROFILE", ref profile);
            mo.GetReportProperty("ASSEMBLY_POS", ref pos);
            var parts = new List<TSModel.Part>();
            if (mo is TSModel.Part p) parts.Add(p);
            else if (mo is TSModel.Assembly a)
            {
                if (a.GetMainPart() is TSModel.Part main) parts.Add(main);
                foreach (object o in a.GetSecondaries()) if (o is TSModel.Part sp) parts.Add(sp);
            }
            string centre = "";
            if (parts.Count > 0 && view != null)
            {
                TSModel.WorkPlaneHandler wph = model.GetWorkPlaneHandler();
                TSModel.TransformationPlane previous = wph.GetCurrentTransformationPlane();
                try
                {
                    wph.SetCurrentTransformationPlane(new TSModel.TransformationPlane(view.DisplayCoordinateSystem));
                    double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                    foreach (TSModel.Part part in parts)
                    {
                        TSModel.Solid solid = part.GetSolid();
                        x0 = Math.Min(x0, solid.MinimumPoint.X); y0 = Math.Min(y0, solid.MinimumPoint.Y);
                        x1 = Math.Max(x1, solid.MaximumPoint.X); y1 = Math.Max(y1, solid.MaximumPoint.Y);
                    }
                    centre = " box in view " + F(x0) + "," + F(y0) + " .. " + F(x1) + "," + F(y1) + ", centre " + F((x0 + x1) / 2) + "," + F((y0 + y1) / 2);
                }
                finally { wph.SetCurrentTransformationPlane(previous); }
            }
            log("     " + mo.GetType().Name + " name '" + name + "' profile '" + profile + "' pos '" + pos + "'" + centre);
        }

        private static void UserProperties(TSModel.Model model, Drawing drawing, Action<string> log)
        {
            TSModel.ModelObject owner = null;
            if (drawing is CastUnitDrawing cu) owner = model.SelectModelObject(cu.CastUnitIdentifier);
            else if (drawing is AssemblyDrawing ad) owner = model.SelectModelObject(ad.AssemblyIdentifier);
            if (!(owner is TSModel.Assembly asm)) { log("user properties: the drawing has no cast unit"); return; }
            Dump("cast unit", asm, log);
            if (asm.GetMainPart() is TSModel.Part main)
            {
                Dump("main part", main, log);
                string material = "";
                main.GetReportProperty("MATERIAL", ref material);
                double weight = 0, volume = 0;
                main.GetReportProperty("WEIGHT", ref weight);
                main.GetReportProperty("VOLUME", ref volume);
                double castWeight = 0, castVolume = 0;
                asm.GetReportProperty("WEIGHT", ref castWeight);
                asm.GetReportProperty("VOLUME", ref castVolume);
                log("report: material '" + material + "', part weight kg " + F(weight) + ", part volume mm3 " + F(volume)
                    + ", cast unit weight kg " + F(castWeight) + " (" + F(castWeight * 2.20462) + " lb), cast unit volume mm3 " + F(castVolume)
                    + " (" + F(castVolume / 1e9 * 1.30795) + " yd3)");
            }
        }

        private static void Dump(string what, TSModel.ModelObject mo, Action<string> log)
        {
            var values = new Hashtable();
            mo.GetAllUserProperties(ref values);
            log(what + " user properties: " + values.Count);
            foreach (string key in values.Keys.Cast<object>().Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal))
                log("   " + key + " = " + Convert.ToString(values[key], CultureInfo.InvariantCulture));
        }

        private const int MaxDepth = 6;
        private const int MaxItems = 30;

        /// <summary>
        /// Writes "prefix.Property = value" for every public readable property, down to <see cref="MaxDepth"/>.
        /// Lists print item by item (first <see cref="MaxItems"/>). Read only: only property getters run.
        /// </summary>
        private static void DumpProps(string prefix, object o, Action<string> log, int depth, HashSet<object> seen)
        {
            if (o == null) { log(prefix + " = null"); return; }
            Type t = o.GetType();
            if (t.IsPrimitive || t.IsEnum || o is string || o is decimal || o is DateTime)
            {
                log(prefix + " = " + (o is double d ? F(d) : Convert.ToString(o, CultureInfo.InvariantCulture)));
                return;
            }
            if (o is Vector v) { log(prefix + " = vector " + F(v.X) + "," + F(v.Y) + "," + F(v.Z)); return; }
            if (o is Point p) { log(prefix + " = " + F(p.X) + "," + F(p.Y) + "," + F(p.Z)); return; }
            if (depth >= MaxDepth || !seen.Add(o) || o is TSModel.Model || o is DrawingHandler) { log(prefix + " = (" + t.Name + ")"); return; }
            if (o is IEnumerable list && !(o is DrawingObject))
            {
                int i = 0;
                foreach (object item in list)
                {
                    if (i >= MaxItems) { log(prefix + " ... more"); break; }
                    DumpProps(prefix + "[" + i + "]", item, log, depth + 1, seen);
                    i++;
                }
                if (i == 0) log(prefix + " = (empty " + t.Name + ")");
                // Content containers also carry their own properties (frame etc.), so fall through.
                if (t.Namespace != null && !t.Namespace.StartsWith("Tekla", StringComparison.Ordinal)) return;
            }
            log(prefix + " : " + t.Name);
            foreach (var prop in t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                         .Where(q => q.CanRead && q.GetIndexParameters().Length == 0).OrderBy(q => q.Name, StringComparer.Ordinal))
            {
                object value;
                try { value = prop.GetValue(o, null); }
                catch (Exception ex) { log(prefix + "." + prop.Name + " = (error " + (ex.InnerException ?? ex).Message + ")"); continue; }
                // Do not walk back up into other drawing objects or the drawing itself.
                if (value is DrawingObject || value is Drawing || value is ViewBase && !ReferenceEquals(value, o))
                {
                    log(prefix + "." + prop.Name + " = (" + value.GetType().Name + ")");
                    continue;
                }
                DumpProps(prefix + "." + prop.Name, value, log, depth + 1, seen);
            }
        }

        private static string Leader(object placing) =>
            placing is LeaderLinePlacing l && l.StartPoint != null ? " leader from " + P(l.StartPoint) : "";

        private static string P(Point p) => p == null ? "?" : F(p.X) + "," + F(p.Y);

        private static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
