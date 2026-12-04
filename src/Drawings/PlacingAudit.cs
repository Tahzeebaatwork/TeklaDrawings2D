using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Tekla.Structures.Drawing;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// Reads what a placing page really holds. Never inserts, modifies, deletes, commits, updates or saves.
    /// Read errors are thrown, not swallowed: a half-read page must not look clean.
    /// </summary>
    public static class PlacingAudit
    {
        private const double SamePointMm = 1.0;

        public static List<PlacingViewInventory> Read(ContainerView sheet)
        {
            if (sheet == null) throw new InvalidOperationException("sheet could not be read");
            var result = new List<PlacingViewInventory>();
            DrawingObjectEnumerator views = sheet.GetAllViews();
            while (views.MoveNext())
            {
                if (views.Current is View view) result.Add(ReadView(view));
            }
            return result;
        }

        private static PlacingViewInventory ReadView(View view)
        {
            var inv = new PlacingViewInventory { Name = (view.Name ?? "").Trim() + " [" + view.ViewType + "]" };
            var seen = new List<Tuple<string, double, double>>();
            double tolerance = SamePointMm * Math.Max(1.0, view.Attributes.Scale);
            DrawingObjectEnumerator en = view.GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is StraightDimensionSet) inv.DimensionSets++;
                else if (en.Current is MarkBase) inv.Marks++;
                else if (en.Current is Text text)
                {
                    string value = PlacingCheck.Normalize(text.TextString);
                    if (value.IndexOf('?') >= 0) inv.QuestionMarks++;
                    inv.Texts.Add(value);
                    var p = text.InsertionPoint;
                    if (p == null) continue;
                    if (seen.Any(s => s.Item1 == value && Math.Abs(s.Item2 - p.X) < tolerance && Math.Abs(s.Item3 - p.Y) < tolerance))
                        inv.StackedTexts++;
                    seen.Add(Tuple.Create(value, p.X, p.Y));
                }
            }
            return inv;
        }

        /// <summary>Number of GENERAL NOTES texts on the sheet.</summary>
        public static int CountNotes(ContainerView sheet)
        {
            int n = 0;
            DrawingObjectEnumerator en = sheet.GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is Text text
                    && (text.TextString ?? "").TrimStart().StartsWith("GENERAL NOTES", StringComparison.OrdinalIgnoreCase))
                    n++;
            }
            return n;
        }

        /// <summary>True when a view label's first line holds exactly this text.</summary>
        public static bool HasViewLabel(ContainerView sheet, string wanted)
        {
            DrawingObjectEnumerator views = sheet.GetAllViews();
            while (views.MoveNext())
            {
                if (views.Current is View view && LabelText(view) == wanted) return true;
            }
            return false;
        }

        private static string LabelText(View view)
        {
            ContainerElement content = view.Attributes.TagsAttributes.TagA1.TagContent;
            if (content == null) return "";
            var sb = new StringBuilder();
            foreach (object part in content)
            {
                if (part is TextElement t) sb.Append(t.Value);
                else sb.Append('<').Append(part.GetType().Name).Append('>');
            }
            return sb.ToString().Trim();
        }

        /// <summary>
        /// The piece's only placing page, or null after printing why. Stops if any drawing is open, so a page
        /// someone is editing is never touched. Opens and changes nothing.
        /// </summary>
        public static Drawing FindPlacingPage(DrawingHandler handler, string mark, string tag)
        {
            if (string.IsNullOrWhiteSpace(mark))
            {
                Console.WriteLine(tag + " STOP: --mark is required, for example --mark W10-78");
                return null;
            }
            if (!handler.GetConnectionStatus())
            {
                Console.WriteLine(tag + " STOP: no connection to Tekla drawings");
                return null;
            }
            if (handler.IsAnyDrawingOpen())
            {
                string which = "";
                try { Drawing open = handler.GetActiveDrawing(); if (open != null) which = " (" + open.Mark + " '" + open.Name + "')"; } catch { }
                Console.WriteLine(tag + " STOP: a drawing is open in Tekla" + which + ". Close it first (check the drawing tabs at the top of the Tekla window). Nothing was read or changed.");
                return null;
            }
            string piece = SheetRoleMap.NormalizeMark(mark);
            var matches = new List<Drawing>();
            DrawingEnumerator all = handler.GetDrawings();
            while (all.MoveNext())
            {
                Drawing d = all.Current;
                if (d == null) continue;
                string full = SheetRoleMap.NormalizeMark(d.Mark);
                if (string.Equals(SheetRoleMap.PieceMark(full), piece, StringComparison.OrdinalIgnoreCase)
                    && SheetRoleMap.Resolve(full, d.Name ?? "") == SheetRole.Placing)
                    matches.Add(d);
            }
            if (matches.Count == 1) return matches[0];
            Console.WriteLine(tag + " STOP: found " + matches.Count.ToString(CultureInfo.InvariantCulture)
                + " placing pages for " + piece + ", expected 1");
            foreach (Drawing d in matches) Console.WriteLine(tag + "   " + d.Mark + " '" + d.Name + "'");
            return null;
        }

        /// <summary>--placing-audit --mark W10-78: list what is on the placing page. Stops if any drawing is open.</summary>
        public static int Run(string mark, string outputDir)
        {
            if (string.IsNullOrWhiteSpace(mark))
            {
                Console.WriteLine("[Audit] STOP: --mark is required, for example --mark W10-78");
                return 1;
            }
            var handler = new DrawingHandler();
            Drawing drawing = FindPlacingPage(handler, mark, "[Audit]");
            if (drawing == null) return 1;
            string piece = SheetRoleMap.NormalizeMark(mark);
            var sb = new StringBuilder();
            sb.AppendLine("READ-ONLY audit " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " " + drawing.Mark + " '" + drawing.Name + "'");
            bool opened = false;
            int code = 0;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                ContainerView sheet = drawing.GetSheet();
                foreach (PlacingViewInventory v in Read(sheet))
                {
                    sb.AppendLine("view " + v.Name + " dimensionSets=" + v.DimensionSets.ToString(CultureInfo.InvariantCulture)
                        + " marks=" + v.Marks.ToString(CultureInfo.InvariantCulture)
                        + " texts=" + v.Texts.Count.ToString(CultureInfo.InvariantCulture)
                        + " stackedTexts=" + v.StackedTexts.ToString(CultureInfo.InvariantCulture)
                        + " questionMarks=" + v.QuestionMarks.ToString(CultureInfo.InvariantCulture));
                    foreach (var g in v.Texts.GroupBy(t => t).OrderBy(g => g.Key, StringComparer.Ordinal))
                        sb.AppendLine("   x" + g.Count().ToString(CultureInfo.InvariantCulture) + " " + g.Key);
                }
                DrawingObjectEnumerator views = sheet.GetAllViews();
                while (views.MoveNext())
                {
                    if (views.Current is View view)
                        sb.AppendLine("label [" + view.ViewType + "] = " + LabelText(view));
                }
                sb.AppendLine("general notes texts=" + CountNotes(sheet).ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception ex)
            {
                sb.AppendLine("AUDIT FAILED: " + ex.Message);
                code = 2;
            }
            finally
            {
                if (opened)
                {
                    bool closed = false;
                    try { closed = handler.CloseActiveDrawing(false); } catch { }
                    sb.AppendLine("closed without saving=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
                    if (!closed) code = 2;
                }
            }
            Console.Write(sb.ToString());
            string safe = piece;
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "placing_audit_" + safe + ".txt");
            File.WriteAllText(path, sb.ToString());
            Console.WriteLine("[Audit] report " + path);
            return code;
        }
    }
}
