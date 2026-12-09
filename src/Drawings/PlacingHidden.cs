using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Tekla.Structures.Drawing;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// --placing-hidden-report --mark X: read-only. Lists, per view on the placing page, how parts and bars draw their
    /// hidden lines (part DrawHiddenLines / DrawOwnHiddenLines and line types; rebar HideLinesHiddenByPart,
    /// HideLinesHiddenByReinforcement, hidden line type, visibility, representation), grouped by setting.
    /// Rev 2 W10-78 page 2 prints about 9.1k dashed segments, ours 5.2k (2026-12-07). Never modifies or saves.
    /// </summary>
    public static class PlacingHidden
    {
        private const string Tag = "[Hidden]";

        public static int Report(string mark, string outputDir)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line) { Console.WriteLine(Tag + " " + line); log.AppendLine(line); }
            Log("HIDDEN LINES REPORT on " + drawing.Mark + " (read only, never saves) at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            bool opened = false, pass = false;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                DrawingObjectEnumerator views = drawing.GetSheet().GetAllViews();
                while (views.MoveNext())
                {
                    if (!(views.Current is View view)) continue;
                    string name = "'" + (view.Name ?? "") + "' [" + view.ViewType + "]";
                    var parts = new Dictionary<string, int>(StringComparer.Ordinal);
                    var bars = new Dictionary<string, int>(StringComparer.Ordinal);
                    var other = new Dictionary<string, int>(StringComparer.Ordinal);
                    DrawingObjectEnumerator en = view.GetAllObjects();
                    while (en.MoveNext())
                    {
                        DrawingObject o = en.Current;
                        if (o is Part part)
                        {
                            Part.PartAttributes a = part.Attributes;
                            Count(parts, "DrawHiddenLines=" + a.DrawHiddenLines + " DrawOwnHiddenLines=" + a.DrawOwnHiddenLines
                                + " visible " + Line(a.VisibleLines) + " hidden " + Line(a.HiddenLines) + " own hidden " + Line(a.OwnHiddenLines));
                        }
                        else if (o is ReinforcementBase bar)
                        {
                            object a = Prop(bar, "Attributes");
                            Count(bars, bar.GetType().Name + " " + (a == null ? "no attributes" :
                                "HideLinesHiddenByPart=" + Prop(a, "HideLinesHiddenByPart") + " HideLinesHiddenByReinforcement=" + Prop(a, "HideLinesHiddenByReinforcement")
                                + " visibility=" + Prop(a, "ReinforcementVisibility") + " representation=" + Prop(a, "ReinforcementRepresentation")
                                + " visible " + Line(Prop(a, "VisibleLines") as LineTypeAttributes) + " hidden " + Line(Prop(a, "HiddenLines") as LineTypeAttributes)));
                        }
                        else Count(other, o.GetType().Name);
                    }
                    Log("view " + name + " scale 1:" + view.Attributes.Scale.ToString(CultureInfo.InvariantCulture));
                    foreach (KeyValuePair<string, int> p in parts.OrderByDescending(x => x.Value)) Log("  parts " + p.Value + ": " + p.Key);
                    foreach (KeyValuePair<string, int> b in bars.OrderByDescending(x => x.Value)) Log("  bars " + b.Value + ": " + b.Key);
                    Log("  other objects: " + string.Join(", ", other.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + " " + x.Value)));
                }
                pass = true;
            }
            catch (Exception ex) { Log("FAIL " + ex.Message); }
            finally
            {
                if (opened) Log("closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }
            Log(pass ? "RESULT PASS (read only, nothing saved)" : "RESULT FAIL (nothing saved)");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "placing_hidden_" + safe + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine(Tag + " report " + path);
            return pass ? 0 : 2;
        }

        private static void Count(Dictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;

        private static object Prop(object o, string name)
        {
            // A derived class can hide a property with "new" (ReinforcementSingle.Attributes): GetProperty(name) then
            // throws "Ambiguous match found" (run 17:49), so take the one declared nearest the object's own type.
            try
            {
                for (Type t = o.GetType(); t != null; t = t.BaseType)
                {
                    PropertyInfo p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                    if (p != null) return p.GetValue(o, null);
                }
                return null;
            }
            catch (Exception ex) { return "error " + ex.GetType().Name; }
        }

        private static string Line(LineTypeAttributes l) => l == null ? "-" : l.Type + "/" + l.Color;
    }
}
