using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Tekla.Structures.Drawing;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// --placing-run1 --mark W10-78 --backup-done: deletes the extra chains on the cut views and sets those
    /// views to the elevation scale. Every step is committed and read back; the page is saved only when the
    /// fresh plan shows nothing left to delete, every kept chain is still there and the scales match. Then it
    /// is reopened and checked again. Any failure closes the page without saving.
    /// </summary>
    public static class PlacingRun1
    {
        public static int Run(TSModel.Model model, string mark, bool backupDone, string outputDir)
        {
            if (!backupDone)
            {
                Console.WriteLine("[Run1] STOP: take a model backup first, then add --backup-done. Nothing was changed.");
                return 1;
            }
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, "[Run1]");
            if (drawing == null) return 1;

            var log = new StringBuilder();
            void Log(string line)
            {
                Console.WriteLine("[Run1] " + line);
                log.AppendLine(line);
            }
            Log("run 1 on " + drawing.Mark + " '" + drawing.Name + "' at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            bool opened = false, saved = false;
            string failure = null;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");

                var objects = new Dictionary<string, List<StraightDimensionSet>>();
                var views = new Dictionary<string, View>();
                List<PlanView> before = Read(model, drawing, objects, views);
                List<PlanAction> plan = PlacingPlanRules.Build(before);
                List<PlanAction> deletes = PlacingPlanRules.Run1Deletes(plan);
                int keep = plan.Count(a => a.Action == PlacingPlanRules.Keep);
                int leave = plan.Count(a => a.Action == PlacingPlanRules.Leave);
                Log("plan: delete " + deletes.Count + ", keep " + keep + ", leave " + leave + ", scale changes " + plan.Count(a => a.Action == PlacingPlanRules.SetScale));
                if (deletes.Count == 0) throw new InvalidOperationException("nothing to delete: the page is not the raw macro page this run expects");

                // Step 1: delete whole extra sets, commit, read back.
                foreach (PlanAction d in deletes)
                {
                    StraightDimensionSet set = objects[d.View][d.SetIndex];
                    if (!set.Delete()) throw new InvalidOperationException("Tekla refused to delete " + d.What);
                    Log("deleted " + d.View + " " + d.What);
                }
                if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the delete step");
                List<PlanAction> afterDelete = PlacingPlanRules.Build(Read(model, drawing, null, null));
                Check(afterDelete, keep, leave, false, Log);

                // Step 2: every view to the elevation scale, commit, read back.
                foreach (PlanAction s in afterDelete.Where(a => a.Action == PlacingPlanRules.SetScale))
                {
                    View view = views[s.View];
                    double target = double.Parse(s.What.Substring(s.What.LastIndexOf(':') + 1), CultureInfo.InvariantCulture);
                    View.ViewAttributes attributes = view.Attributes;
                    attributes.Scale = target;
                    view.Attributes = attributes;
                    if (!view.Modify()) throw new InvalidOperationException("Tekla refused the scale change on " + s.View);
                    Log("scale " + s.View + " " + s.What);
                }
                if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the scale step");
                Check(PlacingPlanRules.Build(Read(model, drawing, null, null)), keep, leave, true, Log);

                // Step 3: save, close, reopen, check again.
                if (!handler.SaveActiveDrawing()) throw new InvalidOperationException("Tekla did not save the page");
                saved = true;
                Log("saved");
                if (!PlacingRun2.CloseActive(handler)) throw new InvalidOperationException("the saved page could not be closed for the final check");
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the saved page could not be reopened");
                Check(PlacingPlanRules.Build(Read(model, drawing, null, null)), keep, leave, true, Log);
                Log("after reopen: the saved page matches");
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
                    bool closed = false;
                    closed = PlacingRun2.CloseActive(handler);
                    Log("closed " + (saved ? "after saving" : "without saving") + "=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
                }
            }
            Log(failure == null ? "RESULT PASS" : "RESULT FAIL");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "placing_run1_" + safe + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine("[Run1] report " + path);
            return failure == null ? 0 : 2;
        }

        /// <summary>Fresh plan must have nothing left to delete, the same kept and left sets and, after step 2, no scale change.</summary>
        private static void Check(List<PlanAction> plan, int keep, int leave, bool scaled, Action<string> log)
        {
            var problems = new List<string>();
            int left = PlacingPlanRules.Run1Deletes(plan).Count;
            if (left != 0) problems.Add(left + " sets still to delete");
            int k = plan.Count(a => a.Action == PlacingPlanRules.Keep), l = plan.Count(a => a.Action == PlacingPlanRules.Leave);
            if (k != keep) problems.Add("kept chains " + k + ", expected " + keep);
            if (l != leave) problems.Add("outline dimensions " + l + ", expected " + leave);
            int scales = plan.Count(a => a.Action == PlacingPlanRules.SetScale);
            if (scaled && scales != 0) problems.Add(scales + " views not at the elevation scale");
            log("check" + (scaled ? " after scale" : " after delete") + ": " + (problems.Count == 0 ? "ok" : string.Join("; ", problems)));
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        }

        private static List<PlanView> Read(TSModel.Model model, Drawing drawing, Dictionary<string, List<StraightDimensionSet>> objects, Dictionary<string, View> views)
        {
            var result = new List<PlanView>();
            DrawingObjectEnumerator en = drawing.GetSheet().GetAllViews();
            while (en.MoveNext())
            {
                if (!(en.Current is View view)) continue;
                var sets = new List<StraightDimensionSet>();
                PlanView pv = PlacingPlan.ReadView(model, view, sets);
                string key = (pv.Name.Length > 0 ? pv.Name : "(no name)") + " [" + pv.Type + "]";
                if (objects != null)
                {
                    if (objects.ContainsKey(key)) throw new InvalidOperationException("two views are both called " + key);
                    objects[key] = sets;
                }
                if (views != null) views[key] = view;
                result.Add(pv);
            }
            return result;
        }
    }
}
