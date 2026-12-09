using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// --placing-run2 --mark W10-78 --backup-done: adds what the dry run lists as missing. Cut-view chains and
    /// elevation edge chains are dimension sets linked to their bars; callouts are bar marks built in code. Sets the
    /// section label. Saves only when a fresh plan shows nothing left to add and nothing kept was lost, then reopens
    /// and checks again. Any failure before saving closes the page without saving.
    /// </summary>
    public static class PlacingRun2
    {
        private const string ChainPreset = "SP_REBAR_DIMProp_RT_Tag";
        private const double FirstTopPaper = 40.0;
        private const double FirstOtherPaper = 12.0;
        private const double EdgePitchPaper = 10.0;
        private const double CutPitchPaper = 8.5;

        public static int Run(TSModel.Model model, string mark, bool backupDone, string outputDir)
        {
            if (!backupDone)
            {
                Console.WriteLine("[Run2] STOP: take a model backup first, then add --backup-done. Nothing was changed.");
                return 1;
            }
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, "[Run2]");
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line)
            {
                Console.WriteLine("[Run2] " + line);
                log.AppendLine(line);
            }
            Log("run 2 on " + drawing.Mark + " '" + drawing.Name + "' at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            bool opened = false, saved = false;
            string failure = null;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                var page = Page.Read(model, drawing);
                List<PlanAction> plan = PlacingPlanRules.Build(page.Views);
                if (PlacingPlanRules.Run1Deletes(plan).Count > 0 || plan.Any(a => a.Action == PlacingPlanRules.SetScale))
                    throw new InvalidOperationException("run 1 is not finished on this page (deletes or scale changes still planned)");
                int keep = plan.Count(a => a.Action == PlacingPlanRules.Keep), leave = plan.Count(a => a.Action == PlacingPlanRules.Leave);
                int addChains = plan.Count(a => a.Action == PlacingPlanRules.AddChain), addEdges = plan.Count(a => a.Action == PlacingPlanRules.AddEdgeChain);
                int addCallouts = plan.Count(a => a.Action == PlacingPlanRules.AddCallout);
                Log("plan: add " + addChains + " cut-view chains, " + addEdges + " edge chains, " + addCallouts + " callouts; keep " + keep + ", leave " + leave);
                if (addChains + addEdges + addCallouts == 0) throw new InvalidOperationException("nothing to add");

                AddCutChains(page, plan, Log);
                AddEdgeChains(page, plan, Log);
                AddCallouts(page, plan, Log);
                string label = SetSectionLabel(page, Log);
                if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the new objects");
                Check(model, drawing, keep + addChains + addEdges + addCallouts, leave, label, Log, "after adding");

                if (!handler.SaveActiveDrawing()) throw new InvalidOperationException("Tekla did not save the page");
                saved = true;
                Log("saved");
                if (!CloseActive(handler)) throw new InvalidOperationException("the saved page could not be closed for the final check");
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the saved page could not be reopened");
                Check(model, drawing, keep + addChains + addEdges + addCallouts, leave, label, Log, "after reopen");
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                Log("FAIL " + failure + (saved ? " (the page was already saved)" : " (nothing was saved)"));
            }
            finally
            {
                if (opened)
                {
                    bool closed = CloseActive(handler);
                    Log("closed " + (saved ? "after saving" : "without saving") + "=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
                }
            }
            Log(failure == null ? "RESULT PASS" : "RESULT FAIL");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "placing_run2_" + safe + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine("[Run2] report " + path);
            return failure == null ? 0 : 2;
        }

        /// <summary>Closes the active drawing without saving, retrying for up to 5 s. Tekla can refuse right after a save.</summary>
        internal static bool CloseActive(DrawingHandler handler)
        {
            for (int attempt = 0; attempt < 25; attempt++)
            {
                Drawing active = null;
                try { active = handler.GetActiveDrawing(); } catch { }
                if (active == null) return true;
                try { handler.CloseActiveDrawing(false); } catch { }
                Thread.Sleep(200);
            }
            return false;
        }

        private sealed class Page
        {
            public List<PlanView> Views = new List<PlanView>();
            public Dictionary<string, View> ViewObjects = new Dictionary<string, View>();
            public Dictionary<string, Dictionary<int, ReinforcementBase>> Bars = new Dictionary<string, Dictionary<int, ReinforcementBase>>();

            public static Page Read(TSModel.Model model, Drawing drawing)
            {
                var page = new Page();
                DrawingObjectEnumerator en = drawing.GetSheet().GetAllViews();
                while (en.MoveNext())
                {
                    if (!(en.Current is View view)) continue;
                    var bars = new Dictionary<int, ReinforcementBase>();
                    PlanView pv = PlacingPlan.ReadView(model, view, null, bars);
                    string key = (pv.Name.Length > 0 ? pv.Name : "(no name)") + " [" + pv.Type + "]";
                    if (page.ViewObjects.ContainsKey(key)) throw new InvalidOperationException("two views are both called " + key);
                    page.Views.Add(pv);
                    page.ViewObjects[key] = view;
                    page.Bars[key] = bars;
                }
                return page;
            }

            public PlanView View(string key)
            {
                return Views.First(v => (v.Name.Length > 0 ? v.Name : "(no name)") + " [" + v.Type + "]" == key);
            }
        }

        private static void AddCutChains(Page page, List<PlanAction> plan, Action<string> log)
        {
            foreach (PlanAction a in plan.Where(a => a.Action == PlacingPlanRules.AddChain))
            {
                ChainSpec spec = PlacingPlanRules.CutChain(page.View(a.View), a.BarId, CutPitchPaper);
                if (spec == null) throw new InvalidOperationException("no chain layout for " + a.What);
                ReinforcementBase bar = page.Bars[a.View][a.BarId];
                var attributes = new StraightDimensionSet.StraightDimensionSetAttributes(bar, ChainPreset);
                Create(page.ViewObjects[a.View], spec, attributes, a.View + " " + a.What, log);
            }
        }

        private static void AddEdgeChains(Page page, List<PlanAction> plan, Action<string> log)
        {
            List<PlanAction> edges = plan.Where(a => a.Action == PlacingPlanRules.AddEdgeChain).ToList();
            if (edges.Count == 0) return;
            string key = edges[0].View;
            Dictionary<int, ChainSpec> specs = PlacingPlanRules.EdgeChains(page.View(key), edges.Select(e => e.BarId), FirstTopPaper, FirstOtherPaper, EdgePitchPaper);
            foreach (PlanAction a in edges)
            {
                if (!specs.TryGetValue(a.BarId, out ChainSpec spec)) throw new InvalidOperationException("no chain layout for " + a.What + " (outline dimensions missing?)");
                ReinforcementBase bar = page.Bars[key][a.BarId];
                var attributes = new StraightDimensionSet.StraightDimensionSetAttributes(bar, ChainPreset);
                // Rev 2 edge labels are the bar mark and count: "RB10M 0066" / "x , 4 x".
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
                Create(page.ViewObjects[key], spec, attributes, key + " " + a.What + " " + spec.Side, log);
            }
        }

        private static void Create(View view, ChainSpec spec, StraightDimensionSet.StraightDimensionSetAttributes attributes, string what, Action<string> log)
        {
            var points = new PointList();
            foreach (double[] p in spec.Points) points.Add(new Point(p[0], p[1], 0.0));
            StraightDimensionSet set = new StraightDimensionSetHandler().CreateDimensionSet(
                view, points, new Vector(spec.Up[0], spec.Up[1], 0.0), spec.Distance, attributes);
            if (set == null) throw new InvalidOperationException("Tekla did not create the chain for " + what);
            log("chain added " + what + " points=" + spec.Points.Count.ToString(CultureInfo.InvariantCulture));
        }

        private static void AddCallouts(Page page, List<PlanAction> plan, Action<string> log)
        {
            List<PlanAction> calls = plan.Where(a => a.Action == PlacingPlanRules.AddCallout).ToList();
            if (calls.Count == 0) return;
            string key = calls[0].View;
            PlanView v = page.View(key);
            double scale = Math.Max(1.0, v.Scale);
            double[] box = PlacingPlanRules.OutlineBox(v);
            if (box == null) throw new InvalidOperationException("outline dimensions missing on " + key);
            double midY = (box[2] + box[3]) / 2.0, spanY = box[3] - box[2];
            var items = new List<CalloutItem>();
            var bars = new List<int>();
            foreach (PlanAction a in calls)
            {
                PlanBar bar = v.Bars.First(b => b.Id == a.BarId);
                double[] tip = PlacingPlanRules.CalloutTip(bar);
                string[] lines = a.Label.Split('/').Select(s => s.Trim()).ToArray();
                bool below = a.Why == "heavy bar" || (tip[1] - box[2]) / spanY < 0.28;
                items.Add(new CalloutItem
                {
                    Label = string.Join("\n", lines),
                    TipX = tip[0] / scale,
                    TipY = tip[1] / scale,
                    Width = Math.Max(lines.Max(l => l.Length), 7) * 1.25 + 2.0,
                    Height = lines.Length * 2.6 + 1.0,
                    Zone = below ? CalloutZone.Below : CalloutZone.Above
                });
                bars.Add(a.BarId);
            }
            CalloutLayoutResult fit = CalloutLayout.Arrange(items, box[0] / scale, box[1] / scale, box[2] / scale, box[3] / scale, new List<double[]>());
            log("callout layout: overlaps=" + fit.Overlaps + " crossings=" + fit.LeaderCrossings + " throughLabels=" + fit.LeadersThroughLabels
                + " longest=" + fit.LongestLeader.ToString("0.#", CultureInfo.InvariantCulture) + "mm" + (fit.Clean ? "" : " REVIEW"));
            for (int i = 0; i < items.Count; i++)
            {
                CalloutItem item = items[i];
                ReinforcementBase bar = page.Bars[key][bars[i]];
                var attributes = new Mark.MarkAttributes(bar);
                FontAttributes font = MarkFont();
                attributes.Content.Clear();
                if (item.Label.StartsWith("R", StringComparison.Ordinal))
                {
                    attributes.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Position()) { Font = font });
                    attributes.Content.Add(new NewLineElement());
                    attributes.Content.Add(new TextElement("x ", font));
                    attributes.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Number()) { Font = font });
                }
                else
                {
                    attributes.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Diameter()) { Font = font });
                    attributes.Content.Add(new TextElement(" - ", font));
                    attributes.Content.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Length()) { Font = font });
                    attributes.Content.Add(new NewLineElement());
                    attributes.Content.Add(new TextElement("T. & B.", font));
                }
                attributes.Frame = new Frame(FrameTypes.Rectangular, DrawingColors.Green);
                var m = new Mark(bar)
                {
                    Attributes = attributes,
                    InsertionPoint = new Point(item.X * scale, item.Y * scale, 0.0),
                    Placing = new LeaderLinePlacing(new Point(item.TipX * scale, item.TipY * scale, 0.0))
                };
                if (!m.Insert()) throw new InvalidOperationException("Tekla did not create the callout " + item.Label.Replace("\n", " "));
                log("callout added " + item.Label.Replace("\n", " / ") + " " + item.Zone);
            }
        }

        /// <summary>"A - A" in the section view's own label, when the elevation has exactly one one-letter section mark.</summary>
        private static string SetSectionLabel(Page page, Action<string> log)
        {
            string frontKey = page.ViewObjects.Keys.FirstOrDefault(k => k.EndsWith("[FrontView]", StringComparison.Ordinal));
            string sectionKey = page.ViewObjects.Keys.FirstOrDefault(k => k.EndsWith("[SectionView]", StringComparison.Ordinal));
            if (frontKey == null || sectionKey == null) return "";
            var names = new List<string>();
            DrawingObjectEnumerator en = page.ViewObjects[frontKey].GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is SectionMark sm) names.Add((sm.Attributes.MarkName ?? "").Trim());
            }
            if (names.Count != 1 || !Regex.IsMatch(names[0], "^[A-Za-z]$"))
            {
                log("REVIEW section label kept: section marks [" + string.Join(",", names) + "]");
                return "";
            }
            string wanted = names[0].ToUpperInvariant() + " - " + names[0].ToUpperInvariant();
            View view = page.ViewObjects[sectionKey];
            View.ViewAttributes attributes = view.Attributes;
            View.ViewMarkTagAttributes tag = attributes.TagsAttributes.TagA1;
            FontAttributes font = null;
            if (tag.TagContent != null)
                foreach (object part in tag.TagContent)
                {
                    if (font == null && part is TextElement t) font = t.Font;
                    if (font == null && part is PropertyElement p) font = p.Font;
                }
            var content = new ContainerElement();
            content.Add(font != null ? new TextElement(wanted, font) : new TextElement(wanted));
            tag.TagContent = content;
            attributes.TagsAttributes.TagA1 = tag;
            view.Attributes = attributes;
            if (!view.Modify()) throw new InvalidOperationException("Tekla refused the section label");
            log("section label set to '" + wanted + "'");
            return wanted;
        }

        private static void Check(TSModel.Model model, Drawing drawing, int keep, int leave, string label, Action<string> log, string when)
        {
            var page = Page.Read(model, drawing);
            List<PlanAction> plan = PlacingPlanRules.Build(page.Views);
            var problems = new List<string>();
            int adds = plan.Count(a => a.Action == PlacingPlanRules.AddChain || a.Action == PlacingPlanRules.AddEdgeChain || a.Action == PlacingPlanRules.AddCallout);
            if (adds != 0) problems.Add(adds + " items still missing: " + string.Join("; ", plan.Where(a => a.Action.StartsWith("ADD", StringComparison.Ordinal)).Select(a => a.What).Take(4)));
            if (PlacingPlanRules.Run1Deletes(plan).Count != 0) problems.Add("unwanted chains appeared");
            int k = plan.Count(a => a.Action == PlacingPlanRules.Keep), l = plan.Count(a => a.Action == PlacingPlanRules.Leave);
            if (k != keep) problems.Add("kept items " + k + ", expected " + keep);
            if (l != leave) problems.Add("outline dimensions " + l + ", expected " + leave);
            if (label.Length > 0 && !PlacingAudit.HasViewLabel(drawing.GetSheet(), label)) problems.Add("section label is not '" + label + "'");
            log("check " + when + ": " + (problems.Count == 0 ? "ok (" + k + " kept, " + l + " outline)" : string.Join("; ", problems)));
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        }

        /// <summary>Arial red at the Rev 2 annotation height (<see cref="TextRules.AnnotationMm"/>).</summary>
        private static FontAttributes MarkFont()
        {
            var font = new FontAttributes();
            font.Name = "Arial";
            font.Height = TextRules.AnnotationMm;
            font.Color = DrawingColors.Red;
            return font;
        }
    }
}
