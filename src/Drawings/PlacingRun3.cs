using System;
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
    /// --placing-run3 --mark W10-78 [--dry] --backup-done: finishing pass on a page that run 1 and run 2 have done.
    /// 1. edge chain tags: mark on the upper right, "x , N x" on the lower right, every other tag empty;
    /// 2. side edge chains pushed out to 30 mm so callouts fit between them and the wall;
    /// 3. callouts re-placed around the wall with leaders up to 40 mm;
    /// 4. "VIEW" dropped from view captions;
    /// 5. views moved inside the frame, the other views under the elevation, the section left of the BOM;
    /// 6. GENERAL NOTES above the title block.
    /// Each step is committed and read back. The page is saved only when every check passes, then reopened and
    /// checked again. --dry reads and reports only.
    /// </summary>
    public static class PlacingRun3
    {
        private const string Tag = "[Run3]";
        private const double TagAllowance = 20.0;
        private const double DefaultTopBand = 30.0, DefaultBottomBand = 20.0;
        private const double NotesFont = 2.5;
        private const string DefaultAir = "4% TO 7%";
        private const string ChainPreset = "SP_REBAR_DIMProp_RT_Tag";

        public static int Run(TSModel.Model model, string mark, bool backupDone, bool dry, string outputDir, bool pointsTest = false, bool keepOpen = false)
        {
            if (pointsTest) return PointsTest(model, mark, outputDir, keepOpen);
            if (!dry && !backupDone)
            {
                Console.WriteLine(Tag + " STOP: take a model backup first, then add --backup-done (or use --dry). Nothing was changed.");
                return 1;
            }
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line)
            {
                Console.WriteLine(Tag + " " + line);
                log.AppendLine(line);
            }
            Log((dry ? "DRY RUN" : "run 3") + " on " + drawing.Mark + " '" + drawing.Name + "' at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            bool opened = false, saved = false;
            string failure = null;
            var reviews = new List<string>();
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                ContainerView sheet = drawing.GetSheet();
                PlacingProfile profile = PlacingProfile.Load("paisley");
                SheetFrame frame = profile.SheetFrame(sheet.Width, sheet.Height);
                Log("profile " + profile.Source + (string.IsNullOrWhiteSpace(profile.LayoutName) ? "" : ", layout '" + profile.LayoutName + "'"));
                if (!profile.FromFile) reviews.Add("frame from the built-in defaults (" + profile.Source + ")");
                Log("sheet " + PaperBox.F(sheet.Width) + " x " + PaperBox.F(sheet.Height) + ", " + frame);

                Page page = Page.Read(model, drawing);
                List<PlanAction> plan = PlacingPlanRules.Build(page.Views);
                if (PlacingPlanRules.Run1Deletes(plan).Count > 0 || plan.Any(a => a.Action == PlacingPlanRules.SetScale))
                    throw new InvalidOperationException("run 1 is not finished on this page");
                if (plan.Any(a => a.Action.StartsWith("ADD", StringComparison.Ordinal)))
                    throw new InvalidOperationException("run 2 is not finished on this page");
                int keep = plan.Count(a => a.Action == PlacingPlanRules.Keep), leave = plan.Count(a => a.Action == PlacingPlanRules.Leave);
                Log("plan: keep " + keep + ", leave " + leave);
                string front = page.Front();
                CutReport(page, front, Log);

                // 1f: Rev 2 groups two equal spaces too ("2@360=720"); the presets start at three. Runs first: changing the
                // grouping moves the dimension lines (real run 17:45: A-A 18 mm wider), and the steps below set the lines.
                Dictionary<string, double> linesBeforeGrouping = SectionLines(page, true);
                int combine = CombineTwo(page, dry, Log);
                if (!dry && combine > 0)
                {
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the grouping step");
                    page = Page.Read(model, drawing);
                    if (CombineTwo(page, true, null) > 0) throw new InvalidOperationException("bar chains still group only three or more equal spaces");
                    // A distance change does not always move the line 1:1, so measure and correct, at most 3 passes.
                    for (int pass = 1; RestoreSectionLines(page, linesBeforeGrouping, Log, true) > 0; pass++)
                    {
                        if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the grouping line step");
                        page = Page.Read(model, drawing);
                        if (pass >= 3 && RestoreSectionLines(page, linesBeforeGrouping, null, true) > 0)
                            throw new InvalidOperationException("dimension lines did not go back to where they were before the grouping step");
                        if (pass >= 3) break;
                    }
                    Log("check grouping and lines: ok");
                }

                // 1 + 2: tags and side chains
                List<TagJob> tags = EdgeTags(page, plan, front);
                Log("edge chains to retag: " + tags.Count);
                if (dry)
                {
                    try { CheckTags(page, front, tags.Count, Log); Log("edge tags now: already in the run 3 form"); }
                    catch (Exception ex) { Log("edge tags now: " + ex.Message); }
                }
                Dictionary<int, double> shifts = SideShifts(page, front, Log);
                if (!dry)
                {
                    foreach (TagJob t in tags) ApplyTags(t);
                    foreach (KeyValuePair<int, double> s in shifts)
                    {
                        StraightDimensionSet set = page.Sets[front][s.Key];
                        set.Distance = set.Distance + s.Value;
                        if (!set.Modify()) throw new InvalidOperationException("Tekla refused to move side chain " + s.Key);
                    }
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the tag and chain step");
                    page = Page.Read(model, drawing);
                    CheckTags(page, front, tags.Count, Log);
                    if (SideShifts(page, front, null).Count > 0) throw new InvalidOperationException("side chains did not move to " + PlacingRun3Rules.SideFirstPaper + " mm");
                    Log("check tags and side chains: ok");
                }

                // 1c (section chain points onto the bar line) is NOT run: rebuilding a chain left a magenta '?' point
                // and moved the chain (points test 2026-12-02, saved by mistake on W10-78). Report only.
                AlignSectionPoints(page, true, false, Log);

                // 1b: section chain tags to the top end, as in Rev 2 and as the run 2 chains already are
                Dictionary<string, double> linesBefore = SectionLines(page);
                int flipped = FlipSectionTags(page, dry, Log);
                if (!dry && flipped > 0)
                {
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the section tag step");
                    page = Page.Read(model, drawing);
                    int still = FlipSectionTags(page, true, null);
                    if (still > 0) throw new InvalidOperationException(still + " section chains still have their tags at the start end");
                    // The flip may move the dimension lines (real run 2026-12-03: A-A grew 7.7 mm); put them back.
                    if (RestoreSectionLines(page, linesBefore, Log) > 0)
                    {
                        if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the section line step");
                        page = Page.Read(model, drawing);
                        if (RestoreSectionLines(page, linesBefore, null) > 0)
                            throw new InvalidOperationException("section dimension lines did not go back to where they were before the tag step");
                    }
                    Log("check section tags and lines: ok");
                }

                // 1d: even pitch for the chains in the cut views (R1: a chain squeezed between two others clashes once its tags are at the top)
                int repacked = RepackCutChains(page, front, dry, Log);
                if (!dry && repacked > 0)
                {
                    // A distance change does not always move the line by the same amount (run 2026-12-03 15:54: 2 chains
                    // still off after one pass), so measure again and correct, at most 3 passes.
                    var off = new List<string>();
                    for (int pass = 1; ; pass++)
                    {
                        if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the chain pitch step");
                        page = Page.Read(model, drawing);
                        off.Clear();
                        if (RepackCutChains(page, front, true, s => off.Add(s)) == 0) break;
                        if (pass >= 3) throw new InvalidOperationException("cut-view chains still off the even pitch after 3 passes: " + string.Join("; ", off));
                        Log("pass " + pass + " left " + string.Join("; ", off.Where(s => s.Contains(" mm off the wall"))));
                        RepackCutChains(page, front, false, Log);
                    }
                    Log("check cut chain pitch: ok");
                }

                // 1e: section symbol at both ends of the cut line, as in Rev 2 (B5)
                int symbols = BothEndSymbols(page, front, dry, Log);
                if (!dry && symbols > 0 && !drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the section symbol step");

                // 3: callouts
                List<Callout> callouts = PlanCallouts(page, front, dry ? shifts : new Dictionary<int, double>(), Log, reviews);
                if (!dry)
                {
                    foreach (Callout c in callouts)
                    {
                        c.Mark.InsertionPoint = new Point(c.Item.X * c.Scale, c.Item.Y * c.Scale, 0.0);
                        FrameFirstLine(c.Mark);
                        if (!c.Mark.Modify()) throw new InvalidOperationException("Tekla refused to move callout " + c.Item.Label.Replace("\n", " / "));
                    }
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the callout step");
                }
                else Log("callouts with the frame round the whole label: " + callouts.Count(c => NeedsFirstLineFrame(c.Mark)) + " (frame goes to the first line only)");

                // 4: captions
                List<string> captions = DropViewWord(page, dry, Log);
                List<string> scales = DropScale(page, front, dry, Log);
                if (!dry && captions.Count + scales.Count > 0 && !drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the caption step");

                // 5: view layout
                if (!dry) page = Page.Read(model, drawing);
                double pendingLeft = dry && shifts.Count > 0 ? shifts.Values.Max() / Math.Max(1.0, page.View(front).Scale) : 0.0;
                List<ViewMove> moves = LayoutViews(page, front, frame, pendingLeft, Log);
                if (!dry)
                {
                    foreach (ViewMove m in moves.Where(m => Math.Abs(m.Dx) > 0.05 || Math.Abs(m.Dy) > 0.05))
                    {
                        View view = page.ViewObjects[m.View];
                        View.ViewAttributes attributes = view.Attributes;
                        attributes.FixedViewPlacing = true;
                        view.Attributes = attributes;
                        view.Origin = new Point(view.Origin.X + m.Dx, view.Origin.Y + m.Dy, 0.0);
                        if (!view.Modify()) throw new InvalidOperationException("Tekla refused to move " + m.View);
                    }
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the view moves");
                    page = Page.Read(model, drawing);
                    CheckLayout(page, frame, Log);
                }

                // 6: general notes
                string[] notes = NotesRows(model, drawing, Log);
                if (!dry)
                {
                    PlaceNotes(drawing, sheet, frame, notes, Log);
                    page = Page.Read(model, drawing);
                    CheckAll(model, drawing, page, frame, keep, leave, tags.Count, captions, Log, "after run 3");

                    if (!handler.SaveActiveDrawing()) throw new InvalidOperationException("Tekla did not save the page");
                    saved = true;
                    Log("saved");
                    if (!PlacingRun2.CloseActive(handler)) throw new InvalidOperationException("the saved page could not be closed for the final check");
                    opened = handler.SetActiveDrawing(drawing, false);
                    if (!opened) throw new InvalidOperationException("the saved page could not be reopened");
                    sheet = drawing.GetSheet();
                    CheckAll(model, drawing, Page.Read(model, drawing), frame, keep, leave, tags.Count, captions, Log, "after reopen");
                }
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
                    bool closed = PlacingRun2.CloseActive(handler);
                    Log("closed " + (saved ? "after saving" : "without saving") + "=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
                }
            }
            foreach (string r in reviews) Log("REVIEW " + r);
            Log("check in the PDF: edge tags read 'RB.. ....' over 'x , N x' once; nothing past the frame; GENERAL NOTES above the title block");
            Log(failure == null ? (dry ? "RESULT PASS (dry run, nothing changed)" : "RESULT PASS") : "RESULT FAIL");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            string path = Path.Combine(outputDir, "placing_run3_" + safe + (dry ? "_dry" : "") + ".txt");
            File.WriteAllText(path, log.ToString());
            Console.WriteLine(Tag + " report " + path);
            return failure == null ? 0 : 2;
        }

        // ---------- page ----------

        private sealed class Page
        {
            public List<PlanView> Views = new List<PlanView>();
            public Dictionary<string, View> ViewObjects = new Dictionary<string, View>();
            public Dictionary<string, List<StraightDimensionSet>> Sets = new Dictionary<string, List<StraightDimensionSet>>();
            public Dictionary<string, List<Mark>> Marks = new Dictionary<string, List<Mark>>();
            public Dictionary<string, Dictionary<int, ReinforcementBase>> Bars = new Dictionary<string, Dictionary<int, ReinforcementBase>>();

            public static Page Read(TSModel.Model model, Drawing drawing)
            {
                var page = new Page();
                DrawingObjectEnumerator en = drawing.GetSheet().GetAllViews();
                while (en.MoveNext())
                {
                    if (!(en.Current is View view)) continue;
                    var sets = new List<StraightDimensionSet>();
                    var bars = new Dictionary<int, ReinforcementBase>();
                    PlanView pv = PlacingPlan.ReadView(model, view, sets, bars);
                    string key = Key(pv);
                    if (page.ViewObjects.ContainsKey(key)) throw new InvalidOperationException("two views are both called " + key);
                    page.Views.Add(pv);
                    page.ViewObjects[key] = view;
                    page.Sets[key] = sets;
                    page.Bars[key] = bars;
                    var marks = new List<Mark>();
                    DrawingObjectEnumerator objects = view.GetAllObjects();
                    while (objects.MoveNext())
                        if (objects.Current is Mark m) marks.Add(m);
                    page.Marks[key] = marks;
                }
                return page;
            }

            public static string Key(PlanView v) => (v.Name.Length > 0 ? v.Name : "(no name)") + " [" + v.Type + "]";

            public PlanView View(string key) => Views.First(v => Key(v) == key);

            public string Front()
            {
                List<string> fronts = ViewObjects.Keys.Where(k => k.EndsWith("[FrontView]", StringComparison.Ordinal)).ToList();
                if (fronts.Count != 1) throw new InvalidOperationException("expected one elevation (FrontView), found " + fronts.Count);
                return fronts[0];
            }
        }

        // ---------- 1: edge tags ----------

        private sealed class TagJob
        {
            public StraightDimensionSet Set;
            public int SetIndex;
            public string Lower = "";
        }

        private static List<TagJob> EdgeTags(Page page, List<PlanAction> plan, string front)
        {
            var jobs = new List<TagJob>();
            PlanView v = page.View(front);
            foreach (PlanAction a in plan.Where(a => a.View == front && a.Action == PlacingPlanRules.Keep && a.Why.StartsWith("edge chain", StringComparison.Ordinal)))
            {
                PlanBar bar = v.Bars.FirstOrDefault(b => b.Id == a.BarId);
                if (bar == null) throw new InvalidOperationException("edge chain " + a.What + " has no bar in the view");
                jobs.Add(new TagJob { Set = page.Sets[front][a.SetIndex], SetIndex = a.SetIndex, Lower = LowerTag(bar.Shapes.Count) });
            }
            return jobs;
        }

        /// <summary>Rev 2 prints the count as "x , 4 x". Plain text: no property for Tekla to repeat.</summary>
        private static string LowerTag(int count) => "x , " + count.ToString(CultureInfo.InvariantCulture) + " x";

        private static void ApplyTags(TagJob job)
        {
            StraightDimensionSet.StraightDimensionSetAttributes attributes = job.Set.Attributes;
            FontAttributes font = MarkFont();
            var upper = new ContainerElement();
            upper.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Position()) { Font = font });
            upper.Frame = new Frame(FrameTypes.Rectangular, DrawingColors.Green);
            var lower = new ContainerElement();
            lower.Add(new TextElement(job.Lower, font));
            attributes.LeftUpperTag = new ContainerElement();
            attributes.LeftMiddleTag = new ContainerElement();
            attributes.LeftLowerTag = new ContainerElement();
            attributes.RightMiddleTag = new ContainerElement();
            attributes.RightUpperTag = upper;
            attributes.RightLowerTag = lower;
            job.Set.Attributes = attributes;
            if (!job.Set.Modify()) throw new InvalidOperationException("Tekla refused the tags on edge chain " + job.SetIndex);
        }

        /// <summary>
        /// Finds the edge chains again from a fresh plan (set order can change after a reopen; checking by the old
        /// index read the wrong sets on 2026-12-02) and checks their tags.
        /// </summary>
        private static void CheckTags(Page page, string front, int expected, Action<string> log)
        {
            var problems = new List<string>();
            List<StraightDimensionSet> sets = page.Sets[front];
            List<TagJob> found = EdgeTags(page, PlacingPlanRules.Build(page.Views), front);
            if (found.Count != expected) problems.Add("edge chains " + found.Count + ", expected " + expected);
            foreach (int i in found.Select(j => j.SetIndex))
            {
                StraightDimensionSet.StraightDimensionSetAttributes a = sets[i].Attributes;
                int others = Parts(a.LeftUpperTag).Count + Parts(a.LeftMiddleTag).Count + Parts(a.LeftLowerTag).Count + Parts(a.RightMiddleTag).Count;
                List<object> upper = Parts(a.RightUpperTag), lower = Parts(a.RightLowerTag);
                string text = string.Concat(lower.OfType<TextElement>().Select(t => t.Value));
                if (others != 0) problems.Add("edge chain " + i + " still has " + others + " other tag parts");
                if (!upper.OfType<PropertyElement>().Any()) problems.Add("edge chain " + i + " lost its mark tag");
                if (lower.Count != 1 || !text.StartsWith("x , ", StringComparison.Ordinal)) problems.Add("edge chain " + i + " lower tag reads '" + text + "'");
            }
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        }

        private static List<object> Parts(ContainerElement c)
        {
            var parts = new List<object>();
            if (c == null) return parts;
            foreach (object o in c) parts.Add(o);
            return parts;
        }

        // ---------- 1c: section chain points ----------

        /// <summary>
        /// The bar line of a vertical section chain: the across position of its points that lie strictly between the
        /// two ends (the bar ends). Null when there are none or they disagree.
        /// </summary>
        private static double? BarLine(PlanSet s)
        {
            if (s.Points.Count < 3) return null;
            double lo = s.Points.Min(p => p[1]), hi = s.Points.Max(p => p[1]);
            List<double> inner = s.Points.Where(p => p[1] > lo + 1.0 && p[1] < hi - 1.0).Select(p => p[0]).ToList();
            if (inner.Count == 0) return null;
            double x = inner.Average();
            return inner.All(v => Math.Abs(v - x) < 1.0) ? x : (double?)null;
        }

        /// <summary>
        /// Section-view bar chains with points off their bar line (the wall corners): moves those points' across
        /// coordinate onto the bar line and keeps the along coordinate, so the measured values do not change.
        /// Returns how many chains need it; changes them unless <paramref name="dry"/>; only the first when <paramref name="one"/>.
        /// </summary>
        private static int AlignSectionPoints(Page page, bool dry, bool one, Action<string> log)
        {
            int count = 0;
            foreach (string key in page.ViewObjects.Keys.Where(k => k.EndsWith("[SectionView]", StringComparison.Ordinal)).ToList())
            {
                PlanView v = page.View(key);
                List<StraightDimensionSet> sets = page.Sets[key];
                foreach (PlanSet s in v.Sets)
                {
                    if (s.BarIds.Count == 0 || s.Up == null || Math.Abs(s.Up[0]) < 0.9 || s.Index >= sets.Count) continue;
                    double? line = BarLine(s);
                    if (line == null || s.Points.All(p => Math.Abs(p[0] - line.Value) < 1.0)) continue;
                    count++;
                    log?.Invoke("section chain " + s.Index + " bars " + string.Join(",", s.BarIds) + ": points at x "
                        + string.Join(" ", s.Points.Select(p => p[0].ToString("0.#", CultureInfo.InvariantCulture)).Distinct())
                        + " to bar line " + line.Value.ToString("0.#", CultureInfo.InvariantCulture));
                    if (dry || (one && count > 1)) continue;
                    // Moving the points does not stick: Tekla snaps associative points back to the wall corners
                    // (points test 2026-12-02). Rebuild the chain instead, the way run 2 builds its section chains:
                    // same values, same dimension line, linked to the same bar, every point on the bar line, tags at the top.
                    if (!page.Bars[key].TryGetValue(s.BarIds[0], out ReinforcementBase bar))
                        throw new InvalidOperationException("bar " + s.BarIds[0] + " of section chain " + s.Index + " is not drawn in the view");
                    List<double> ys = s.Points.Select(p => Math.Round(p[1], 1)).Distinct().OrderBy(y => y).ToList();
                    if (ys.Count < 2) throw new InvalidOperationException("section chain " + s.Index + " has fewer than two values");
                    var points = new PointList();
                    foreach (double y in ys) points.Add(new Point(line.Value, y, 0.0));
                    double dimLine = LineAt(s, s.Distance);
                    double distance = Math.Abs(dimLine - line.Value);
                    var attributes = new StraightDimensionSet.StraightDimensionSetAttributes(bar, ChainPreset);
                    // The distance read from a single dimension does not match the one CreateDimensionSet takes (points test
                    // 2026-12-02: line -336 became -3985), so the new chain gets the old chain's own set-level Distance.
                    double setDistance = sets[s.Index].Distance;
                    if (!sets[s.Index].Delete()) throw new InvalidOperationException("Tekla refused to remove section chain " + s.Index);
                    StraightDimensionSet made = new StraightDimensionSetHandler().CreateDimensionSet(page.ViewObjects[key], points,
                        new Vector(s.Up[0], s.Up[1], 0.0), distance, attributes);
                    if (made == null) throw new InvalidOperationException("Tekla did not rebuild section chain " + s.Index);
                    made.Distance = setDistance;
                    if (!made.Modify()) throw new InvalidOperationException("Tekla refused the distance of rebuilt section chain " + s.Index);
                    log?.Invoke("  rebuilt section chain " + s.Index + " with set distance " + setDistance.ToString("0.#", CultureInfo.InvariantCulture)
                        + " (read back " + made.Distance.ToString("0.#", CultureInfo.InvariantCulture) + ")");
                }
            }
            log?.Invoke("section chains with points off the bar line: " + count + (dry ? "" : one ? " (first one rebuilt)" : " (rebuilt on the bar line)"));
            return count;
        }

        private static void CheckPoints(Page page, Action<string> log)
        {
            int left = AlignSectionPoints(page, true, false, null);
            if (left > 0) throw new InvalidOperationException(left + " section chains still have points off the bar line");
            log("check section points: ok");
        }

        /// <summary>
        /// --placing-run3 --mark X --points-test: moves the points of ONE section chain, commits, reads it back and closes
        /// WITHOUT saving. Shows whether Tekla keeps the new points, the values and the bar link.
        /// </summary>
        private static int PointsTest(TSModel.Model model, string mark, string outputDir, bool keepOpen)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line) { Console.WriteLine(Tag + " " + line); log.AppendLine(line); }
            Log("POINTS TEST on " + drawing.Mark + " (never saves) at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            bool opened = false, pass = false;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                Page page = Page.Read(model, drawing);
                string key = page.ViewObjects.Keys.First(k => k.EndsWith("[SectionView]", StringComparison.Ordinal));
                PlanSet target = page.View(key).Sets.FirstOrDefault(s => s.BarIds.Count > 0 && s.Up != null && Math.Abs(s.Up[0]) >= 0.9
                    && BarLine(s) != null && s.Points.Any(p => Math.Abs(p[0] - BarLine(s).Value) >= 1.0));
                if (target == null) throw new InvalidOperationException("no section chain with points off its bar line");
                double line = BarLine(target).Value;
                string Values(PlanSet s) => string.Join(" ", s.Points.Select(p => Math.Round(p[1], 1)).Distinct().OrderBy(y => y)
                    .Select(y => y.ToString("0.#", CultureInfo.InvariantCulture)));
                string before = Values(target);
                string bars = string.Join(",", target.BarIds.OrderBy(i => i));
                AlignSectionPoints(page, false, true, Log);
                if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the test");
                PlanSet after = Page.Read(model, drawing).View(key).Sets.FirstOrDefault(s => string.Join(",", s.BarIds.OrderBy(i => i)) == string.Join(",", target.BarIds.OrderBy(i => i)));
                if (after == null) throw new InvalidOperationException("the rebuilt chain is not linked to bar " + string.Join(",", target.BarIds));
                Log("dimension line before " + LineAt(target, target.Distance).ToString("0.#", CultureInfo.InvariantCulture)
                    + ", after " + LineAt(after, after.Distance).ToString("0.#", CultureInfo.InvariantCulture));
                Log("before: points y " + before + ", bars " + bars);
                Log("after:  points x " + string.Join(" ", after.Points.Select(p => p[0].ToString("0.#", CultureInfo.InvariantCulture)).Distinct())
                    + ", points y " + Values(after) + ", bars " + string.Join(",", after.BarIds.OrderBy(i => i)));
                double scale = Math.Max(1.0, page.View(key).Scale);
                double shift = Math.Abs(LineAt(after, after.Distance) - LineAt(target, target.Distance)) / scale;
                Log("dimension line moved " + shift.ToString("0.#", CultureInfo.InvariantCulture) + " mm on paper (from single-dimension distances; may not be reliable, check on screen)");
                bool onLine = after.Points.All(p => Math.Abs(p[0] - line) < 1.0);
                bool sameValues = Values(after) == before;
                bool linked = string.Join(",", after.BarIds.OrderBy(i => i)) == bars;
                Log("on the bar line: " + (onLine ? "yes" : "NO") + "; same values: " + (sameValues ? "yes" : "NO") + "; still linked to the bars: " + (linked ? "yes" : "NO"));
                pass = onLine && sameValues && linked;
            }
            catch (Exception ex) { Log("FAIL " + ex.Message); }
            finally
            {
                if (opened && keepOpen)
                    Log("LEFT OPEN, NOT SAVED: look at the rebuilt chain in A-A, then close the page in Tekla and choose Don't Save");
                else if (opened)
                    Log("closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }
            Log(pass ? "RESULT PASS (test only, nothing saved)" : "RESULT FAIL (nothing saved)");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(Path.Combine(outputDir, "placing_points_test_" + safe + ".txt"), log.ToString());
            return pass ? 0 : 2;
        }

        // ---------- 1b: section tags ----------

        /// <summary>
        /// Section-view bar chains whose tags sit at the start end (left tags only; the macro preset, printed at the
        /// bottom on W10-78) get the same tags at the far end (right tags), where the run 2 chains and Rev 2 have them.
        /// Returns how many chains need it; changes them unless <paramref name="dry"/>.
        /// </summary>
        private static int FlipSectionTags(Page page, bool dry, Action<string> log)
        {
            int count = 0;
            foreach (string key in page.ViewObjects.Keys.Where(k => k.EndsWith("[SectionView]", StringComparison.Ordinal)).ToList())
            {
                PlanView v = page.View(key);
                List<StraightDimensionSet> sets = page.Sets[key];
                foreach (PlanSet s in v.Sets)
                {
                    if (s.BarIds.Count == 0 || s.Up == null || Math.Abs(s.Up[0]) < 0.9 || s.Index >= sets.Count) continue;
                    StraightDimensionSet set = sets[s.Index];
                    StraightDimensionSet.StraightDimensionSetAttributes a = set.Attributes;
                    int left = Parts(a.LeftUpperTag).Count + Parts(a.LeftMiddleTag).Count + Parts(a.LeftLowerTag).Count;
                    int right = Parts(a.RightUpperTag).Count + Parts(a.RightMiddleTag).Count + Parts(a.RightLowerTag).Count;
                    if (left == 0 || right != 0) continue;
                    count++;
                    if (dry) continue;
                    a.RightUpperTag = a.LeftUpperTag;
                    a.RightMiddleTag = a.LeftMiddleTag;
                    a.RightLowerTag = a.LeftLowerTag;
                    a.LeftUpperTag = new ContainerElement();
                    a.LeftMiddleTag = new ContainerElement();
                    a.LeftLowerTag = new ContainerElement();
                    set.Attributes = a;
                    if (!set.Modify()) throw new InvalidOperationException("Tekla refused the tags on section chain " + s.Index);
                }
            }
            log?.Invoke("section chains with tags at the start end: " + count + (dry ? "" : " (moved to the far end)"));
            return count;
        }

        /// <summary>
        /// R1: in every view but the elevation, the bar chains on each side of the wall get an even pitch
        /// (<see cref="PlacingRun3Rules.CutChainPitch"/>), innermost line kept, order kept. Moves through the set
        /// Distance. Returns how many chains are off the pitch; changes them unless <paramref name="dry"/>.
        /// </summary>
        private static int RepackCutChains(Page page, string front, bool dry, Action<string> log)
        {
            int count = 0;
            foreach (string key in page.ViewObjects.Keys.Where(k => k != front).ToList())
            {
                PlanView v = page.View(key);
                double scale = Math.Max(1.0, v.Scale);
                List<StraightDimensionSet> sets = page.Sets[key];
                List<PlanSet> bars = v.Sets.Where(s => s.BarIds.Count > 0 && s.Up != null && s.Points.Count > 0 && s.Index < sets.Count).ToList();
                foreach (bool vertical in new[] { true, false })
                    foreach (int u in new[] { -1, 1 })
                    {
                        List<PlanSet> side = bars.Where(s => vertical ? Math.Abs(s.Up[0]) >= 0.9 && Math.Sign(s.Up[0]) == u
                                                                      : Math.Abs(s.Up[1]) >= 0.9 && Math.Sign(s.Up[1]) == u).ToList();
                        if (side.Count < 2) continue;
                        IEnumerable<double> across = bars.SelectMany(s => s.Points).Select(p => vertical ? p[0] : p[1]);
                        double face = u > 0 ? across.Max() : across.Min();
                        List<double> offsets = side.Select(s => (LineAt(s, s.Distance) - face) * u / scale).ToList();
                        double pitch = vertical ? PlacingRun3Rules.CutChainPitch : PlacingRun3Rules.CutChainPitchAcross;
                        double[] target = PlacingRun3Rules.Repack(offsets, pitch);
                        for (int i = 0; i < side.Count; i++)
                        {
                            double move = target[i] - offsets[i];
                            if (Math.Abs(move) <= 0.3) continue;
                            count++;
                            log?.Invoke(key + " chain " + side[i].Index + " bars " + string.Join(",", side[i].BarIds) + ": " + PaperBox.F(offsets[i])
                                + " mm off the wall, to " + PaperBox.F(target[i]) + " mm (pitch " + PaperBox.F(pitch) + ")");
                            if (dry) continue;
                            StraightDimensionSet set = sets[side[i].Index];
                            set.Distance = set.Distance + move * scale;
                            if (!set.Modify()) throw new InvalidOperationException("Tekla refused to move chain " + side[i].Index + " on " + key);
                        }
                    }
            }
            log?.Invoke("cut-view chains off the even pitch: " + count + (dry ? "" : " (moved)"));
            return count;
        }

        /// <summary>
        /// Bar chains on every view whose equal spaces are grouped from three up: set to two, as Rev 2 prints
        /// ("2@360=720", "102 2@203=406"). Chains with grouping off and outline dimensions stay. Returns how many.
        /// </summary>
        private static int CombineTwo(Page page, bool dry, Action<string> log)
        {
            int count = 0;
            foreach (string key in page.ViewObjects.Keys.ToList())
            {
                List<StraightDimensionSet> sets = page.Sets[key];
                foreach (PlanSet s in page.View(key).Sets.Where(x => x.BarIds.Count > 0 && x.Index < sets.Count))
                {
                    StraightDimensionSet set = sets[s.Index];
                    StraightDimensionSet.StraightDimensionSetAttributes a = set.Attributes;
                    if (a.CombinedDimension == null || a.CombinedDimension.Format.ToString() == "Off" || a.CombinedDimension.MinimumNumberToCombine <= 2) continue;
                    count++;
                    if (dry) continue;
                    a.CombinedDimension.MinimumNumberToCombine = 2;
                    set.Attributes = a;
                    if (!set.Modify()) throw new InvalidOperationException("Tekla refused the grouping on chain " + s.Index + " of " + key);
                }
            }
            log?.Invoke("bar chains grouping equal spaces from three: " + count + (dry ? "" : " (now from two)"));
            return count;
        }

        /// <summary>Section-view bar chains: "view|bar ids" to the dimension line position (view units). Duplicate keys are left out.</summary>
        private static Dictionary<string, double> SectionLines(Page page, bool allViews = false)
        {
            var lines = new Dictionary<string, double>();
            var twice = new HashSet<string>();
            foreach (string key in page.ViewObjects.Keys.Where(k => allViews || k.EndsWith("[SectionView]", StringComparison.Ordinal)))
                foreach (PlanSet s in page.View(key).Sets)
                {
                    if (s.BarIds.Count == 0 || s.Up == null || s.Points.Count == 0) continue;
                    string id = key + "|" + string.Join(",", s.BarIds.OrderBy(i => i));
                    if (lines.ContainsKey(id)) twice.Add(id);
                    lines[id] = LineAt(s, s.Distance);
                }
            foreach (string id in twice) lines.Remove(id);
            return lines;
        }

        /// <summary>
        /// Moves section chains whose dimension line is no longer where it was (more than 0.3 mm on paper) back,
        /// through the set-level Distance (as the side push does). Returns how many needed it.
        /// </summary>
        private static int RestoreSectionLines(Page page, Dictionary<string, double> before, Action<string> log, bool allViews = false)
        {
            int count = 0;
            foreach (string key in page.ViewObjects.Keys.Where(k => allViews || k.EndsWith("[SectionView]", StringComparison.Ordinal)).ToList())
            {
                double scale = Math.Max(1.0, page.View(key).Scale);
                List<StraightDimensionSet> sets = page.Sets[key];
                foreach (PlanSet s in page.View(key).Sets)
                {
                    if (s.BarIds.Count == 0 || s.Up == null || s.Points.Count == 0 || s.Index >= sets.Count) continue;
                    string id = key + "|" + string.Join(",", s.BarIds.OrderBy(i => i));
                    if (!before.TryGetValue(id, out double was)) continue;
                    double now = LineAt(s, s.Distance);
                    if (Math.Abs(now - was) / scale <= 0.3) continue;
                    count++;
                    bool vertical = Math.Abs(s.Up[0]) >= 0.9;
                    double u = Math.Sign(vertical ? s.Up[0] : s.Up[1]);
                    double outward = (now - was) * u;
                    log?.Invoke(key + " chain " + s.Index + " bars " + string.Join(",", s.BarIds) + ": dimension line moved "
                        + (outward / scale).ToString("0.#", CultureInfo.InvariantCulture) + " mm outward; moving it back");
                    if (log == null) continue;
                    StraightDimensionSet set = sets[s.Index];
                    set.Distance = set.Distance - outward;
                    if (!set.Modify()) throw new InvalidOperationException("Tekla refused to move section chain " + s.Index + " back");
                }
            }
            if (log != null) log("dimension lines moved by the last step: " + count);
            return count;
        }

        /// <summary>
        /// Report only (R11): for every section-view bar chain, how many of its bars the cut line on the elevation
        /// crosses. Rev 2 W10-78 A-A has no chain for bars the cut seems to miss; this checks that on model data.
        /// </summary>
        private static void CutReport(Page page, string front, Action<string> log)
        {
            var cuts = new List<double[]>();
            DrawingObjectEnumerator en = page.ViewObjects[front].GetAllObjects();
            while (en.MoveNext())
                if (en.Current is SectionMark sm && sm.LeftPoint != null && sm.RightPoint != null)
                {
                    cuts.Add(new[] { sm.LeftPoint.X, sm.LeftPoint.Y, sm.RightPoint.X, sm.RightPoint.Y });
                    log("cut '" + (sm.Attributes.MarkName ?? "").Trim() + "' on " + front + " from " + PaperBox.F(sm.LeftPoint.X) + "," + PaperBox.F(sm.LeftPoint.Y)
                        + " to " + PaperBox.F(sm.RightPoint.X) + "," + PaperBox.F(sm.RightPoint.Y));
                }
            if (cuts.Count == 0) { log("cut check: no section mark on " + front); return; }
            PlanView fv = page.View(front);
            foreach (string key in page.ViewObjects.Keys.Where(k => k.EndsWith("[SectionView]", StringComparison.Ordinal)))
                foreach (PlanSet s in page.View(key).Sets.Where(x => x.BarIds.Count > 0))
                {
                    var parts = new List<string>();
                    foreach (int id in s.BarIds)
                    {
                        PlanBar bar = fv.Bars.FirstOrDefault(b => b.Id == id);
                        if (bar == null) { parts.Add(id + " not in the elevation"); continue; }
                        int crossed = bar.Shapes.Count(shape => cuts.Any(c => PlacingRun3Rules.CutCrosses(shape, c)));
                        List<double> xs = bar.Shapes.SelectMany(sh => sh).Select(pt => pt[0]).ToList();
                        parts.Add(bar.Position + " " + bar.Size + " crossed " + crossed + " of " + bar.Shapes.Count
                            + ", x " + PaperBox.F(xs.Min()) + ".." + PaperBox.F(xs.Max()));
                    }
                    log("cut check A-A chain " + s.Index + ": " + string.Join("; ", parts));
                }
        }

        // ---------- 2: side chains ----------

        /// <summary>
        /// Where the dimension line sits across the chain (view units). Tekla measures Distance from the outermost
        /// point in the up direction, not from the average point.
        /// </summary>
        private static double LineAt(PlanSet s, double distance)
        {
            bool vertical = Math.Abs(s.Up[0]) >= 0.9;
            double u = vertical ? s.Up[0] : s.Up[1];
            IEnumerable<double> across = s.Points.Select(p => vertical ? p[0] : p[1]);
            return u < 0 ? across.Min() - distance : across.Max() + distance;
        }

        /// <summary>
        /// Set index to the distance to add (view units): bar chains left of the wall closer than 30 mm. Only the left
        /// side, as in Rev 2 (callout column on the left, right chain stays close). Outline dimensions stay.
        /// </summary>
        private static Dictionary<int, double> SideShifts(Page page, string front, Action<string> log)
        {
            var result = new Dictionary<int, double>();
            PlanView v = page.View(front);
            double[] box = PlacingPlanRules.OutlineBox(v);
            if (box == null) throw new InvalidOperationException("outline dimensions missing on " + front);
            double scale = Math.Max(1.0, v.Scale);
            foreach (int side in new[] { -1 })
            {
                var offsets = new Dictionary<int, double>();
                foreach (PlanSet s in v.Sets)
                {
                    if (s.BarIds.Count == 0 || s.Up == null || s.Points.Count == 0 || Math.Abs(s.Up[0]) < 0.9 || Math.Sign(s.Up[0]) != side) continue;
                    double line = LineAt(s, s.Distance);
                    double off = side < 0 ? box[0] - line : line - box[1];
                    if (off > 0) offsets[s.Index] = off / scale;
                }
                double shift = PlacingRun3Rules.SideShift(offsets.Values);
                log?.Invoke((side < 0 ? "left" : "right") + " side chains " + offsets.Count + ", innermost "
                    + (offsets.Count > 0 ? PaperBox.F(offsets.Values.Min()) : "-") + " mm, push out " + PaperBox.F(shift) + " mm");
                if (shift < 0.5) continue;
                foreach (int i in offsets.Keys) result[i] = shift * scale;
            }
            return result;
        }

        // ---------- 3: callouts ----------

        private sealed class Callout
        {
            public Mark Mark;
            public CalloutItem Item;
            public double Scale;
        }

        /// <param name="pending">Side pushes not applied yet (dry run), view units by set index.</param>
        private static List<Callout> PlanCallouts(Page page, string front, Dictionary<int, double> pending, Action<string> log, List<string> reviews)
        {
            PlanView v = page.View(front);
            double scale = Math.Max(1.0, v.Scale);
            double[] ob = PlacingPlanRules.OutlineBox(v);
            var wall = new PaperBox(ob[0] / scale, ob[1] / scale, ob[2] / scale, ob[3] / scale);

            // Clear band on each side: up to the innermost bar chain there (after the side push in a real run).
            double top = DefaultTopBand, bottom = DefaultBottomBand, left = PlacingRun3Rules.SideFirstPaper, right = PlacingRun3Rules.SideFirstPaper;
            var obstacles = new List<double[]>();
            foreach (PlanSet s in v.Sets)
            {
                if (s.Up == null || s.Points.Count == 0) continue;
                bool vertical = Math.Abs(s.Up[0]) >= 0.9;
                double distance = s.Distance + (pending.TryGetValue(s.Index, out double push) ? push : 0.0);
                double line = LineAt(s, distance) / scale;
                double lo = (vertical ? s.Points.Min(p => p[1]) : s.Points.Min(p => p[0])) / scale;
                double hi = (vertical ? s.Points.Max(p => p[1]) : s.Points.Max(p => p[0])) / scale;
                obstacles.Add(vertical ? new[] { line - 3.0, line + 3.0, lo, hi } : new[] { lo, hi, line - 3.0, line + 3.0 });
                if (s.BarIds.Count == 0) continue; // outline dimensions are obstacles, not band limits
                // The mark tags print past the far end of a bar chain (labels sat on them in the 13:48 PDF).
                obstacles.Add(vertical ? new[] { line - 4.5, line + 4.5, hi, hi + TagAllowance } : new[] { hi, hi + TagAllowance, line - 4.5, line + 4.5 });
                if (vertical && line < wall.MinX) left = Math.Min(left, wall.MinX - line);
                else if (vertical && line > wall.MaxX) right = Math.Min(right, line - wall.MaxX);
                else if (!vertical && line > wall.MaxY) top = Math.Min(top, line - wall.MaxY);
                else if (!vertical && line < wall.MinY) bottom = Math.Min(bottom, wall.MinY - line);
            }
            double[] bands = { top, bottom, left, right };
            // Section marks and loose texts stay where they are.
            DrawingObjectEnumerator fixedObjects = page.ViewObjects[front].GetAllObjects();
            while (fixedObjects.MoveNext())
            {
                if (!(fixedObjects.Current is SectionMark || fixedObjects.Current is Text)) continue;
                if (fixedObjects.Current is SectionMark sm && sm.LeftPoint != null && sm.RightPoint != null)
                {
                    // Only the two symbol ends block labels: with a symbol at both ends (B5) the mark's box spans the
                    // whole wall and pushed the leaders to 91 mm (dry run 2026-12-03 16:56).
                    foreach (Point end in new[] { sm.LeftPoint, sm.RightPoint })
                        obstacles.Add(new[] { end.X / scale - 6.0, end.X / scale + 6.0, end.Y / scale - 10.0, end.Y / scale + 10.0 });
                    continue;
                }
                RectangleBoundingBox fb = null;
                try { fb = ((IAxisAlignedBoundingBox)fixedObjects.Current).GetAxisAlignedBoundingBox(); } catch { }
                if (fb != null && fb.MinPoint != null && fb.MaxPoint != null)
                {
                    obstacles.Add(new[] { fb.MinPoint.X / scale, fb.MaxPoint.X / scale, fb.MinPoint.Y / scale, fb.MaxPoint.Y / scale });
                    if (fixedObjects.Current is Text ft)
                        log("  fixed text '" + (ft.TextString ?? "").Replace('\n', '/') + "' " + PaperBox.F((fb.MaxPoint.X - fb.MinPoint.X) / scale) + " x "
                            + PaperBox.F((fb.MaxPoint.Y - fb.MinPoint.Y) / scale) + " mm at " + PaperBox.F(fb.MinPoint.X / scale) + "," + PaperBox.F(fb.MinPoint.Y / scale));
                }
            }
            // Bar segments in paper mm: labels may also sit inside the wall where they touch no bar (openings).
            var segments = new List<double[]>();
            foreach (PlanBar bar in v.Bars)
                foreach (double[][] shape in bar.Shapes)
                {
                    if (shape.Length == 1) segments.Add(new[] { shape[0][0] / scale, shape[0][1] / scale, shape[0][0] / scale, shape[0][1] / scale });
                    for (int k = 1; k < shape.Length; k++)
                        segments.Add(new[] { shape[k - 1][0] / scale, shape[k - 1][1] / scale, shape[k][0] / scale, shape[k][1] / scale });
                }
            log("callout bands (mm): above " + PaperBox.F(top) + ", below " + PaperBox.F(bottom) + ", left " + PaperBox.F(left) + ", right " + PaperBox.F(right));

            var callouts = new List<Callout>();
            foreach (Mark m in page.Marks[front])
            {
                if (!(m.Placing is LeaderLinePlacing leader) || leader.StartPoint == null) continue;
                PlanBar owner = null;
                DrawingObjectEnumerator related = m.GetRelatedObjects();
                while (related != null && related.MoveNext())
                    if (related.Current is ReinforcementBase rb)
                        owner = owner ?? v.Bars.FirstOrDefault(x => x.Id == rb.ModelIdentifier.ID) ?? new PlanBar { Id = rb.ModelIdentifier.ID };
                if (owner == null) continue;
                RectangleBoundingBox b = m.GetAxisAlignedBoundingBox();
                double w = Math.Max(4.0, (b.MaxPoint.X - b.MinPoint.X) / scale), h = Math.Max(2.0, (b.MaxPoint.Y - b.MinPoint.Y) / scale);
                // A two-line callout at 1.8 mm text is at most about 26 x 7 mm. With the frame on the first line only
                // (B7) Tekla may report a bigger box; a too-big box leaves few spots and long leaders (dry run 16:57).
                if (w > 26.0 || h > 7.0) log("  callout box " + PaperBox.F(w) + " x " + PaperBox.F(h) + " mm from Tekla, used " + PaperBox.F(Math.Min(w, 26.0)) + " x " + PaperBox.F(Math.Min(h, 7.0)));
                w = Math.Min(w, 26.0);
                h = Math.Min(h, 7.0);
                callouts.Add(new Callout
                {
                    Mark = m,
                    Scale = scale,
                    Item = new CalloutItem
                    {
                        Label = (owner.Position + " " + owner.Size).Trim() + " (id " + owner.Id + ")",
                        TipX = leader.StartPoint.X / scale,
                        TipY = leader.StartPoint.Y / scale,
                        Width = w + 1.0,
                        Height = h + 1.0
                    }
                });
            }
            if (callouts.Count == 0)
            {
                log("no callouts with leaders on " + front);
                return callouts;
            }
            List<CalloutItem> items = callouts.Select(c => c.Item).ToList();
            // Where the labels sit now (insertion point = label centre, as set by the last run).
            List<double[]> current = callouts.Select(c => new[] { c.Mark.InsertionPoint.X / scale, c.Mark.InsertionPoint.Y / scale }).ToList();
            CalloutLayoutResult now = CalloutLayout.Score(items, current, obstacles, PlacingRun3Rules.MaxLeader);
            // Spots near the current place too, so a small clash (a new symbol, a grown frame) is fixed by a nudge
            // instead of a new plan with long leaders (dry run 17:08: 2 clashes of 1-2 mm gave a 91 mm leader).
            var currentOf = new Dictionary<CalloutItem, double[]>();
            for (int i = 0; i < items.Count; i++) currentOf[items[i]] = current[i];
            CalloutLayoutResult fit = CalloutLayout.Arrange(items,
                c => PlacingRun3Rules.CalloutSpots(c, wall, bands, 2.0).Concat(PlacingRun3Rules.InsideSpots(c, wall, segments, 2.0))
                    .Concat(PlacingRun3Rules.NudgeSpots(currentOf[c], 6.0, 1.0).Where(p => PlacingRun3Rules.ClearOfBars(c, p, wall, segments))).ToList(),
                obstacles, PlacingRun3Rules.MaxLeader);
            for (int i = 0; i < items.Count; i++)
            {
                CalloutItem c = items[i];
                double[] box = { current[i][0] - c.Width / 2, current[i][0] + c.Width / 2, current[i][1] - c.Height / 2, current[i][1] + c.Height / 2 };
                RectangleBoundingBox mb = callouts[i].Mark.GetAxisAlignedBoundingBox();
                var hits = new List<string>();
                for (int k = 0; k < obstacles.Count; k++)
                {
                    double[] o = obstacles[k];
                    if (box[0] < o[1] && o[0] < box[1] && box[2] < o[3] && o[2] < box[3])
                        hits.Add("obstacle " + k + " x " + PaperBox.F(o[0]) + ".." + PaperBox.F(o[1]) + " y " + PaperBox.F(o[2]) + ".." + PaperBox.F(o[3]));
                }
                for (int k = 0; k < items.Count; k++)
                {
                    if (k == i) continue;
                    double[] q = { current[k][0] - items[k].Width / 2, current[k][0] + items[k].Width / 2, current[k][1] - items[k].Height / 2, current[k][1] + items[k].Height / 2 };
                    if (box[0] < q[1] && q[0] < box[1] && box[2] < q[3] && q[2] < box[3]) hits.Add("label " + items[k].Label);
                }
                log("  now " + c.Label + " insertion " + PaperBox.F(current[i][0]) + "," + PaperBox.F(current[i][1])
                    + " box centre " + PaperBox.F((mb.MinPoint.X + mb.MaxPoint.X) / 2 / scale) + "," + PaperBox.F((mb.MinPoint.Y + mb.MaxPoint.Y) / 2 / scale)
                    + (hits.Count == 0 ? "" : " overlaps " + string.Join("; ", hits)));
            }
            log("callouts now: overlaps=" + now.Overlaps + " crossings=" + now.LeaderCrossings + " throughLabels=" + now.LeadersThroughLabels
                + " longest=" + PaperBox.F(now.LongestLeader) + "mm over" + PaperBox.F(PlacingRun3Rules.MaxLeader) + "mm=" + now.LongLeaders);
            if (now.Overlaps == 0 && CalloutLayout.Rank(now) <= CalloutLayout.Rank(fit))
            {
                // Idempotent: a new plan that is no better must not undo an accepted placement.
                log("callouts: the new plan is no better than the current one, labels stay where they are");
                for (int i = 0; i < items.Count; i++)
                {
                    items[i].X = current[i][0];
                    items[i].Y = current[i][1];
                }
                fit = now;
            }
            foreach (CalloutItem c in items)
            {
                string side = c.Y - c.Height / 2 >= wall.MaxY ? "above" : c.Y + c.Height / 2 <= wall.MinY ? "below"
                    : c.X + c.Width / 2 <= wall.MinX ? "left" : c.X - c.Width / 2 >= wall.MaxX ? "right" : "inside";
                double nx = Math.Max(c.X - c.Width / 2, Math.Min(c.X + c.Width / 2, c.TipX)), ny = Math.Max(c.Y - c.Height / 2, Math.Min(c.Y + c.Height / 2, c.TipY));
                log("  callout " + c.Label + " " + PaperBox.F(c.Width) + "x" + PaperBox.F(c.Height) + ": " + side + ", leader " + PaperBox.F(Math.Sqrt((nx - c.TipX) * (nx - c.TipX) + (ny - c.TipY) * (ny - c.TipY))) + " mm");
            }
            log("callouts " + items.Count + ": overlaps=" + fit.Overlaps + " crossings=" + fit.LeaderCrossings + " throughLabels=" + fit.LeadersThroughLabels
                + " longest=" + PaperBox.F(fit.LongestLeader) + "mm over" + PaperBox.F(PlacingRun3Rules.MaxLeader) + "mm=" + fit.LongLeaders);
            if (fit.Overlaps > 0) throw new InvalidOperationException("callout labels would overlap (" + fit.Overlaps + ")");
            if (fit.LongLeaders > 0) reviews.Add(fit.LongLeaders + " callout leaders longer than " + PaperBox.F(PlacingRun3Rules.MaxLeader) + " mm");
            if (fit.LeaderCrossings > 0) reviews.Add(fit.LeaderCrossings + " callout leaders cross");
            return callouts;
        }

        // ---------- 4: captions ----------

        /// <summary>Removes a stand-alone "VIEW" word from view captions (Rev 2 prints none). Returns the views changed.</summary>
        private static List<string> DropViewWord(Page page, bool dry, Action<string> log)
        {
            var changed = new List<string>();
            foreach (KeyValuePair<string, View> kv in page.ViewObjects)
            {
                View.ViewAttributes attributes = kv.Value.Attributes;
                View.ViewMarkTagAttributes tag = attributes.TagsAttributes.TagA1;
                List<object> parts = Parts(tag.TagContent);
                if (!parts.OfType<TextElement>().Any(IsViewWord)) continue;
                changed.Add(kv.Key);
                log("caption on " + kv.Key + ": drop 'VIEW'");
                if (dry) continue;
                var content = new ContainerElement();
                foreach (object p in parts)
                {
                    if (p is TextElement t && IsViewWord(t)) continue;
                    if (p is ElementBase e) content.Add(e);
                }
                tag.TagContent = content;
                attributes.TagsAttributes.TagA1 = tag;
                kv.Value.Attributes = attributes;
                if (!kv.Value.Modify()) throw new InvalidOperationException("Tekla refused the caption on " + kv.Key);
            }
            return changed;
        }

        private static bool IsViewWord(TextElement t) => string.Equals((t.Value ?? "").Trim(), "VIEW", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Cut views (B6): Rev 2 prints "A - A" and "END 2" without the scale line. Clears the caption tag that holds
        /// only the SCALE property. The elevation keeps its scale. Returns the views changed (or to change).
        /// </summary>
        private static List<string> DropScale(Page page, string front, bool dry, Action<string> log)
        {
            var changed = new List<string>();
            foreach (KeyValuePair<string, View> kv in page.ViewObjects.Where(k => k.Key != front))
            {
                View.ViewAttributes attributes = kv.Value.Attributes;
                View.ViewMarkTagAttributes tag = attributes.TagsAttributes.TagA2;
                List<object> parts = Parts(tag.TagContent);
                if (parts.Count == 0 || !parts.All(p => p is PropertyElement pe && string.Equals(pe.Name, "SCALE", StringComparison.OrdinalIgnoreCase))) continue;
                changed.Add(kv.Key);
                log?.Invoke("caption on " + kv.Key + ": drop the scale");
                if (dry) continue;
                tag.TagContent = new ContainerElement();
                attributes.TagsAttributes.TagA2 = tag;
                kv.Value.Attributes = attributes;
                if (!kv.Value.Modify()) throw new InvalidOperationException("Tekla refused the caption scale on " + kv.Key);
            }
            return changed;
        }

        /// <summary>
        /// B5: a section mark with a symbol at one end only gets the same symbol at the other end (Rev 2 shows "A"
        /// at both ends of the cut). Returns how many need it.
        /// </summary>
        private static int BothEndSymbols(Page page, string front, bool dry, Action<string> log)
        {
            int count = 0;
            DrawingObjectEnumerator en = page.ViewObjects[front].GetAllObjects();
            while (en.MoveNext())
            {
                if (!(en.Current is SectionMark sm)) continue;
                SectionMarkBase.SectionMarkAttributes a = sm.Attributes;
                bool leftNone = a.LeftSymbol.Shape.ToString() == "None", rightNone = a.RightSymbol.Shape.ToString() == "None";
                if (leftNone == rightNone) continue;
                count++;
                log?.Invoke("section mark '" + (a.MarkName ?? "").Trim() + "': symbol at one end only, copy it to the other end");
                if (dry) continue;
                if (leftNone) { a.LeftSymbol.Shape = a.RightSymbol.Shape; a.LeftSymbol.Size = a.RightSymbol.Size; }
                else { a.RightSymbol.Shape = a.LeftSymbol.Shape; a.RightSymbol.Size = a.LeftSymbol.Size; }
                sm.Attributes = a;
                if (!sm.Modify()) throw new InvalidOperationException("Tekla refused the section symbol on '" + a.MarkName + "'");
            }
            return count;
        }

        /// <summary>B7: true for a run 2 callout (two lines) whose frame goes round the whole label.</summary>
        private static bool NeedsFirstLineFrame(Mark m)
        {
            Mark.MarkAttributes a = m.Attributes;
            List<object> parts = Parts(a.Content);
            return a.Frame != null && a.Frame.Type != FrameTypes.None && parts.Count > 1 && !(parts[0] is ContainerElement)
                && parts.Skip(1).Any(p => p is NewLineElement);
        }

        /// <summary>
        /// B7: Rev 2 frames only the first line of a callout ("10M - 1430"), the second line ("T. & B.", "x 2") stays
        /// outside. Moves the frame from the whole mark onto a container holding the first line.
        /// </summary>
        private static void FrameFirstLine(Mark m)
        {
            if (!NeedsFirstLineFrame(m)) return;
            Mark.MarkAttributes a = m.Attributes;
            List<object> parts = Parts(a.Content);
            int nl = parts.FindIndex(p => p is NewLineElement);
            var first = new ContainerElement();
            foreach (object p in parts.Take(nl)) first.Add((ElementBase)p);
            first.Frame = new Frame(a.Frame.Type, a.Frame.Color);
            var content = new ContainerElement();
            content.Add(first);
            foreach (object p in parts.Skip(nl)) content.Add((ElementBase)p);
            a.Content = content;
            a.Frame = new Frame(FrameTypes.None, a.Frame.Color);
            m.Attributes = a;
        }

        // ---------- 5: view layout ----------

        private static List<ViewMove> LayoutViews(Page page, string front, SheetFrame frame, double pendingLeft, Action<string> log)
        {
            var boxes = page.ViewObjects.ToDictionary(kv => kv.Key, kv => ViewBox(kv.Value, page.View(kv.Key), log));
            if (pendingLeft > 0)
            {
                boxes[front] = new PaperBox(boxes[front].MinX - pendingLeft, boxes[front].MaxX, boxes[front].MinY, boxes[front].MaxY);
                log("view " + front + " widened " + PaperBox.F(pendingLeft) + " mm on the left for the side push (dry run)");
            }
            foreach (KeyValuePair<string, PaperBox> b in boxes) log("view " + b.Key + " with annotations: " + b.Value);
            string section = boxes.Keys.FirstOrDefault(k => k.EndsWith("[SectionView]", StringComparison.Ordinal));
            var others = boxes.Where(kv => kv.Key != front && kv.Key != section).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            var problems = new List<string>();
            List<ViewMove> moves = PlacingRun3Rules.LayoutViews(front, boxes[front], section, section == null ? null : boxes[section], others, frame, problems);
            foreach (ViewMove m in moves)
                log("move " + m.View + " by " + PaperBox.F(m.Dx) + ", " + PaperBox.F(m.Dy) + " mm to " + m.After);
            if (problems.Count > 0) throw new InvalidOperationException("the views do not fit: " + string.Join("; ", problems));
            return moves;
        }

        private static void CheckLayout(Page page, SheetFrame frame, Action<string> log)
        {
            var boxes = page.ViewObjects.Select(kv => new KeyValuePair<string, PaperBox>(kv.Key, ViewBox(kv.Value, page.View(kv.Key)))).ToList();
            List<string> problems = PlacingRun3Rules.Clashes(boxes, frame);
            log("check layout: " + (problems.Count == 0 ? "ok" : string.Join("; ", problems)));
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        }

        /// <summary>
        /// The view frame plus everything drawn in it (marks, texts, chains with their tags) and the caption under it,
        /// in sheet mm. Fails if the bars do not land inside the view frame: then the view-to-sheet mapping is wrong.
        /// </summary>
        private static PaperBox ViewBox(View view, PlanView pv, Action<string> log = null)
        {
            RectangleBoundingBox vb = view.GetAxisAlignedBoundingBox();
            var frameBox = new PaperBox(vb.MinPoint.X, vb.MaxPoint.X, vb.MinPoint.Y, vb.MaxPoint.Y);
            // Tekla's view frame is 15-20 mm larger than what prints (W10-78 dry run 2026-12-02), so the box is built
            // from the printed content only; the frame just checks the mapping. It starts from the bars.
            PaperBox box = null;
            // Which object sets each edge, for the report: [minX, maxX, minY, maxY].
            var why = new[] { "bars", "bars", "bars", "bars" };
            void Add(PaperBox b, string what)
            {
                if (box == null) { box = b; return; }
                if (b.MinX < box.MinX) why[0] = what;
                if (b.MaxX > box.MaxX) why[1] = what;
                if (b.MinY < box.MinY) why[2] = what;
                if (b.MaxY > box.MaxY) why[3] = what;
                box = box.Union(b);
            }
            double scale = Math.Max(1.0, view.Attributes.Scale);
            Point o = view.Origin;
            PaperBox Local(double x0, double x1, double y0, double y1) => new PaperBox(o.X + x0 / scale, o.X + x1 / scale, o.Y + y0 / scale, o.Y + y1 / scale);

            if (pv.Bars.Count > 0)
            {
                var pts = pv.Bars.SelectMany(b => b.Shapes).SelectMany(s => s).ToList();
                PaperBox bars = Local(pts.Min(p => p[0]), pts.Max(p => p[0]), pts.Min(p => p[1]), pts.Max(p => p[1]));
                PaperBox loose = frameBox;
                Add(bars, "bars");
                if (bars.MinX < loose.MinX - 2 || bars.MaxX > loose.MaxX + 2 || bars.MinY < loose.MinY - 2 || bars.MaxY > loose.MaxY + 2)
                    throw new InvalidOperationException("bars of " + pv.Name + " map to " + bars + " outside the view frame " + loose + "; layout stopped");
            }

            DrawingObjectEnumerator en = view.GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is StraightDimensionSet || en.Current is StraightDimension) continue;
                if (!(en.Current is IAxisAlignedBoundingBox has)) continue;
                RectangleBoundingBox ob = null;
                try { ob = has.GetAxisAlignedBoundingBox(); } catch { }
                if (ob == null || ob.MinPoint == null || ob.MaxPoint == null) continue;
                Add(Local(ob.MinPoint.X, ob.MaxPoint.X, ob.MinPoint.Y, ob.MaxPoint.Y), en.Current.GetType().Name);
            }
            foreach (PlanSet s in pv.Sets)
            {
                if (s.Up == null || s.Points.Count == 0) continue;
                bool vertical = Math.Abs(s.Up[0]) >= 0.9;
                double tag = (s.BarIds.Count > 0 ? TagAllowance : 3.0) * scale, text = 3.5 * scale;
                if (vertical)
                {
                    double line = LineAt(s, s.Distance);
                    Add(Local(line - text, line + text, s.Points.Min(p => p[1]), s.Points.Max(p => p[1]) + tag), "chain " + s.Index);
                }
                else
                {
                    double line = LineAt(s, s.Distance);
                    Add(Local(s.Points.Min(p => p[0]), s.Points.Max(p => p[0]) + tag, line - text, line + text), "chain " + s.Index);
                }
            }
            if (box == null) box = frameBox;
            log?.Invoke("view " + pv.Name + " [" + pv.Type + "] frame " + frameBox + ", printed " + box
                + "; edges set by left=" + why[0] + " right=" + why[1] + " bottom=" + why[2] + " top=" + why[3]);
            return new PaperBox(box.MinX, box.MaxX, box.MinY - PlacingRun3Rules.CaptionMm, box.MaxY);
        }

        // ---------- 6: general notes ----------

        private static string[] NotesRows(TSModel.Model model, Drawing drawing, Action<string> log)
        {
            TSModel.Part part = null;
            TSModel.ModelObject owner = null;
            if (drawing is CastUnitDrawing cu) owner = model.SelectModelObject(cu.CastUnitIdentifier);
            else if (drawing is AssemblyDrawing ad) owner = model.SelectModelObject(ad.AssemblyIdentifier);
            if (owner is TSModel.Assembly asm) part = asm.GetMainPart() as TSModel.Part;
            if (part == null) throw new InvalidOperationException("the wall's main part was not found for the notes");
            CivilPieceNotes n = CivilDrawingSupport.ReadNotes(part);
            string day28 = n == null ? "" : PrecastDimensionPostProcessor.PsiOrBlank(n.Strength28DayMPa, n.Material);
            string strip = CivilDrawingSupport.FirstNonEmpty(UdaAny(part, "ST_STRIPPING"),
                n == null ? "" : PrecastDimensionPostProcessor.PsiOrBlank(n.StrippingStrength, null));
            // Project default when the model has none (Rev 2 W10-47 and W10-78 both print it; decision of 2026-12-02).
            string air = CivilDrawingSupport.FirstNonEmpty((n?.AirEntrainment ?? "").Trim(), DefaultAir);
            // Cast unit weight (wall + hardware): 8305 kg = 18309 lb on W10-78, Rev 2 prints 18305 (decision of 2026-12-02).
            double castKg = 0;
            owner.GetReportProperty("WEIGHT", ref castKg);
            string weight = castKg > 0 ? (castKg * 2.20462).ToString("0", CultureInfo.InvariantCulture) : "";
            string cover = UdaAny(part, "ST_COVER").Trim().Length > 0 ? UdaAny(part, "ST_COVER").Trim() : n != null && n.MinCoverMm.HasValue && n.MinCoverMm.Value > 0 ? n.MinCoverMm.Value.ToString("0", CultureInfo.InvariantCulture) + " mm" : "25 mm";
            // The firm's user properties (W10-78 probe 2026-12-02): ST_STRIPPING 3500, ST_CONCCLASS F2, ST_COVER "25 mm".
            string cls = CivilDrawingSupport.FirstNonEmpty(UdaAny(part, "ST_CONCCLASS"), CivilDrawingSupport.Uda(part, "EXPOSURE_CLASS"));
            // Volume stays blank: the model gives 4.8 yd3 for the cast unit, Rev 2 prints 4.53.
            log("notes from the model: 28 day '" + day28 + "', stripping '" + strip + "', weight '" + weight + "', air '" + air + "', cover '" + cover + "', class '" + cls
                + "'; volume m3 " + (n?.VolumeM3?.ToString("0.###", CultureInfo.InvariantCulture) ?? "?") + " not printed");
            return new[] { day28, strip, weight, air, cover, cls, "" };
        }

        /// <summary>A user property as text, whether Tekla stores it as text, a whole number or a decimal.</summary>
        private static string UdaAny(TSModel.ModelObject mo, string name)
        {
            string s = "";
            if (mo.GetUserProperty(name, ref s) && !string.IsNullOrWhiteSpace(s)) return s.Trim();
            int i = 0;
            if (mo.GetUserProperty(name, ref i) && i != 0) return i.ToString(CultureInfo.InvariantCulture);
            double d = 0;
            if (mo.GetUserProperty(name, ref d) && d != 0) return d.ToString("0.###", CultureInfo.InvariantCulture);
            return "";
        }

        private static readonly string[] NoteLabels =
        {
            "1) 28 DAY (PSI)", "2) STRIPPING (PSI)", "3) WEIGHT (LBS)", "4) AIR ENTRAINMENT", "5) MIN. COVER", "6) CLASS", "7) CONC. VOLUME (yd³)"
        };

        private static void PlaceNotes(Drawing drawing, ContainerView sheet, SheetFrame frame, string[] values, Action<string> log)
        {
            foreach (Text old in NotesTexts(sheet))
            {
                if (!old.Delete()) throw new InvalidOperationException("Tekla refused to remove the old notes");
                log("old notes text removed");
            }
            string labels = "GENERAL NOTES\n" + string.Join("\n", NoteLabels);
            string numbers = " \n" + string.Join("\n", values.Select(v => v.Length > 0 ? v : " "));
            Text l = NewNotesText(sheet, labels, TextAlignment.Left);
            Text r = NewNotesText(sheet, numbers, TextAlignment.Right);
            if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the notes");

            RectangleBoundingBox lb = l.GetAxisAlignedBoundingBox(), rb = r.GetAxisAlignedBoundingBox();
            double bottom = frame.TitleTop + 3.0;
            Move(l, frame.ColumnLeft + 1.5 - lb.MinPoint.X, bottom - lb.MinPoint.Y);
            Move(r, frame.Right - 1.5 - rb.MaxPoint.X, bottom - rb.MinPoint.Y);
            if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the notes position");
            log("GENERAL NOTES placed in the column above the title block");
        }

        private static Text NewNotesText(ContainerView sheet, string s, TextAlignment align)
        {
            var t = new Text(sheet, new Point(sheet.Width - 60.0, 90.0, 0.0), s);
            t.Attributes.Frame.Type = FrameTypes.None;
            t.Attributes.Font.Name = "Arial";
            t.Attributes.Font.Height = NotesFont;
            t.Attributes.Alignment = align;
            if (!t.Insert()) throw new InvalidOperationException("Tekla did not insert the notes");
            return t;
        }

        private static void Move(Text t, double dx, double dy)
        {
            t.InsertionPoint = new Point(t.InsertionPoint.X + dx, t.InsertionPoint.Y + dy, 0.0);
            if (!t.Modify()) throw new InvalidOperationException("Tekla refused to move the notes");
        }

        /// <summary>Texts this run puts on the sheet: the "GENERAL NOTES" block and its 8-line value column.</summary>
        private static List<Text> NotesTexts(ContainerView sheet)
        {
            var list = new List<Text>();
            DrawingObjectEnumerator en = sheet.GetAllObjects();
            while (en.MoveNext())
            {
                if (!(en.Current is Text t)) continue;
                ViewBase owner = null;
                try { owner = t.GetView(); } catch { }
                if (owner is View) continue;
                string s = (t.TextString ?? "").Replace("\r\n", "\n");
                if (s.TrimStart().StartsWith("GENERAL NOTES", StringComparison.OrdinalIgnoreCase)
                    || (s.StartsWith(" \n", StringComparison.Ordinal) && s.Split('\n').Length == NoteLabels.Length + 1))
                    list.Add(t);
            }
            return list;
        }

        // ---------- checks ----------

        private static void CheckAll(TSModel.Model model, Drawing drawing, Page page, SheetFrame frame, int keep, int leave, int tagSets,
            List<string> captions, Action<string> log, string when)
        {
            var problems = new List<string>();
            List<PlanAction> plan = PlacingPlanRules.Build(page.Views);
            int k = plan.Count(a => a.Action == PlacingPlanRules.Keep), l = plan.Count(a => a.Action == PlacingPlanRules.Leave);
            if (k != keep) problems.Add("kept items " + k + ", expected " + keep);
            if (l != leave) problems.Add("outline dimensions " + l + ", expected " + leave);
            if (plan.Any(a => a.Action.StartsWith("ADD", StringComparison.Ordinal)) || PlacingPlanRules.Run1Deletes(plan).Count > 0)
                problems.Add("the plan changed: items to add or delete appeared");
            try { CheckTags(page, page.Front(), tagSets, log); } catch (Exception ex) { problems.Add(ex.Message); }
            int startTags = FlipSectionTags(page, true, null);
            if (startTags > 0) problems.Add(startTags + " section chains have their tags at the start end");
            var boxes = page.ViewObjects.Select(kv => new KeyValuePair<string, PaperBox>(kv.Key, ViewBox(kv.Value, page.View(kv.Key)))).ToList();
            problems.AddRange(PlacingRun3Rules.Clashes(boxes, frame));
            foreach (string c in captions)
                if (page.ViewObjects.TryGetValue(c, out View v) && Parts(v.Attributes.TagsAttributes.TagA1.TagContent).OfType<TextElement>().Any(IsViewWord))
                    problems.Add("caption on " + c + " still says VIEW");
            List<string> scaled = DropScale(page, page.Front(), true, null);
            if (scaled.Count > 0) problems.Add("cut-view captions still show the scale: " + string.Join(", ", scaled));
            int offPitch = RepackCutChains(page, page.Front(), true, null);
            if (offPitch > 0) problems.Add(offPitch + " cut-view chains off the even pitch");
            int notTwo = CombineTwo(page, true, null);
            if (notTwo > 0) problems.Add(notTwo + " bar chains still group only three or more equal spaces");
            int oneEnd = BothEndSymbols(page, page.Front(), true, null);
            if (oneEnd > 0) problems.Add(oneEnd + " section marks with a symbol at one end only");
            int wholeFrames = page.Marks[page.Front()].Count(m => NeedsFirstLineFrame(m));
            if (wholeFrames > 0) problems.Add(wholeFrames + " callouts still framed round the whole label");
            List<Text> notes = NotesTexts(drawing.GetSheet());
            if (notes.Count != 2) problems.Add("notes texts " + notes.Count + ", expected 2");
            foreach (Text t in notes)
            {
                RectangleBoundingBox b = t.GetAxisAlignedBoundingBox();
                var nb = new PaperBox(b.MinPoint.X, b.MaxPoint.X, b.MinPoint.Y, b.MaxPoint.Y);
                if (nb.MinX < frame.ColumnLeft || nb.MaxX > frame.Right || nb.MinY < frame.TitleTop)
                    problems.Add("notes outside the column (" + nb + ")");
                foreach (KeyValuePair<string, PaperBox> vb in boxes)
                    if (nb.Overlaps(vb.Value, 0)) problems.Add("notes overlap " + vb.Key);
            }
            log("check " + when + ": " + (problems.Count == 0 ? "ok (" + k + " kept, " + l + " outline)" : string.Join("; ", problems)));
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        }

        /// <summary>Arial 1.8 mm red, as in the firm's rebar mark settings.</summary>
        private static FontAttributes MarkFont()
        {
            var font = new FontAttributes();
            font.Name = "Arial";
            font.Height = 1.8;
            font.Color = DrawingColors.Red;
            return font;
        }
    }
}
