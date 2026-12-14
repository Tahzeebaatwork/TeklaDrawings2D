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
        // Rev 2 prints the notes at about 2.5 mm in its 58.7 mm column (the same column as ours, in sheet mm).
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

                // 2b: jamb chain out of the wall (after the side push, so it lands past the pushed chains)
                Dictionary<int, double> jambs = JambChains(page, front, dry ? shifts : null, Log);
                if (!dry && jambs.Count > 0)
                {
                    foreach (KeyValuePair<int, double> j in jambs)
                    {
                        StraightDimensionSet set = page.Sets[front][j.Key];
                        set.Distance = set.Distance + j.Value;
                        if (!set.Modify()) throw new InvalidOperationException("Tekla refused to move jamb chain " + j.Key);
                    }
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the jamb chain step");
                    page = Page.Read(model, drawing);
                    if (JambChains(page, front, null, null).Count > 0) throw new InvalidOperationException("the jamb chain is still inside the wall");
                    Log("check jamb chains: ok");
                }

                // 2b': outline dimensions outside the bar chains (after the jamb move, so they land past it)
                var pendingBars = new Dictionary<int, double>();
                if (dry)
                {
                    foreach (KeyValuePair<int, double> kv in shifts) pendingBars[kv.Key] = kv.Value;
                    foreach (KeyValuePair<int, double> kv in jambs) pendingBars[kv.Key] = (pendingBars.TryGetValue(kv.Key, out double had) ? had : 0.0) + kv.Value;
                }
                Dictionary<int, double> outlineMoves = OutlineShifts(page, front, dry ? pendingBars : null, Log);
                if (!dry && outlineMoves.Count > 0)
                {
                    foreach (KeyValuePair<int, double> o in outlineMoves)
                    {
                        StraightDimensionSet set = page.Sets[front][o.Key];
                        set.Distance = set.Distance + o.Value;
                        if (!set.Modify()) throw new InvalidOperationException("Tekla refused to move outline chain " + o.Key);
                    }
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the outline chain step");
                    page = Page.Read(model, drawing);
                    if (OutlineShifts(page, front, null, null).Count > 0) throw new InvalidOperationException("outline chains are still inside the bar chains");
                    Log("check outline chains: ok");
                }

                // 2c: END view count tags "N x". A tag change can move dimension lines (A-A flip, 2026-12-03): put them back.
                Dictionary<string, double> linesBeforeEndTags = SectionLines(page, true);
                int endTags = EndViewTags(page, front, dry, Log);
                if (!dry && endTags > 0)
                {
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the END view tag step");
                    page = Page.Read(model, drawing);
                    if (EndViewTags(page, front, true, null) > 0) throw new InvalidOperationException("END view tags did not take 'N x'");
                    for (int pass = 1; RestoreSectionLines(page, linesBeforeEndTags, Log, true) > 0; pass++)
                    {
                        if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the END view line step");
                        page = Page.Read(model, drawing);
                        if (pass >= 3 && RestoreSectionLines(page, linesBeforeEndTags, null, true) > 0)
                            throw new InvalidOperationException("dimension lines did not go back after the END view tag step");
                        if (pass >= 3) break;
                    }
                    Log("check END view tags and lines: ok");
                }

                // 2d: "T. & B." on bent-bar callouts with one bar on each face
                int tb = TopAndBottomCallouts(page, front, dry, Log);
                if (!dry && tb > 0)
                {
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the T. & B. step");
                    page = Page.Read(model, drawing);
                    if (TopAndBottomCallouts(page, front, true, null) > 0) throw new InvalidOperationException("callouts did not take T. & B.");
                    Log("check T. & B. callouts: ok");
                }

                // 2e: face names (before the callouts, which then keep clear of them)
                var plannedFaces = new List<double[]>();
                int faces = FaceLabels(model, drawing, page, front, dry, Log, plannedFaces);
                if (!dry && faces > 0)
                {
                    page = Page.Read(model, drawing);
                    if (FaceLabels(model, drawing, page, front, true, null) > 0) throw new InvalidOperationException("face names are not all in place");
                    Log("check face names: ok");
                }

                // 2f: text heights (before the callouts, whose boxes grow with the text). A tag change can move
                // dimension lines (2026-12-03): measure all views before and put the lines back.
                Dictionary<string, double> linesBeforeText = SectionLines(page, true);
                int texts = TextSizes(page, front, dry, Log);
                if (!dry && texts > 0)
                {
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the text height step");
                    page = Page.Read(model, drawing);
                    if (TextSizes(page, front, true, null) > 0) throw new InvalidOperationException("text heights did not take");
                    for (int pass = 1; RestoreSectionLines(page, linesBeforeText, Log, true) > 0; pass++)
                    {
                        if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the line step after the text heights");
                        page = Page.Read(model, drawing);
                        if (pass >= 3 && RestoreSectionLines(page, linesBeforeText, null, true) > 0)
                            throw new InvalidOperationException("dimension lines did not go back after the text height step");
                        if (pass >= 3) break;
                    }
                    Log("check text heights and lines: ok");
                }

                // 2g: bars behind other bars drawn dashed in the cut views (Rev 2 END 2 / A-A print about 2.7x our dashed
                // lines; hidden report 2026-12-08: HideLinesHiddenByReinforcement=True on every bar). Elevation untouched.
                Dictionary<string, double> linesBeforeHidden = SectionLines(page, true);
                int hidden = HiddenBars(page, front, dry, Log);
                if (!dry && hidden > 0)
                {
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the hidden line step");
                    page = Page.Read(model, drawing);
                    if (HiddenBars(page, front, true, null) > 0) throw new InvalidOperationException("hidden bar lines did not take");
                    for (int pass = 1; RestoreSectionLines(page, linesBeforeHidden, Log, true) > 0; pass++)
                    {
                        if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the line step after the hidden line step");
                        page = Page.Read(model, drawing);
                        if (pass >= 3 && RestoreSectionLines(page, linesBeforeHidden, null, true) > 0)
                            throw new InvalidOperationException("dimension lines did not go back after the hidden line step");
                        if (pass >= 3) break;
                    }
                    Log("check hidden bar lines and dimension lines: ok");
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
                // Dry run: the callouts must also see the jamb moves and the face names still to place (the 2026-12-07
                // dry run passed with 0 overlaps, the real run then failed on both).
                var pendingSets = new Dictionary<int, double>();
                if (dry)
                {
                    foreach (KeyValuePair<int, double> kv in shifts) pendingSets[kv.Key] = kv.Value;
                    foreach (KeyValuePair<int, double> kv in jambs) pendingSets[kv.Key] = (pendingSets.TryGetValue(kv.Key, out double had) ? had : 0.0) + kv.Value;
                    foreach (KeyValuePair<int, double> kv in outlineMoves) pendingSets[kv.Key] = (pendingSets.TryGetValue(kv.Key, out double had2) ? had2 : 0.0) + kv.Value;
                }
                double textScale = dry && texts > 0 ? TextRules.AnnotationMm / TextRules.OldAnnotationMm : 1.0;
                List<Callout> callouts = PlanCallouts(page, front, pendingSets, Log, reviews, dry ? plannedFaces : null, textScale);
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
                // Dry run: a jamb chain going left lands past the outermost left chain (2b, not applied yet).
                if (dry && jambs.Keys.Any(i => page.View(front).Sets.First(x => x.Index == i).Up[0] < 0)) pendingLeft += TagRules.JambChainGap;
                // Dry run: a left outline dimension goes past the outermost left bar chain (2b').
                if (dry && outlineMoves.Keys.Any(i => { PlanSet o = page.View(front).Sets.First(x => x.Index == i); return Math.Abs(o.Up[0]) >= 0.9 && o.Up[0] < 0; }))
                    pendingLeft += TagRules.OutlineGap;
                // Dry run: a right outline dimension goes past the outermost right bar chain (2b').
                double pendingRight = dry && outlineMoves.Keys.Any(i => { PlanSet o = page.View(front).Sets.First(x => x.Index == i); return Math.Abs(o.Up[0]) >= 0.9 && o.Up[0] > 0; })
                    ? TagRules.OutlineGap : 0.0;
                List<ViewMove> moves = LayoutViews(page, front, frame, pendingLeft, pendingRight, Log);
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
                if (dry)
                {
                    NotesTable planned = NotesTable.At(frame, NoteLabels.Length);
                    Log("notes table will go to " + planned.Outer + " (" + NotesObjects(sheet, frame).Count + " old notes objects to replace)");
                }
                else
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

        // ---------- tag test (never saves) ----------

        /// <summary>
        /// --placing-tag-test --mark X [--keep-open]: never saves. (1) For every dimension set on the page: how many bars
        /// Tekla links it to (GetRelatedObjects) and what its six tags hold (text or property elements). (2) On every
        /// bar chain, a lower-tag count written as text ("5 x", "x , 4 x") becomes a live rebar-mark Number property
        /// with the same text around it; commit, read back. Tag values read back empty even when they print, so the
        /// page can be left open (--keep-open) to look at, then closed with Don't Save.
        /// </summary>
        public static int TagTest(TSModel.Model model, string mark, string outputDir, bool keepOpen)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line) { Console.WriteLine(Tag + " " + line); log.AppendLine(line); }
            Log("TAG TEST on " + drawing.Mark + " (never saves" + (keepOpen ? ", left open" : "") + ") at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            bool opened = false, pass = false;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                Page page = Page.Read(model, drawing);

                // 1. Bar links and tag contents.
                int unlinkedBarChains = 0;
                foreach (string key in page.ViewObjects.Keys)
                {
                    List<StraightDimensionSet> sets = page.Sets[key];
                    int linked = 0, outline = 0;
                    for (int i = 0; i < sets.Count; i++)
                    {
                        var ids = new List<int>();
                        DrawingObjectEnumerator rel = sets[i].GetRelatedObjects();
                        while (rel != null && rel.MoveNext())
                            if (rel.Current is ReinforcementBase rb) ids.Add(rb.ModelIdentifier.ID);
                        ids = ids.Distinct().ToList();
                        StraightDimensionSet.StraightDimensionSetAttributes a = sets[i].Attributes;
                        string tags = "RU " + Describe(a.RightUpperTag) + " | RM " + Describe(a.RightMiddleTag) + " | RL " + Describe(a.RightLowerTag)
                            + " | LU " + Describe(a.LeftUpperTag) + " | LM " + Describe(a.LeftMiddleTag) + " | LL " + Describe(a.LeftLowerTag);
                        PlanSet ps = page.View(key).Sets.FirstOrDefault(x => x.Index == i);
                        bool barChain = ps != null && ps.BarIds.Count > 0;
                        if (ids.Count > 0) linked++;
                        else if (barChain) unlinkedBarChains++;
                        else outline++;
                        Log(key + " set " + i + ": bars linked " + ids.Count + (ids.Count > 0 ? " (" + string.Join(",", ids) + ")" : barChain ? " NOT LINKED (plan says bars " + string.Join(",", ps.BarIds) + ")" : " (outline)") + "; " + tags);
                    }
                    Log(key + ": " + sets.Count + " sets, " + linked + " linked to bars, " + outline + " outline");
                }
                Log("bar chains not linked to their bars: " + unlinkedBarChains);

                // 2. Count text to a live Number property.
                int changed = 0;
                foreach (string key in page.ViewObjects.Keys)
                {
                    List<StraightDimensionSet> sets = page.Sets[key];
                    foreach (PlanSet ps in page.View(key).Sets.Where(x => x.BarIds.Count > 0 && x.Index < sets.Count))
                    {
                        StraightDimensionSet set = sets[ps.Index];
                        StraightDimensionSet.StraightDimensionSetAttributes a = set.Attributes;
                        bool any = false;
                        ContainerElement Live(ContainerElement c)
                        {
                            List<object> parts = Parts(c);
                            if (!parts.Any(o => o is TextElement t && TagRules.CountText(t.Value) != null)) return c;
                            var result = new ContainerElement();
                            foreach (object o in parts)
                            {
                                if (o is TextElement t && TagRules.CountText(t.Value) is string[] cut)
                                {
                                    if (cut[0].Length > 0) result.Add(new TextElement(cut[0], t.Font));
                                    result.Add(new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Number()));
                                    result.Add(new TextElement(cut[1], t.Font));
                                    any = true;
                                }
                                else if (o is ElementBase e) result.Add(e);
                            }
                            return result;
                        }
                        a.RightLowerTag = Live(a.RightLowerTag);
                        a.LeftLowerTag = Live(a.LeftLowerTag);
                        a.RightUpperTag = Live(a.RightUpperTag);
                        a.LeftUpperTag = Live(a.LeftUpperTag);
                        if (!any) continue;
                        set.Attributes = a;
                        if (!set.Modify()) throw new InvalidOperationException("Tekla refused the live count on set " + ps.Index + " of " + key);
                        changed++;
                    }
                }
                if (changed > 0 && !drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the live counts");
                Log("count tags changed to a live Number property: " + changed + " (test only)");
                Page after = Page.Read(model, drawing);
                foreach (string key in after.ViewObjects.Keys)
                {
                    List<StraightDimensionSet> sets = after.Sets[key];
                    for (int i = 0; i < sets.Count; i++)
                    {
                        StraightDimensionSet.StraightDimensionSetAttributes a = sets[i].Attributes;
                        if (!Parts(a.RightLowerTag).Concat(Parts(a.LeftLowerTag)).Concat(Parts(a.RightUpperTag)).Concat(Parts(a.LeftUpperTag)).OfType<PropertyElement>().Any()) continue;
                        Log("after: " + key + " set " + i + ": RU " + Describe(a.RightUpperTag) + " | RL " + Describe(a.RightLowerTag) + " | LU " + Describe(a.LeftUpperTag) + " | LL " + Describe(a.LeftLowerTag));
                    }
                }
                pass = true;
            }
            catch (Exception ex) { Log("FAIL " + ex.Message); }
            finally
            {
                if (opened && keepOpen)
                    Log("LEFT OPEN, NOT SAVED: look at the chain tags (counts should still print, e.g. 5 x), then close the page in Tekla and choose Don't Save");
                else if (opened)
                    Log("closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }
            Log(pass ? "RESULT PASS (test only, nothing saved)" : "RESULT FAIL (nothing saved)");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(Path.Combine(outputDir, "placing_tag_test_" + safe + ".txt"), log.ToString());
            return pass ? 0 : 2;
        }

        // ---------- native rebar dimension mark test (never saves) ----------

        private const string DimMarkMacro = "TE_RebarDimMarkTest.cs";
        private const string DimMarkPreset = "SP_Rebar_Dimension_Mark_2021_LFT_Tag";

        /// <summary>
        /// --placing-dimmark-test --mark X [--bar ID] [--keep-open]: never saves. Opens the placing page, selects ONE bent
        /// bar in the elevation (or --bar ID), and runs a temporary macro with Tekla's own command
        /// acmd_create_marks_selected / RebarNewDimMark (from the stock macro "Create dimension marks for all rebars").
        /// Logs the drawing objects in that view before and after, so the new object shows up by type.
        /// The mark is made with the rebar dimension mark properties currently loaded in Tekla (no API to load a preset).
        /// </summary>
        public static int DimMarkTest(TSModel.Model model, string mark, string barArg, string outputDir, bool keepOpen, bool stock = false, string presetArg = null)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line) { Console.WriteLine(Tag + " " + line); log.AppendLine(line); }
            Log("DIMENSION MARK TEST on " + drawing.Mark + " (never saves" + (keepOpen ? ", left open" : "") + ") at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            bool opened = false, pass = false;
            var written = new List<string>();
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                Page page = Page.Read(model, drawing);
                string key = page.Front();
                PlanView pv = page.View(key);

                // 1. One bar: --bar ID, else the bent bar (most shape points) drawn in the elevation.
                int barId;
                if (!string.IsNullOrWhiteSpace(barArg))
                {
                    if (!int.TryParse(barArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out barId))
                        throw new InvalidOperationException("--bar must be a model id, got '" + barArg + "'");
                }
                else
                {
                    PlanBar bent = pv.Bars.Where(b => page.Bars[key].ContainsKey(b.Id))
                        .OrderByDescending(b => b.Shapes.Count == 0 ? 0 : b.Shapes.Max(s => s.Length))
                        .ThenBy(b => b.Position, StringComparer.Ordinal).FirstOrDefault();
                    if (bent == null) throw new InvalidOperationException("no bar is drawn in " + key);
                    barId = bent.Id;
                }
                if (!page.Bars[key].TryGetValue(barId, out ReinforcementBase bar))
                    throw new InvalidOperationException("bar " + barId + " is not drawn in " + key);
                PlanBar info = pv.Bars.FirstOrDefault(b => b.Id == barId);
                Log("bar " + barId + " in " + key + ": " + (info == null ? "?" : info.Position + " " + info.Size + ", shape points "
                    + (info.Shapes.Count == 0 ? 0 : info.Shapes.Max(s => s.Length))));

                Dictionary<string, int> Census()
                {
                    var counts = new Dictionary<string, int>();
                    foreach (View v in page.ViewObjects.Values)
                    {
                        DrawingObjectEnumerator all = v.GetAllObjects();
                        while (all.MoveNext())
                        {
                            string t = all.Current?.GetType().Name ?? "null";
                            counts[t] = counts.TryGetValue(t, out int n) ? n + 1 : 1;
                        }
                    }
                    return counts;
                }
                Dictionary<string, int> before = Census();
                Log("before: " + string.Join(", ", before.OrderBy(p => p.Key).Select(p => p.Key + " " + p.Value)));

                // 2. Select only that bar.
                var selector = handler.GetDrawingObjectSelector();
                selector.UnselectAllObjects();
                if (stock) Log("--stock: Tekla's own macro body, marks on ALL bars of the page (test only)");
                else if (!selector.SelectObject(bar)) throw new InvalidOperationException("Tekla did not select bar " + barId);
                int selected = 0;
                DrawingObjectEnumerator sel = selector.GetSelected();
                while (sel.MoveNext()) selected++;
                Log("selected objects: " + selected);
                if (!stock && selected != 1) throw new InvalidOperationException("expected 1 selected object, got " + selected);

                // 3. Temporary macro with Tekla's own command, then wait for it.
                // Default: the engineer's own firm macro SP_REBAR_GroupDIMS.cs (Tekla 2026 macro format): load the rebar
                // dimension mark preset in rebar_dim_dial, then the UI command Dimensions.AddRebarDimensionMark on the
                // selected bar. --stock: the old akit body of Tekla's stock "Create dimension marks for all rebars".
                string preset = string.IsNullOrWhiteSpace(presetArg) ? DimMarkPreset : presetArg.Trim();
                if (!stock) Log("preset " + preset + ", command Dimensions.AddRebarDimensionMark (engineer macro SP_REBAR_GroupDIMS)");
                string body = !stock
                    ? "#pragma warning disable 1633\r\n#pragma reference \"Tekla.Macros.Wpf.Runtime\"\r\n#pragma reference \"Tekla.Macros.Akit\"\r\n"
                    + "#pragma reference \"Tekla.Macros.Runtime\"\r\n#pragma warning restore 1633\r\n"
                    + "namespace UserMacros {\r\n    public sealed class Macro {\r\n        [Tekla.Macros.Runtime.MacroEntryPointAttribute()]\r\n"
                    + "        public static void Run(Tekla.Macros.Runtime.IMacroRuntime runtime) {\r\n"
                    + "            Tekla.Macros.Akit.IAkitScriptHost akit = runtime.Get<Tekla.Macros.Akit.IAkitScriptHost>();\r\n"
                    + "            Tekla.Macros.Wpf.Runtime.IWpfMacroHost wpf = runtime.Get<Tekla.Macros.Wpf.Runtime.IWpfMacroHost>();\r\n"
                    + "            wpf.InvokeCommand(\"CommandRepository\", \"Dimensions.RebarDimensionMarkProperties\");\r\n"
                    + "            akit.ValueChange(\"rebar_dim_dial\", \"gr_dim_get_menu\", \"" + preset + "\");\r\n"
                    + "            akit.PushButton(\"gr_dim_get\", \"rebar_dim_dial\");\r\n"
                    + "            akit.PushButton(\"dim_apply\", \"rebar_dim_dial\");\r\n"
                    + "            akit.PushButton(\"dim_ok\", \"rebar_dim_dial\");\r\n"
                    + "            wpf.InvokeCommand(\"CommandRepository\", \"Dimensions.AddRebarDimensionMark\");\r\n"
                    + "        }\r\n    }\r\n}\r\n"
                    : "namespace Tekla.Technology.Akit.UserScript\r\n{\r\n    public class Script\r\n    {\r\n"
                    + "        public static void Run(Tekla.Technology.Akit.IScript akit)\r\n        {\r\n"
                    + (stock ? "            akit.ValueChange(\"main_frame\", \"gr_sel_drawing_part\", \"1\");\r\n"
                             + "            akit.Callback(\"acmdSelectAll\", \"\", \"main_frame\");\r\n" : "")
                    + "            akit.Callback(\"acmd_create_marks_selected\", \"RebarNewDimMark\", \"View_10 window_1\");\r\n"
                    + (stock ? "            akit.ValueChange(\"main_frame\", \"gr_sel_all\", \"1\");\r\n" : "")
                    + "        }\r\n    }\r\n}\r\n";
                string modelDir = model.GetInfo()?.ModelPath ?? "";
                if (modelDir.Length == 0 || !Directory.Exists(modelDir)) throw new InvalidOperationException("model folder not found");
                // Macro folders Tekla searches: XS_MACRO_DIRECTORY entries (the firm folder ran SP_M macros by bare name),
                // then XS_FIRM\macros and the model's macros folder.
                string xsMacro = "", xsData = "", xsFirm = "";
                try { Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XS_MACRO_DIRECTORY", ref xsMacro); } catch { }
                try { Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XSDATADIR", ref xsData); } catch { }
                try { Tekla.Structures.TeklaStructuresSettings.GetAdvancedOption("XS_FIRM", ref xsFirm); } catch { }
                Log("XS_MACRO_DIRECTORY=" + xsMacro + " | XS_FIRM=" + xsFirm);
                var roots = new List<string>();
                foreach (string raw in (xsMacro ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string d = raw.Trim();
                    if (xsData.Length > 0) d = d.Replace("%XSDATADIR%", xsData.TrimEnd('\\', '/') + "\\");
                    roots.Add(Environment.ExpandEnvironmentVariables(d));
                }
                if (!string.IsNullOrWhiteSpace(xsFirm)) roots.Add(Path.Combine(xsFirm, "macros"));
                roots.Add(Path.Combine(modelDir, "macros"));
                // Only folders that already hold a modeling or drawings subfolder: never create macro roots.
                roots = roots.Where(r => Directory.Exists(Path.Combine(r, "modeling")) || Directory.Exists(Path.Combine(r, "drawings")))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var absolute = new List<string>();
                foreach (string root in roots)
                    foreach (string sub in new[] { "drawings", "modeling" })
                    {
                        string dir = Path.Combine(root, sub);
                        if (!Directory.Exists(dir)) continue;
                        string file = Path.Combine(dir, DimMarkMacro);
                        try { File.WriteAllText(file, body, Encoding.UTF8); written.Add(file); absolute.Add(file); }
                        catch (Exception ex) { Log("could not write " + file + ": " + ex.Message); }
                    }
                Log("temp macro written to: " + string.Join(" ; ", absolute));
                bool started = false;
                foreach (string name in new[] { DimMarkMacro, @"..\drawings\" + DimMarkMacro }.Concat(absolute))
                {
                    try { started = TSModel.Operations.Operation.RunMacro(name); }
                    catch (Exception ex) { Log("RunMacro " + name + ": " + ex.Message); }
                    Log("RunMacro " + name + " = " + started);
                    if (started) break;
                }
                if (!started) throw new InvalidOperationException("the macro did not start");
                int waited = 0;
                // RunMacro returns before the script is compiled; wait up to 30 s for it to start, then for it to end.
                while (waited < 30000)
                {
                    bool now = false;
                    try { now = TSModel.Operations.Operation.IsMacroRunning(); } catch { }
                    if (now) break;
                    System.Threading.Thread.Sleep(250);
                    waited += 250;
                }
                Log("macro running seen after " + (waited / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " s");
                while (waited < 90000)
                {
                    System.Threading.Thread.Sleep(500);
                    waited += 500;
                    bool running = true;
                    try { running = TSModel.Operations.Operation.IsMacroRunning(); } catch { }
                    if (!running) break;
                }
                System.Threading.Thread.Sleep(3000);
                Log("macro finished after " + (waited / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " s");

                // 4. What is new in the view.
                Dictionary<string, int> after = Census();
                Log("after:  " + string.Join(", ", after.OrderBy(p => p.Key).Select(p => p.Key + " " + p.Value)));
                var diff = after.Keys.Union(before.Keys).Select(k => new { k, d = (after.TryGetValue(k, out int a) ? a : 0) - (before.TryGetValue(k, out int b) ? b : 0) })
                    .Where(x => x.d != 0).ToList();
                Log("change: " + (diff.Count == 0 ? "none" : string.Join(", ", diff.Select(x => x.k + " " + (x.d > 0 ? "+" : "") + x.d))));
                pass = diff.Any(x => x.d > 0);
                if (!pass) Log("no new object on the page: look on screen; the command may need the view window name of this page");
            }
            catch (Exception ex) { Log("FAIL " + ex.Message); }
            finally
            {
                // The temp macro is NOT deleted: Tekla compiles and runs it after RunMacro returns (IsMacroRunning was
                // never seen true), so deleting it after 13 s may have removed it before it ran. It is overwritten next run.
                if (written.Count > 0) Log("temp macro kept (harmless, overwritten next run): " + written[0]);
                if (opened && keepOpen)
                    Log("LEFT OPEN, NOT SAVED: double-click the new dimension on the selected bar; it should open 'Rebar dimension mark'. Then close the page in Tekla and choose Don't Save");
                else if (opened)
                    Log("closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }
            Log(pass ? "RESULT PASS (test only, nothing saved)" : "RESULT FAIL (nothing saved)");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(Path.Combine(outputDir, "placing_dimmark_test_" + safe + ".txt"), log.ToString());
            return pass ? 0 : 2;
        }

        /// <summary>Tag content for the report: Text('..'), Prop(type), NewLine, Frame.</summary>
        private static string Describe(ContainerElement c)
        {
            List<object> parts = Parts(c);
            if (parts.Count == 0) return "-";
            return string.Join(" ", parts.Select(o => o is TextElement t ? "Text('" + t.Value + "')"
                : o is PropertyElement p ? "Prop(" + (p.Value ?? "") + ")"
                : o is NewLineElement ? "NewLine" : o.GetType().Name));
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

        // ---------- cut test (never saves) ----------

        /// <summary>
        /// --placing-cut-test --mark X [--x 2080]: read-only study for the cut "A" rule. Lists, along the wall, which
        /// bars a vertical cut would cross (intervals with the same set), and the bars the A-A chains follow now.
        /// With --x it also moves the cut there, and with --flip it turns the cut to look the other way (swaps its left and
        /// right points: Rev 2's A-A is mirrored, PROGRESS 2026-12-04); either way it commits and reports what Tekla did
        /// to the A-A view, its chains and their sides. The page is always closed without saving; there is no keep-open option.
        /// </summary>
        public static int CutTest(TSModel.Model model, string mark, string atX, string outputDir, bool flip = false)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;
            var log = new StringBuilder();
            void Log(string line) { Console.WriteLine(Tag + " " + line); log.AppendLine(line); }
            Log("CUT TEST on " + drawing.Mark + (flip ? " with --flip" : "") + " (never saves) at " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            double? target = null;
            if (!string.IsNullOrWhiteSpace(atX))
            {
                if (!double.TryParse(atX, NumberStyles.Float, CultureInfo.InvariantCulture, out double tx))
                {
                    Log("STOP: --x must be a number in wall mm, for example --x 2080");
                    return 1;
                }
                target = tx;
            }
            bool opened = false, pass = false;
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                if (!opened) throw new InvalidOperationException("the page could not be opened");
                Page page = Page.Read(model, drawing);
                string front = page.Front();
                PlanView fv = page.View(front);
                double[] ob = PlacingPlanRules.OutlineBox(fv);
                Log("wall outline on " + front + ": x " + PaperBox.F(ob[0]) + ".." + PaperBox.F(ob[1]) + " y " + PaperBox.F(ob[2]) + ".." + PaperBox.F(ob[3]));

                // 1. Sweep: which bars a full-height vertical cut crosses, interval by interval.
                string Label(PlanBar b)
                {
                    List<double> xs = b.Shapes.SelectMany(sh => sh).Select(pt => pt[0]).ToList();
                    return (b.Position + " " + b.Size).Trim() + " [" + PaperBox.F(xs.Min()) + ".." + PaperBox.F(xs.Max()) + "]";
                }
                string lastSet = null;
                double from = ob[0];
                for (double x = ob[0]; x <= ob[1] + 1e-6; x += 10.0)
                {
                    double[] cut = { x, ob[2] - 10.0, x, ob[3] + 10.0 };
                    string set = string.Join("; ", fv.Bars.Where(b => b.Shapes.Any(sh => PlacingRun3Rules.CutCrosses(sh, cut)))
                        .Select(b => (b.Position + " " + b.Size).Trim()).Distinct().OrderBy(t => t, StringComparer.Ordinal));
                    if (lastSet != null && set != lastSet)
                    {
                        Log("sweep x " + PaperBox.F(from) + ".." + PaperBox.F(x - 10.0) + ": " + lastSet);
                        from = x;
                    }
                    lastSet = set;
                }
                Log("sweep x " + PaperBox.F(from) + ".." + PaperBox.F(ob[1]) + ": " + lastSet);
                foreach (PlanBar b in fv.Bars.OrderBy(b => b.Position, StringComparer.Ordinal)) Log("bar " + b.Id + " " + Label(b) + ", shapes " + b.Shapes.Count);

                // 2. The cut and the A-A chains now.
                CutReport(page, front, Log);
                string section = page.ViewObjects.Keys.FirstOrDefault(k => k.EndsWith("[SectionView]", StringComparison.Ordinal));
                if (section == null) throw new InvalidOperationException("no section view on the page");
                string Chains(Page p, string key) => string.Join(" | ", p.View(key).Sets.Where(x => x.BarIds.Count > 0)
                    .Select(x => string.Join("+", x.BarIds.Select(id => fv.Bars.FirstOrDefault(b => b.Id == id)).Select(b => b == null ? "?" : (b.Position + " " + b.Size).Trim()))));
                Log("A-A now: " + page.View(section).Sets.Count + " sets, " + page.View(section).Sets.Count(x => x.BarIds.Count > 0) + " bar chains: " + Chains(page, section));
                SideReport(page, section, Log);

                Log("A-A view axes now: " + SectionAxes(page.ViewObjects[section]));

                // 3. Move and/or flip the cut (optional), commit, read again. Never saved.
                if (target.HasValue || flip)
                {
                    SectionMark sm = null;
                    DrawingObjectEnumerator en = page.ViewObjects[front].GetAllObjects();
                    while (en.MoveNext()) if (en.Current is SectionMark m) { sm = m; break; }
                    if (sm == null) throw new InvalidOperationException("no section mark on " + front);
                    Log("cut before: left " + Pt(sm.LeftPoint) + " right " + Pt(sm.RightPoint));
                    // LeftPoint / RightPoint have no setter; their points can be changed in place before Modify.
                    if (target.HasValue)
                    {
                        sm.LeftPoint.X = target.Value;
                        sm.RightPoint.X = target.Value;
                    }
                    if (flip)
                    {
                        // The cut looks to one side of the line from its left to its right point: swapping them mirrors A-A.
                        double lx = sm.LeftPoint.X, ly = sm.LeftPoint.Y, lz = sm.LeftPoint.Z;
                        sm.LeftPoint.X = sm.RightPoint.X; sm.LeftPoint.Y = sm.RightPoint.Y; sm.LeftPoint.Z = sm.RightPoint.Z;
                        sm.RightPoint.X = lx; sm.RightPoint.Y = ly; sm.RightPoint.Z = lz;
                    }
                    if (!sm.Modify()) throw new InvalidOperationException("Tekla refused to change the cut");
                    if (target.HasValue && Math.Abs(sm.LeftPoint.X - target.Value) > 0.5) throw new InvalidOperationException("the cut did not take the new x (left point at " + PaperBox.F(sm.LeftPoint.X) + ")");
                    if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the changed cut");
                    if (target.HasValue) Log("cut moved to x " + PaperBox.F(target.Value) + " (test only)");
                    if (flip) Log("cut flipped (test only)");
                    sm.Select();
                    Log("cut after: left " + Pt(sm.LeftPoint) + " right " + Pt(sm.RightPoint));
                    Page after = Page.Read(model, drawing);
                    CutReport(after, front, Log);
                    string sectionAfter = after.ViewObjects.Keys.FirstOrDefault(k => k.EndsWith("[SectionView]", StringComparison.Ordinal));
                    if (sectionAfter == null) Log("A-A after: the section view is gone");
                    else
                    {
                        Log("A-A after: " + after.View(sectionAfter).Sets.Count + " sets, " + after.View(sectionAfter).Sets.Count(x => x.BarIds.Count > 0)
                            + " bar chains: " + Chains(after, sectionAfter));
                        Log("A-A bars visible after: " + after.View(sectionAfter).Bars.Count + " (before " + page.View(section).Bars.Count + ")");
                        Log("A-A view axes after: " + SectionAxes(after.ViewObjects[sectionAfter]));
                        SideReport(after, sectionAfter, Log);
                    }
                }
                pass = true;
            }
            catch (Exception ex) { Log("FAIL " + ex.Message); }
            finally
            {
                if (opened) Log("closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }
            Log(pass ? "RESULT PASS (test only, nothing saved)" : "RESULT FAIL (nothing saved)");
            string safe = SheetRoleMap.NormalizeMark(mark);
            foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            Directory.CreateDirectory(outputDir);
            File.WriteAllText(Path.Combine(outputDir, "placing_cut_test_" + safe + ".txt"), log.ToString());
            return pass ? 0 : 2;
        }

        private static string Pt(Point p) => p == null ? "-" : PaperBox.F(p.X) + "," + PaperBox.F(p.Y) + "," + PaperBox.F(p.Z);

        /// <summary>The section view's x and y axes in the model (which way A-A looks), for the flip test.</summary>
        private static string SectionAxes(View v)
        {
            try
            {
                CoordinateSystem cs = v.ViewCoordinateSystem;
                return "x " + Pt(new Point(cs.AxisX.X, cs.AxisX.Y, cs.AxisX.Z)) + " y " + Pt(new Point(cs.AxisY.X, cs.AxisY.Y, cs.AxisY.Z));
            }
            catch (Exception ex) { return "not read (" + ex.Message + ")"; }
        }

        /// <summary>
        /// Report only: for every section-view chain, the side its dimension line is on and its points; for every bar
        /// drawn in the section view, where it sits (view x, y, z ranges) and which chains link it. Used to find the
        /// rule for which side a chain goes on (Rev 2 W10-78 A-A differs from the macro only in sides and duplicates).
        /// </summary>
        private static void SideReport(Page page, string section, Action<string> log)
        {
            PlanView v = page.View(section);
            double[] ob = PlacingPlanRules.OutlineBox(v);
            log("side report " + section + ": outline " + (ob == null ? "none" : "x " + PaperBox.F(ob[0]) + ".." + PaperBox.F(ob[1]) + " y " + PaperBox.F(ob[2]) + ".." + PaperBox.F(ob[3])));
            string Range(IEnumerable<double> a) { List<double> l = a.ToList(); return l.Count == 0 ? "-" : PaperBox.F(l.Min()) + ".." + PaperBox.F(l.Max()); }
            foreach (PlanSet s in v.Sets)
            {
                string side = s.Up == null ? "?" : Math.Abs(s.Up[0]) >= 0.9 ? (s.Up[0] < 0 ? "LEFT" : "RIGHT") : (s.Up[1] < 0 ? "BOTTOM" : "TOP");
                string line = s.Up == null ? "-" : PaperBox.F(LineAt(s, s.Distance));
                string bars = string.Join("+", s.BarIds.Select(id => { PlanBar b = v.Bars.FirstOrDefault(x => x.Id == id); return id + (b == null ? "(not drawn)" : " " + (b.Position + " " + b.Size).Trim()); }));
                log("side set " + s.Index + " " + side + " line at " + line + " distance " + PaperBox.F(s.Distance)
                    + " points " + s.Points.Count + " x " + Range(s.Points.Select(p => p[0])) + " y " + Range(s.Points.Select(p => p[1]))
                    + " bars " + (bars.Length == 0 ? "none" : bars));
            }
            foreach (PlanBar b in v.Bars.OrderBy(b => b.Position, StringComparer.Ordinal).ThenBy(b => b.Id))
            {
                List<double[]> pts = b.Shapes.SelectMany(sh => sh).ToList();
                string chains = string.Join(",", v.Sets.Where(s => s.BarIds.Contains(b.Id)).Select(s => s.Index.ToString(CultureInfo.InvariantCulture)));
                log("side bar " + b.Id + " " + (b.Position + " " + b.Size).Trim() + " shapes " + b.Shapes.Count
                    + " x " + Range(pts.Select(p => p[0])) + " y " + Range(pts.Select(p => p[1])) + " z " + Range(pts.Select(p => p[2]))
                    + " chains " + (chains.Length == 0 ? "none" : chains));
            }
        }

        // ---------- 2b-2e: batch 3 (Rev 2 W10-78 comparison of 2026-12-07) ----------

        /// <summary>The wall's main part (cast unit or assembly drawing).</summary>
        private static TSModel.Part MainPart(TSModel.Model model, Drawing drawing)
        {
            TSModel.ModelObject owner = null;
            if (drawing is CastUnitDrawing cu) owner = model.SelectModelObject(cu.CastUnitIdentifier);
            else if (drawing is AssemblyDrawing ad) owner = model.SelectModelObject(ad.AssemblyIdentifier);
            TSModel.Part part = (owner as TSModel.Assembly)?.GetMainPart() as TSModel.Part;
            if (part == null) throw new InvalidOperationException("the wall's main part was not found");
            return part;
        }

        /// <summary>
        /// 2b: an elevation edge chain whose dimension line lies inside the wall (the door jamb chain "1284 / 320 /
        /// 5@360 / 71" on W10-78) goes outside, <see cref="TagRules.JambChainGap"/> beyond the outermost chain on the
        /// side its up direction points to, as in Rev 2. Returns set index to the distance to add (view units).
        /// </summary>
        private static Dictionary<int, double> JambChains(Page page, string front, Dictionary<int, double> pending, Action<string> log)
        {
            var result = new Dictionary<int, double>();
            PlanView v = page.View(front);
            double[] box = PlacingPlanRules.OutlineBox(v);
            if (box == null) throw new InvalidOperationException("outline dimensions missing on " + front);
            double scale = Math.Max(1.0, v.Scale);
            double Line(PlanSet s) => LineAt(s, s.Distance + (pending != null && pending.TryGetValue(s.Index, out double push) ? push : 0.0));
            List<PlanSet> upright = v.Sets.Where(s => s.Up != null && s.Points.Count > 0 && Math.Abs(s.Up[0]) >= 0.9).ToList();
            foreach (PlanSet s in upright.Where(x => x.BarIds.Count > 0))
            {
                double line = Line(s);
                if (line <= box[0] || line >= box[1]) continue;
                int u = Math.Sign(s.Up[0]);
                double edge = u < 0 ? box[0] : box[1];
                List<double> outside = upright.Where(o => o.Index != s.Index && o.BarIds.Count > 0).Select(Line)
                    .Where(l => u < 0 ? l < box[0] : l > box[1]).Select(l => l / scale).ToList();
                double target = TagRules.JambTarget(u, edge / scale, outside, PlacingRun3Rules.SideFirstPaper) * scale;
                double add = (target - line) * u;
                result[s.Index] = add;
                log?.Invoke("jamb chain " + s.Index + " bars " + string.Join(",", s.BarIds) + " line inside the wall at x " + PaperBox.F(line / scale)
                    + " mm: to the " + (u < 0 ? "left" : "right") + " at " + PaperBox.F(target / scale) + " mm ("
                    + (outside.Count == 0 ? "first side slot, no bar chain on that side" : PaperBox.F(TagRules.JambChainGap) + " mm past the outermost bar chain at "
                    + PaperBox.F(u < 0 ? outside.Min() : outside.Max())) + ")");
            }
            log?.Invoke("elevation bar chains inside the wall: " + result.Count);
            return result;
        }

        /// <summary>
        /// 2b': outline dimensions (no bar) go outside the bar chains on their side, as in Rev 2 (W10-78: the overall
        /// height 2 748 sits past the 0073 chain). On our page they sat 6.3 mm off the wall, inside the callout band,
        /// and at 2.4 mm text no callout fitted between them and the bar chains (dry run 2026-12-08 12:37, 11 overlaps).
        /// Sides with no bar chain keep their outline dimensions. Returns set index to the distance to add.
        /// </summary>
        private static Dictionary<int, double> OutlineShifts(Page page, string front, Dictionary<int, double> pending, Action<string> log)
        {
            var result = new Dictionary<int, double>();
            PlanView v = page.View(front);
            double[] box = PlacingPlanRules.OutlineBox(v);
            if (box == null) return result;
            double scale = Math.Max(1.0, v.Scale);
            double Line(PlanSet s) => LineAt(s, s.Distance + (pending != null && pending.TryGetValue(s.Index, out double push) ? push : 0.0));
            foreach (bool vertical in new[] { true, false })
                foreach (int u in new[] { -1, 1 })
                {
                    double edge = vertical ? (u < 0 ? box[0] : box[1]) : (u < 0 ? box[2] : box[3]);
                    List<PlanSet> side = v.Sets.Where(s => s.Up != null && s.Points.Count > 0 && (Math.Abs(s.Up[0]) >= 0.9) == vertical
                        && (Line(s) - edge) * u > 0).ToList();
                    List<double> bars = side.Where(s => s.BarIds.Count > 0).Select(s => Line(s) / scale).ToList();
                    if (bars.Count == 0) continue;
                    List<PlanSet> outlines = side.Where(s => s.BarIds.Count == 0).OrderBy(s => Math.Abs(Line(s) - edge)).ToList();
                    for (int i = 0; i < outlines.Count; i++)
                    {
                        PlanSet s = outlines[i];
                        double line = Line(s) / scale;
                        double target = TagRules.OutlineTarget(u, bars, i);
                        if ((target - line) * u <= 0.3) continue;
                        result[s.Index] = (target - line) * u * scale;
                        log?.Invoke("outline chain " + s.Index + " " + (vertical ? (u < 0 ? "left" : "right") : (u < 0 ? "below" : "above"))
                            + " at " + PaperBox.F(line) + " mm, inside the bar chains: to " + PaperBox.F(target) + " mm");
                    }
                }
            log?.Invoke("outline chains inside the bar chains: " + result.Count);
            return result;
        }

        /// <summary>
        /// 2c: END views (not the elevation, not the cut views) print the bar count as "5 x" in Rev 2; the macro preset
        /// prints "x , 5 x" on the chains under the view. The lower tag becomes plain text with the bar count of the
        /// linked bars. Returns how many chains need it; changes them unless <paramref name="dry"/>.
        /// </summary>
        private static int EndViewTags(Page page, string front, bool dry, Action<string> log)
        {
            int count = 0;
            foreach (string key in page.ViewObjects.Keys.Where(k => k != front && !k.EndsWith("[SectionView]", StringComparison.Ordinal)).ToList())
            {
                PlanView v = page.View(key);
                List<StraightDimensionSet> sets = page.Sets[key];
                foreach (PlanSet s in v.Sets.Where(x => x.BarIds.Count > 0 && x.Index < sets.Count))
                {
                    int n = s.BarIds.Sum(id => v.Bars.FirstOrDefault(b => b.Id == id)?.Shapes.Count ?? 0);
                    if (n <= 0) continue;
                    string want = TagRules.CountTag(n);
                    StraightDimensionSet set = sets[s.Index];
                    StraightDimensionSet.StraightDimensionSetAttributes a = set.Attributes;
                    bool right = Parts(a.RightLowerTag).Count > 0 || Parts(a.LeftLowerTag).Count == 0;
                    List<object> parts = Parts(right ? a.RightLowerTag : a.LeftLowerTag);
                    if (parts.Count == 1 && parts[0] is TextElement done && done.Value == want) continue;
                    count++;
                    log?.Invoke(key + " chain " + s.Index + " bars " + string.Join(",", s.BarIds) + ": lower tag to '" + want + "'");
                    if (dry) continue;
                    FontAttributes font = parts.OfType<TextElement>().Select(t => t.Font).FirstOrDefault() ?? MarkFont();
                    var lower = new ContainerElement();
                    lower.Add(new TextElement(want, font));
                    if (right) a.RightLowerTag = lower; else a.LeftLowerTag = lower;
                    set.Attributes = a;
                    if (!set.Modify()) throw new InvalidOperationException("Tekla refused the count tag on chain " + s.Index + " of " + key);
                }
            }
            log?.Invoke("END view chains with a count tag other than 'N x': " + count + (dry ? "" : " (set)"));
            return count;
        }

        /// <summary>
        /// 2d: elevation callouts of a bent mark with one bar on each face print "T. & B." instead of "x 2" (Rev 2:
        /// "RB10M 0072 / T. & B."). The first line stays. Returns how many; changes them unless <paramref name="dry"/>.
        /// </summary>
        private static int TopAndBottomCallouts(Page page, string front, bool dry, Action<string> log)
        {
            int count = 0;
            PlanView v = page.View(front);
            foreach (Mark m in page.Marks[front])
            {
                var ids = new List<int>();
                DrawingObjectEnumerator related = m.GetRelatedObjects();
                while (related != null && related.MoveNext())
                    if (related.Current is ReinforcementBase rb) ids.Add(rb.ModelIdentifier.ID);
                ids = ids.Distinct().ToList();
                if (ids.Count != 1) continue;
                PlanBar bar = v.Bars.FirstOrDefault(b => b.Id == ids[0]);
                if (bar == null || PlacingPlanRules.IsStraight(bar)) continue;
                List<double> depths = bar.Shapes.Where(sh => sh.Length > 0).Select(sh => sh.Average(p => p[2])).ToList();
                if (!TagRules.TopAndBottom(depths)) continue;
                Mark.MarkAttributes a = m.Attributes;
                List<object> parts = Parts(a.Content);
                int nl = parts.FindIndex(p => p is NewLineElement);
                if (nl < 0) continue;
                List<object> tail = parts.Skip(nl + 1).ToList();
                if (!tail.OfType<PropertyElement>().Any()) continue; // already "T. & B." or hand-made text
                count++;
                log?.Invoke("callout " + (bar.Position + " " + bar.Size).Trim() + " (id " + bar.Id + "): one bar on each face ("
                    + string.Join(" / ", depths.Select(PaperBox.F)) + "), second line to 'T. & B.'");
                if (dry) continue;
                FontAttributes font = tail.OfType<TextElement>().Select(t => t.Font).FirstOrDefault() ?? MarkFont();
                var content = new ContainerElement();
                foreach (object p in parts.Take(nl + 1)) content.Add((ElementBase)p);
                content.Add(new TextElement("T. & B.", font));
                a.Content = content;
                m.Attributes = a;
                if (!m.Modify()) throw new InvalidOperationException("Tekla refused the T. & B. callout for " + bar.Position);
            }
            log?.Invoke("bent-bar callouts with one bar on each face still showing the count: " + count + (dry ? "" : " (now T. & B.)"));
            return count;
        }

        /// <summary>
        /// 2e: face names on the elevation (<see cref="FaceNames"/>), from the main part's outline and its door and
        /// window cuts. Labels already in place stay; others (old run or moved) are replaced. Returns how many labels
        /// are missing or off; places them unless <paramref name="dry"/>.
        /// </summary>
        private static int FaceLabels(TSModel.Model model, Drawing drawing, Page page, string front, bool dry, Action<string> log, List<double[]> plannedBoxes = null)
        {
            View view = page.ViewObjects[front];
            double scale = Math.Max(1.0, page.View(front).Scale);
            TSModel.Part part = MainPart(model, drawing);
            if (!PrecastDimensionPostProcessor.GetSolidBoundsInView(view, part, out double minX, out double maxX, out double minY, out double maxY))
                throw new InvalidOperationException("the wall outline could not be read on " + front);
            var wall = new PaperBox(minX / scale, maxX / scale, minY / scale, maxY / scale);
            List<PaperBox> openings = PrecastDimensionPostProcessor.FindWallOpenings(view, part, minX, maxX, minY, maxY)
                .Select(o => new PaperBox(o[0] / scale, o[1] / scale, o[2] / scale, o[3] / scale)).ToList();
            var cuts = new List<double>();
            var existing = new List<Text>();
            DrawingObjectEnumerator en = view.GetAllObjects();
            while (en.MoveNext())
            {
                if (en.Current is SectionMark sm && sm.LeftPoint != null && sm.RightPoint != null
                    && Math.Abs(sm.LeftPoint.X - sm.RightPoint.X) < Math.Abs(sm.LeftPoint.Y - sm.RightPoint.Y))
                    cuts.Add((sm.LeftPoint.X + sm.RightPoint.X) / 2.0 / scale);
                else if (en.Current is Text t && FaceNames.IsToken(t.TextString)) existing.Add(t);
            }
            List<FaceLabel> plan = FaceNames.Plan(wall, openings, cuts);
            PaperBox BoxOf(Text t)
            {
                RectangleBoundingBox rb = t.GetAxisAlignedBoundingBox();
                return new PaperBox(rb.MinPoint.X / scale, rb.MaxPoint.X / scale, rb.MinPoint.Y / scale, rb.MaxPoint.Y / scale);
            }
            bool InPlace(FaceLabel f, Text t)
            {
                if (t.TextString.Trim() != f.Text) return false;
                PaperBox b = BoxOf(t);
                double[] mv = FaceNames.Move(f, b);
                bool upright = b.MaxY - b.MinY > b.MaxX - b.MinX;
                return Math.Abs(mv[0]) <= 0.3 && Math.Abs(mv[1]) <= 0.3 && upright == (f.Angle != 0.0);
            }
            var keep = new List<Text>();
            var missing = new List<FaceLabel>();
            foreach (FaceLabel f in plan)
            {
                Text hit = existing.FirstOrDefault(t => !keep.Contains(t) && InPlace(f, t));
                if (hit != null) keep.Add(hit); else missing.Add(f);
            }
            List<Text> extra = existing.Where(t => !keep.Contains(t)).ToList();
            if (log != null)
            {
                log("face names: wall " + wall + ", openings " + (openings.Count == 0 ? "none" : string.Join("; ", openings.Select(o => o + (FaceNames.IsDoor(o, wall) ? " door" : " window"))))
                    + ", cuts at x " + (cuts.Count == 0 ? "-" : string.Join(", ", cuts.Select(PaperBox.F))));
                foreach (FaceLabel f in missing) log("  face name to place: " + f);
                log("face names planned " + plan.Count + ", in place " + keep.Count + ", to place " + missing.Count + ", old to remove " + extra.Count);
            }
            if (plannedBoxes != null)
                foreach (FaceLabel f in missing)
                {
                    PaperBox b = FaceNames.Box(f);
                    plannedBoxes.Add(new[] { b.MinX, b.MaxX, b.MinY, b.MaxY });
                }
            if (dry || missing.Count + extra.Count == 0) return missing.Count + extra.Count;

            foreach (Text t in extra)
                if (!t.Delete()) throw new InvalidOperationException("Tekla refused to remove the old face name '" + t.TextString + "'");
            var made = new List<KeyValuePair<FaceLabel, Text>>();
            foreach (FaceLabel f in missing)
            {
                var t = new Text(view, new Point(f.X * scale, f.Y * scale, 0.0), f.Text);
                t.Attributes.Frame.Type = FrameTypes.None;
                t.Attributes.Font.Name = "Arial";
                t.Attributes.Font.Height = FaceNames.TextHeight;
                t.Attributes.Angle = f.Angle;
                if (!t.Insert()) throw new InvalidOperationException("Tekla did not insert the face name " + f.Text);
                made.Add(new KeyValuePair<FaceLabel, Text>(f, t));
            }
            if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the face names");
            foreach (KeyValuePair<FaceLabel, Text> kv in made)
            {
                double[] mv = FaceNames.Move(kv.Key, BoxOf(kv.Value));
                kv.Value.InsertionPoint = new Point(kv.Value.InsertionPoint.X + mv[0] * scale, kv.Value.InsertionPoint.Y + mv[1] * scale, 0.0);
                if (!kv.Value.Modify()) throw new InvalidOperationException("Tekla refused to move the face name " + kv.Key.Text);
            }
            if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the face name positions");
            foreach (KeyValuePair<FaceLabel, Text> kv in made)
            {
                if (!InPlace(kv.Key, kv.Value)) throw new InvalidOperationException("face name " + kv.Key.Text + " is at " + BoxOf(kv.Value) + ", wanted " + kv.Key);
                log?.Invoke("  face name " + kv.Key.Text + " at " + BoxOf(kv.Value));
            }
            return missing.Count + extra.Count;
        }

        // ---------- 2f: text heights ----------

        /// <summary>Every font in a tag or mark content (nested containers too).</summary>
        private static List<FontAttributes> Fonts(ContainerElement c)
        {
            var fonts = new List<FontAttributes>();
            foreach (object o in Parts(c))
            {
                if (o is ContainerElement inner) fonts.AddRange(Fonts(inner));
                else if (o is TextElement t && t.Font != null) fonts.Add(t.Font);
                else if (o is PropertyElement pe && pe.Font != null) fonts.Add(pe.Font);
                else if (o is UserDefinedElement ue && ue.Font != null) fonts.Add(ue.Font);
            }
            return fonts;
        }

        private static bool FontsOff(ContainerElement c, double want) => Fonts(c).Any(f => !TextRules.Same(f.Height, want));

        private static void SetFonts(ContainerElement c, double want)
        {
            foreach (FontAttributes f in Fonts(c)) f.Height = want;
        }

        /// <summary>
        /// 2f: text heights as in Rev 2 (<see cref="TextRules"/>): dimension text and chain tags and callouts 2.4 mm,
        /// view captions 3.2 (elevation) or 3.0 (cut views) with the scale line 2.0, section letters 3.2. All views.
        /// Returns how many objects need it; changes them unless <paramref name="dry"/>.
        /// </summary>
        private static int TextSizes(Page page, string front, bool dry, Action<string> log)
        {
            int dims = 0, marks = 0, captions = 0, sections = 0;
            foreach (KeyValuePair<string, View> kv in page.ViewObjects)
            {
                string key = kv.Key;
                bool elevation = key == front;
                foreach (StraightDimensionSet set in page.Sets[key])
                {
                    StraightDimensionSet.StraightDimensionSetAttributes a = set.Attributes;
                    ContainerElement[] tags = { a.LeftUpperTag, a.LeftMiddleTag, a.LeftLowerTag, a.RightUpperTag, a.RightMiddleTag, a.RightLowerTag };
                    bool off = a.Text?.Font != null && !TextRules.Same(a.Text.Font.Height, TextRules.AnnotationMm);
                    off |= tags.Any(t => FontsOff(t, TextRules.AnnotationMm));
                    if (!off) continue;
                    dims++;
                    if (dry) continue;
                    if (a.Text?.Font != null) a.Text.Font.Height = TextRules.AnnotationMm;
                    foreach (ContainerElement t in tags) SetFonts(t, TextRules.AnnotationMm);
                    a.LeftUpperTag = tags[0]; a.LeftMiddleTag = tags[1]; a.LeftLowerTag = tags[2];
                    a.RightUpperTag = tags[3]; a.RightMiddleTag = tags[4]; a.RightLowerTag = tags[5];
                    set.Attributes = a;
                    if (!set.Modify()) throw new InvalidOperationException("Tekla refused the text height on a dimension set in " + key);
                }
                foreach (Mark m in page.Marks[key])
                {
                    Mark.MarkAttributes a = m.Attributes;
                    if (!FontsOff(a.Content, TextRules.AnnotationMm)) continue;
                    marks++;
                    if (dry) continue;
                    ContainerElement content = a.Content;
                    SetFonts(content, TextRules.AnnotationMm);
                    a.Content = content;
                    m.Attributes = a;
                    if (!m.Modify()) throw new InvalidOperationException("Tekla refused the text height on a mark in " + key);
                }
                View.ViewAttributes va = kv.Value.Attributes;
                View.ViewMarkTagAttributes a1 = va.TagsAttributes.TagA1, a2 = va.TagsAttributes.TagA2;
                double nameMm = TextRules.Caption(elevation, false), scaleMm = TextRules.Caption(elevation, true);
                if (FontsOff(a1.TagContent, nameMm) || FontsOff(a2.TagContent, scaleMm))
                {
                    captions++;
                    log?.Invoke("caption on " + key + ": name " + PaperBox.F(nameMm) + " mm, scale line " + PaperBox.F(scaleMm) + " mm");
                    if (!dry)
                    {
                        ContainerElement c1 = a1.TagContent, c2 = a2.TagContent;
                        SetFonts(c1, nameMm);
                        SetFonts(c2, scaleMm);
                        a1.TagContent = c1; a2.TagContent = c2;
                        va.TagsAttributes.TagA1 = a1; va.TagsAttributes.TagA2 = a2;
                        kv.Value.Attributes = va;
                        if (!kv.Value.Modify()) throw new InvalidOperationException("Tekla refused the caption height on " + key);
                    }
                }
                DrawingObjectEnumerator en = kv.Value.GetAllObjects();
                while (en.MoveNext())
                {
                    if (!(en.Current is SectionMark sm)) continue;
                    SectionMarkBase.SectionMarkAttributes sa = sm.Attributes;
                    SectionMarkBase.SectionMarkTagAttributes[] st = { sa.TagsAttributes.TagA1, sa.TagsAttributes.TagA2, sa.TagsAttributes.TagA3, sa.TagsAttributes.TagA4, sa.TagsAttributes.TagA5 };
                    if (!st.Any(t => t != null && FontsOff(t.TagContent, TextRules.SectionLetterMm))) continue;
                    sections++;
                    if (dry) continue;
                    foreach (SectionMarkBase.SectionMarkTagAttributes t in st.Where(t => t != null))
                    {
                        ContainerElement c = t.TagContent;
                        SetFonts(c, TextRules.SectionLetterMm);
                        t.TagContent = c;
                    }
                    sa.TagsAttributes.TagA1 = st[0]; sa.TagsAttributes.TagA2 = st[1]; sa.TagsAttributes.TagA3 = st[2];
                    sa.TagsAttributes.TagA4 = st[3]; sa.TagsAttributes.TagA5 = st[4];
                    sm.Attributes = sa;
                    if (!sm.Modify()) throw new InvalidOperationException("Tekla refused the letter height on section mark '" + sa.MarkName + "'");
                }
            }
            int total = dims + marks + captions + sections;
            log?.Invoke("text heights off Rev 2: dimension sets " + dims + ", marks " + marks + ", view captions " + captions + ", section marks " + sections
                + (dry ? "" : " (set)"));
            return total;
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
                        double[] target;
                        if (key.Contains("[SectionView]")) target = PlacingRun3Rules.Repack(offsets, pitch);
                        else
                        {
                            // END views: Rev 2 order from the view outward (PlacingRun3Rules.EndChainOrder).
                            List<int> order = PlacingRun3Rules.EndChainOrder(side.Select((x, i) => ChainBarInfo(v, x, i)));
                            target = PlacingRun3Rules.RepackInOrder(offsets, order, pitch);
                        }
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
        /// The longest line of a bar's callout, as run 2 writes it: "10M - 2460" for a straight bar under 20M, else the
        /// position mark ("RB10M 0072", "RB25M 0138"). Second lines ("T. & B.", "x 1") are shorter.
        /// </summary>
        private static string LabelLine(PlanBar bar)
        {
            string pos = bar.Position ?? "";
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(bar.Size ?? "", @"\d+");
            int dia = m.Success ? int.Parse(m.Value, CultureInfo.InvariantCulture) : 0;
            if (!PlacingPlanRules.IsStraight(bar) || dia >= 20 || bar.Shapes.Count == 0) return pos.Length > 0 ? pos : "RB10M 0000";
            int length = ChainBarInfo(new PlanView { Bars = { bar } }, new PlanSet { BarIds = { bar.Id } }, 0).Item4;
            return dia.ToString(CultureInfo.InvariantCulture) + "M - " + length.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>For the END view chain order: position in the side list, bar count, diameter, length (rounded to 10 mm), position mark.</summary>
        private static Tuple<int, int, int, int, string> ChainBarInfo(PlanView v, PlanSet s, int i)
        {
            List<PlanBar> bars = s.BarIds.Select(id => v.Bars.FirstOrDefault(b => b.Id == id)).Where(b => b != null).ToList();
            PlanBar first = bars.FirstOrDefault();
            int count = bars.Sum(b => Math.Max(1, b.Shapes.Count));
            int diameter = 0, length = 0;
            if (first != null)
            {
                System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(first.Size ?? "", @"\d+");
                if (m.Success) diameter = int.Parse(m.Value, CultureInfo.InvariantCulture);
                if (first.Shapes.Count > 0)
                {
                    double[][] sh = first.Shapes[0];
                    double l = 0;
                    for (int k = 1; k < sh.Length; k++)
                        l += Math.Sqrt(Enumerable.Range(0, Math.Min(3, sh[k].Length)).Sum(d => (sh[k][d] - sh[k - 1][d]) * (sh[k][d] - sh[k - 1][d])));
                    length = (int)(Math.Round(l / 10.0) * 10.0);
                }
            }
            return Tuple.Create(i, count, diameter, length, first?.Position ?? "");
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
        private static List<Callout> PlanCallouts(Page page, string front, Dictionary<int, double> pending, Action<string> log, List<string> reviews, IList<double[]> plannedTexts = null, double textScale = 1.0)
        {
            PlanView v = page.View(front);
            double scale = Math.Max(1.0, v.Scale);
            double[] ob = PlacingPlanRules.OutlineBox(v);
            var wall = new PaperBox(ob[0] / scale, ob[1] / scale, ob[2] / scale, ob[3] / scale);

            // Clear band on each side: up to the innermost bar chain there (after the side push in a real run).
            double top = DefaultTopBand, bottom = DefaultBottomBand, left = PlacingRun3Rules.SideFirstPaper, right = PlacingRun3Rules.SideFirstPaper;
            var obstacles = new List<double[]>();
            var obstacleNames = new List<string>();
            foreach (PlanSet s in v.Sets)
            {
                if (s.Up == null || s.Points.Count == 0) continue;
                bool vertical = Math.Abs(s.Up[0]) >= 0.9;
                double distance = s.Distance + (pending.TryGetValue(s.Index, out double push) ? push : 0.0);
                double line = LineAt(s, distance) / scale;
                double lo = (vertical ? s.Points.Min(p => p[1]) : s.Points.Min(p => p[0])) / scale;
                double hi = (vertical ? s.Points.Max(p => p[1]) : s.Points.Max(p => p[0])) / scale;
                obstacles.Add(vertical ? new[] { line - 3.0, line + 3.0, lo, hi } : new[] { lo, hi, line - 3.0, line + 3.0 });
                obstacleNames.Add("chain " + s.Index + (s.BarIds.Count > 0 ? " bars " + string.Join(",", s.BarIds) : " (outline)") + (vertical ? " upright" : " level")
                    + " line " + PaperBox.F(line) + " points " + string.Join(" ", s.Points.Select(p => PaperBox.F((vertical ? p[1] : p[0]) / scale))));
                if (s.BarIds.Count == 0) continue; // outline dimensions are obstacles, not band limits
                // The mark tags print past the far end of a bar chain (labels sat on them in the 13:48 PDF).
                obstacles.Add(vertical ? new[] { line - 4.5, line + 4.5, hi, hi + TagAllowance } : new[] { hi, hi + TagAllowance, line - 4.5, line + 4.5 });
                obstacleNames.Add("tags of chain " + s.Index);
                if (vertical && line < wall.MinX) left = Math.Min(left, wall.MinX - line);
                else if (vertical && line > wall.MaxX) right = Math.Min(right, line - wall.MaxX);
                else if (!vertical && line > wall.MaxY) top = Math.Min(top, line - wall.MaxY);
                else if (!vertical && line < wall.MinY) bottom = Math.Min(bottom, wall.MinY - line);
            }
            // Above / below with no bar chain: an outline dimension in the band (W10-78: the overall width 6.3 mm under the
            // wall) left no row past it, so RB25M 0138 had to sit on it (dry run 2026-12-07 18:55). Widen the band so one
            // row of labels fits past the outermost outline line there.
            bool barAbove = v.Sets.Any(x => x.BarIds.Count > 0 && x.Up != null && x.Points.Count > 0 && Math.Abs(x.Up[0]) < 0.9 && LineAt(x, x.Distance) / scale > wall.MaxY);
            bool barBelow = v.Sets.Any(x => x.BarIds.Count > 0 && x.Up != null && x.Points.Count > 0 && Math.Abs(x.Up[0]) < 0.9 && LineAt(x, x.Distance) / scale < wall.MinY);
            foreach (PlanSet s in v.Sets.Where(x => x.BarIds.Count == 0 && x.Up != null && x.Points.Count > 0 && Math.Abs(x.Up[0]) < 0.9))
            {
                double line = LineAt(s, s.Distance) / scale;
                double past = PlacingRun3Rules.RowPastOutline;
                if (!barAbove && line > wall.MaxY && line - wall.MaxY < top) top = Math.Max(top, line - wall.MaxY + past);
                if (!barBelow && line < wall.MinY && wall.MinY - line < bottom) bottom = Math.Max(bottom, wall.MinY - line + past);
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
                    {
                        obstacles.Add(new[] { end.X / scale - 6.0, end.X / scale + 6.0, end.Y / scale - 10.0, end.Y / scale + 10.0 });
                        obstacleNames.Add("section symbol");
                    }
                    continue;
                }
                RectangleBoundingBox fb = null;
                try { fb = ((IAxisAlignedBoundingBox)fixedObjects.Current).GetAxisAlignedBoundingBox(); } catch { }
                if (fb != null && fb.MinPoint != null && fb.MaxPoint != null)
                {
                    obstacles.Add(new[] { fb.MinPoint.X / scale, fb.MaxPoint.X / scale, fb.MinPoint.Y / scale, fb.MaxPoint.Y / scale });
                    obstacleNames.Add(fixedObjects.Current is Text nt ? "text '" + (nt.TextString ?? "").Replace('\n', '/') + "'" : fixedObjects.Current.GetType().Name);
                    if (fixedObjects.Current is Text ft)
                        log("  fixed text '" + (ft.TextString ?? "").Replace('\n', '/') + "' " + PaperBox.F((fb.MaxPoint.X - fb.MinPoint.X) / scale) + " x "
                            + PaperBox.F((fb.MaxPoint.Y - fb.MinPoint.Y) / scale) + " mm at " + PaperBox.F(fb.MinPoint.X / scale) + "," + PaperBox.F(fb.MinPoint.Y / scale));
                }
            }
            foreach (double[] pt in plannedTexts ?? new List<double[]>())
            {
                obstacles.Add(pt);
                obstacleNames.Add("planned face name");
                log("  planned text " + PaperBox.F(pt[1] - pt[0]) + " x " + PaperBox.F(pt[3] - pt[2]) + " mm at " + PaperBox.F(pt[0]) + "," + PaperBox.F(pt[2]));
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
                double w = Math.Max(4.0, (b.MaxPoint.X - b.MinPoint.X) / scale) * textScale, h = Math.Max(2.0, (b.MaxPoint.Y - b.MinPoint.Y) / scale) * textScale;
                // A two-line callout at 1.8 mm text is at most about 26 x 7 mm; the cap grows with the text height.
                // With the frame on the first line only (B7) Tekla may report a bigger box; a too-big box leaves few
                // spots and long leaders (dry run 16:57). A dry run scales the boxes for the text step to come.
                double grow = TextRules.AnnotationMm / TextRules.OldAnnotationMm, capW = 26.0 * grow, capH = 7.0 * grow;
                // Tekla's mark box is not the printed size: after a Tekla restart (2026-12-09 17:13) it came back 1.27x
                // wider (28.1 mm) than the 18.7 mm the same labels print. Cap the width by the longest line it can hold:
                // the position mark or "10M - 2460", at TextRules.CharWidth per character, plus the frame.
                capW = Math.Min(capW, TextRules.LabelWidth(LabelLine(owner)));
                capH = Math.Min(capH, TextRules.LabelHeight(2));
                if (w > capW || h > capH) log("  callout box " + PaperBox.F(w) + " x " + PaperBox.F(h) + " mm from Tekla, used " + PaperBox.F(Math.Min(w, capW)) + " x " + PaperBox.F(Math.Min(h, capH)));
                w = Math.Min(w, capW);
                h = Math.Min(h, capH);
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
            // Labels whose bar is near the wall top or bottom go in that band (RB25M 0138 under the wall, as Rev 2).
            List<double[]> Spots(CalloutItem c) => PlacingRun3Rules.EdgeSpots(c, wall, PlacingRun3Rules.CalloutSpots(c, wall, bands, 2.0)
                .Concat(PlacingRun3Rules.InsideSpots(c, wall, segments, 2.0))
                .Concat(PlacingRun3Rules.NudgeSpots(currentOf[c], 6.0, 1.0).Where(p => PlacingRun3Rules.ClearOfBars(c, p, wall, segments))).ToList());
            CalloutLayoutResult fit = CalloutLayout.Arrange(items, Spots, obstacles, PlacingRun3Rules.MaxLeader);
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
            // Only the labels that clash now move, the rest stay where they are: fewer changes, and the full plan can be
            // worse (dry run 2026-12-07 18:45: the SIDE C labels hit 2 callouts, the full re-plan left 1 overlap).
            double[] BoxAt(CalloutItem c, double[] p) => new[] { p[0] - c.Width / 2, p[0] + c.Width / 2, p[1] - c.Height / 2, p[1] + c.Height / 2 };
            bool Hit(double[] a, double[] b) => a[0] < b[1] + 0.8 && a[1] > b[0] - 0.8 && a[2] < b[3] + 0.8 && a[3] > b[2] - 0.8;
            var clashing = new List<int>();
            var edgeMovers = new List<int>();
            for (int i = 0; i < items.Count; i++)
            {
                double[] bi = BoxAt(items[i], current[i]);
                if (obstacles.Any(o => Hit(bi, o)) || Enumerable.Range(0, items.Count).Any(k => k != i && Hit(bi, BoxAt(items[k], current[k])))) clashing.Add(i);
                else if (!PlacingRun3Rules.InEdgeBand(items[i], current[i], wall)) edgeMovers.Add(i);
            }

            // Moves the labels in start; when they still clash, the labels they hit (box, a leader through a box, or
            // crossing leaders) move with them, up to 3 rounds (dry run 2026-12-09 11:19: 0138 / 0128 moved alone left
            // an overlap and the full re-plan moved 12 labels). Returns the labels moved, where all labels are, the score.
            Tuple<List<int>, List<double[]>, CalloutLayoutResult> TryPlan(IEnumerable<int> start)
            {
                var set = start.Distinct().ToList();
                List<double[]> at = null;
                CalloutLayoutResult r = null;
                for (int round = 1; round <= 3; round++)
                {
                    var fixedBoxes = new List<double[]>(obstacles);
                    for (int i = 0; i < items.Count; i++) if (!set.Contains(i)) fixedBoxes.Add(BoxAt(items[i], current[i]));
                    CalloutLayout.Arrange(set.Select(i => items[i]).ToList(), Spots, fixedBoxes, PlacingRun3Rules.MaxLeader);
                    at = Enumerable.Range(0, items.Count).Select(i => set.Contains(i) ? new[] { items[i].X, items[i].Y } : current[i]).ToList();
                    r = CalloutLayout.Score(items, at, obstacles, PlacingRun3Rules.MaxLeader);
                    if (r.Overlaps + r.LeaderCrossings + r.LeadersThroughLabels == 0 || round == 3) break;
                    var more = new List<int>();
                    foreach (int m in set)
                    {
                        double[] mb = BoxAt(items[m], at[m]);
                        double[] ml = { at[m][0], at[m][1], items[m].TipX, items[m].TipY };
                        for (int k = 0; k < items.Count; k++)
                        {
                            if (set.Contains(k) || more.Contains(k)) continue;
                            double[] kb = BoxAt(items[k], at[k]);
                            double[] kl = { at[k][0], at[k][1], items[k].TipX, items[k].TipY };
                            if (Hit(mb, kb) || PlacingRun3Rules.SegmentInBox(ml, kb) || PlacingRun3Rules.SegmentInBox(kl, mb)
                                || PlacingRun3Rules.CutCrosses(new[] { new[] { ml[0], ml[1] }, new[] { ml[2], ml[3] } }, kl))
                                more.Add(k);
                        }
                    }
                    if (more.Count == 0) break;
                    log("callouts, round " + round + ": the movers still clash, " + string.Join(", ", more.Select(i => items[i].Label)) + " move too");
                    set.AddRange(more);
                }
                return Tuple.Create(set, at, r);
            }

            int edgeAccepted = 0;
            if (clashing.Count + edgeMovers.Count > 0)
            {
                List<double[]> fitAt = items.Select(c => new[] { c.X, c.Y }).ToList();
                Tuple<List<int>, List<double[]>, CalloutLayoutResult> best = clashing.Count > 0 ? TryPlan(clashing)
                    : Tuple.Create(new List<int>(), current.Select(p => new[] { p[0], p[1] }).ToList(), now);
                // Edge-band moves one at a time; one is taken only if it adds no overlap, crossing or long leader
                // (dry run 11:25: moving 0128 above pushed 0072 below with a 67 mm leader).
                foreach (int e in edgeMovers)
                {
                    Tuple<List<int>, List<double[]>, CalloutLayoutResult> cand = TryPlan(best.Item1.Concat(new[] { e }));
                    CalloutLayoutResult r = cand.Item3;
                    bool ok = r.Overlaps + r.LeaderCrossings + r.LeadersThroughLabels == 0 && r.LongLeaders <= best.Item3.LongLeaders && PlacingRun3Rules.InEdgeBand(items[e], cand.Item2[e], wall);
                    log("  " + items[e].Label + ": bar within " + PaperBox.F(PlacingRun3Rules.EdgeBand) + " mm of the wall " + (PlacingRun3Rules.EdgeSide(items[e], wall) > 0 ? "top" : "bottom")
                        + ", label not in that band: " + (ok ? "moves there (" + cand.Item1.Count + " labels move, longest " + PaperBox.F(r.LongestLeader) + " mm)"
                        : "stays (the band has no room without an overlap, crossing or long leader: overlaps " + r.Overlaps + ", crossings " + r.LeaderCrossings + ", long leaders " + r.LongLeaders + ")"));
                    if (!ok) continue;
                    best = cand;
                    edgeAccepted++;
                }
                CalloutLayoutResult partial = best.Item3;
                List<double[]> partialAt = best.Item2;
                log("callouts, moving only " + best.Item1.Count + " labels (" + string.Join(", ", best.Item1.Select(i => items[i].Label)) + "): overlaps=" + partial.Overlaps
                    + " crossings=" + partial.LeaderCrossings + " throughLabels=" + partial.LeadersThroughLabels + " longest=" + PaperBox.F(partial.LongestLeader) + "mm over"
                    + PaperBox.F(PlacingRun3Rules.MaxLeader) + "mm=" + partial.LongLeaders + "; full re-plan overlaps=" + fit.Overlaps + " crossings=" + fit.LeaderCrossings);
                // The full re-plan moves every label: only when moving a few cannot clear the overlaps.
                bool usePartial = partial.Overlaps == 0 || CalloutLayout.Rank(partial) <= CalloutLayout.Rank(fit);
                List<double[]> use = usePartial ? partialAt : fitAt;
                for (int i = 0; i < items.Count; i++) { items[i].X = use[i][0]; items[i].Y = use[i][1]; }
                if (usePartial) fit = partial;
                log("callouts: " + (usePartial ? "only these labels move" : "the full re-plan is better"));
            }
            log("callouts now: overlaps=" + now.Overlaps + " crossings=" + now.LeaderCrossings + " throughLabels=" + now.LeadersThroughLabels
                + " longest=" + PaperBox.F(now.LongestLeader) + "mm over" + PaperBox.F(PlacingRun3Rules.MaxLeader) + "mm=" + now.LongLeaders);
            if (now.Overlaps == 0 && edgeAccepted == 0 && CalloutLayout.Rank(now) <= CalloutLayout.Rank(fit))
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
            for (int i = 0; i < items.Count && fit.Overlaps > 0; i++)
            {
                double[] bi = BoxAt(items[i], new[] { items[i].X, items[i].Y });
                for (int k = 0; k < obstacles.Count; k++)
                    if (Hit(bi, obstacles[k])) log("  OVERLAP " + items[i].Label + " at " + PaperBox.F(items[i].X) + "," + PaperBox.F(items[i].Y) + " with obstacle " + k
                        + " " + (k < obstacleNames.Count ? obstacleNames[k] : "?") + " x " + PaperBox.F(obstacles[k][0]) + ".." + PaperBox.F(obstacles[k][1]) + " y " + PaperBox.F(obstacles[k][2]) + ".." + PaperBox.F(obstacles[k][3]));
                for (int k = i + 1; k < items.Count; k++)
                    if (Hit(bi, BoxAt(items[k], new[] { items[k].X, items[k].Y }))) log("  OVERLAP " + items[i].Label + " with " + items[k].Label);
                if (obstacles.Any(o => Hit(bi, o)))
                {
                    CalloutItem c = items[i];
                    List<double[]> all = Spots(c);
                    List<double[]> free = all.Where(p => !obstacles.Any(o => Hit(BoxAt(c, p), o))).ToList();
                    log("  " + c.Label + " tip " + PaperBox.F(c.TipX) + "," + PaperBox.F(c.TipY) + ": " + all.Count + " spots, " + free.Count + " clear of obstacles"
                        + (free.Count == 0 ? "" : ", nearest clear " + string.Join(" ", free.OrderBy(p => Math.Abs(p[0] - c.TipX) + Math.Abs(p[1] - c.TipY)).Take(3)
                        .Select(p => PaperBox.F(p[0]) + "," + PaperBox.F(p[1])))));
                }
            }
            if (fit.Overlaps > 0) throw new InvalidOperationException("callout labels would overlap (" + fit.Overlaps + ")");
            int stillOut = items.Count(c => !PlacingRun3Rules.InEdgeBand(c, new[] { c.X, c.Y }, wall));
            if (stillOut > 0) reviews.Add(stillOut + " callouts of bars near the wall top or bottom could not go in that band");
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

        private static List<ViewMove> LayoutViews(Page page, string front, SheetFrame frame, double pendingLeft, double pendingRight, Action<string> log)
        {
            var boxes = page.ViewObjects.ToDictionary(kv => kv.Key, kv => ViewBox(kv.Value, page.View(kv.Key), log));
            if (pendingRight > 0)
            {
                boxes[front] = new PaperBox(boxes[front].MinX, boxes[front].MaxX + pendingRight, boxes[front].MinY, boxes[front].MaxY);
                log("view " + front + " widened " + PaperBox.F(pendingRight) + " mm on the right for the outline dimensions (dry run)");
            }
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
                // Tag room grows with the text (2.4 mm since 2026-12-08: A-A "15M - 5020" printed 0.9 mm past the top frame).
                double grow = TextRules.AnnotationMm / TextRules.OldAnnotationMm;
                double tag = (s.BarIds.Count > 0 ? TagAllowance * grow : 3.0) * scale, text = 3.5 * scale;
                // A number over a short end space prints past the end (12-07 PDF: END 2 "86" 1.3 mm over the frame).
                double end = TagRules.ChainEndText * scale;
                if (vertical)
                {
                    double line = LineAt(s, s.Distance);
                    Add(Local(line - text, line + text, s.Points.Min(p => p[1]) - end, s.Points.Max(p => p[1]) + tag), "chain " + s.Index);
                }
                else
                {
                    double line = LineAt(s, s.Distance);
                    Add(Local(s.Points.Min(p => p[0]) - end, s.Points.Max(p => p[0]) + tag, line - text, line + text), "chain " + s.Index);
                }
            }
            if (box == null) box = frameBox;
            // The caption prints just above the bottom of Tekla's view frame, not right under the content (12:46 PDF:
            // elevation frame bottom 111.4, caption 114.6..120.4, content 135.8; END 2 was moved onto the caption).
            double bottom = Math.Min(box.MinY - PlacingRun3Rules.CaptionMm, frameBox.MinY);
            log?.Invoke("view " + pv.Name + " [" + pv.Type + "] frame " + frameBox + ", printed " + box
                + "; edges set by left=" + why[0] + " right=" + why[1] + " bottom=" + why[2] + " top=" + why[3]
                + "; caption bottom " + PaperBox.F(bottom) + (bottom < box.MinY - PlacingRun3Rules.CaptionMm ? " (view frame)" : " (content)"));
            return new PaperBox(box.MinX, box.MaxX, bottom, box.MaxY);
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

        private const double NotesHeaderFont = 3.3;

        /// <summary>
        /// GENERAL NOTES as a framed table (Rev 2): one rectangle, a line under the header, one text per label and per
        /// value. Each text is placed from its own box, so no multi-line block can drift (13:48 PDF: the old two-text
        /// notes printed 11-17 mm left of where Tekla's box said). Old notes, in either form, are removed first.
        /// </summary>
        private static void PlaceNotes(Drawing drawing, ContainerView sheet, SheetFrame frame, string[] values, Action<string> log)
        {
            NotesTable table = NotesTable.At(frame, NoteLabels.Length);
            int removed = 0;
            foreach (DrawingObject old in NotesObjects(sheet, frame))
            {
                if (!old.Delete()) throw new InvalidOperationException("Tekla refused to remove the old notes");
                removed++;
            }
            if (removed > 0) log("old notes objects removed: " + removed);

            var outline = new Tekla.Structures.Drawing.Rectangle(sheet, new Point(table.Outer.MinX, table.Outer.MinY, 0.0), new Point(table.Outer.MaxX, table.Outer.MaxY, 0.0));
            if (!outline.Insert()) throw new InvalidOperationException("Tekla did not insert the notes frame");
            var under = new Tekla.Structures.Drawing.Line(sheet, new Point(table.Outer.MinX, table.HeaderLineY, 0.0), new Point(table.Outer.MaxX, table.HeaderLineY, 0.0));
            if (!under.Insert()) throw new InvalidOperationException("Tekla did not insert the notes header line");

            Text header = NewNotesText(sheet, "GENERAL NOTES", NotesHeaderFont);
            var labels = NoteLabels.Select(l => NewNotesText(sheet, l, NotesFont)).ToList();
            var numbers = values.Select(v => string.IsNullOrWhiteSpace(v) ? null : NewNotesText(sheet, v.Trim(), NotesFont)).ToList();
            if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the notes");

            PlaceBy(header, b => table.HeaderCentreX - (b.MinX + b.MaxX) / 2.0, b => table.HeaderCentreY - (b.MinY + b.MaxY) / 2.0);
            for (int i = 0; i < labels.Count; i++)
            {
                double y = table.RowCentreY[i];
                PlaceBy(labels[i], b => table.LabelLeft - b.MinX, b => y - (b.MinY + b.MaxY) / 2.0);
                if (i < numbers.Count && numbers[i] != null) PlaceBy(numbers[i], b => table.ValueRight - b.MaxX, b => y - (b.MinY + b.MaxY) / 2.0);
            }
            if (!drawing.CommitChanges()) throw new InvalidOperationException("Tekla did not accept the notes position");
            log("GENERAL NOTES table " + table.Outer + ", header line at y " + PaperBox.F(table.HeaderLineY)
                + ", values " + numbers.Count(n => n != null) + " of " + values.Length);
            foreach (Text t in new[] { header }.Concat(labels).Concat(numbers.Where(n => n != null)))
            {
                RectangleBoundingBox b = t.GetAxisAlignedBoundingBox();
                log("  notes text '" + t.TextString + "' at " + PaperBox.F(t.InsertionPoint.X) + "," + PaperBox.F(t.InsertionPoint.Y)
                    + " box x " + PaperBox.F(b.MinPoint.X) + ".." + PaperBox.F(b.MaxPoint.X) + " y " + PaperBox.F(b.MinPoint.Y) + ".." + PaperBox.F(b.MaxPoint.Y));
            }
        }

        private static Text NewNotesText(ContainerView sheet, string s, double height)
        {
            var t = new Text(sheet, new Point(sheet.Width - 60.0, 90.0, 0.0), s);
            t.Attributes.Frame.Type = FrameTypes.None;
            t.Attributes.Font.Name = "Arial";
            t.Attributes.Font.Height = height;
            t.Attributes.Alignment = TextAlignment.Left;
            if (!t.Insert()) throw new InvalidOperationException("Tekla did not insert the notes text '" + s + "'");
            return t;
        }

        /// <summary>Moves a text by offsets worked out from its current box.</summary>
        private static void PlaceBy(Text t, Func<PaperBox, double> dx, Func<PaperBox, double> dy)
        {
            RectangleBoundingBox rb = t.GetAxisAlignedBoundingBox();
            var b = new PaperBox(rb.MinPoint.X, rb.MaxPoint.X, rb.MinPoint.Y, rb.MaxPoint.Y);
            t.InsertionPoint = new Point(t.InsertionPoint.X + dx(b), t.InsertionPoint.Y + dy(b), 0.0);
            if (!t.Modify()) throw new InvalidOperationException("Tekla refused to move the notes text '" + t.TextString + "'");
        }

        /// <summary>
        /// What this run puts on the sheet for the notes: the old two-text form (found by content), and the table form
        /// (sheet-level texts, lines and rectangles in the column above the title block). View objects never count.
        /// </summary>
        private static List<DrawingObject> NotesObjects(ContainerView sheet, SheetFrame frame)
        {
            // 20 mm left of the column too: the 12:46 table was placed with the old print-mm frame (347.4..400.6).
            var zone = new PaperBox(frame.ColumnLeft - 20.0, frame.Right + 0.5, frame.TitleTop - 5.0, frame.TitleTop + 80.0);
            var list = new List<DrawingObject>();
            DrawingObjectEnumerator en = sheet.GetAllObjects();
            while (en.MoveNext())
            {
                DrawingObject o = en.Current;
                if (!(o is Text || o is Tekla.Structures.Drawing.Line || o is Tekla.Structures.Drawing.Rectangle)) continue;
                ViewBase owner = null;
                try { owner = o.GetView(); } catch { }
                if (owner is View) continue;
                if (o is Text t)
                {
                    string s = (t.TextString ?? "").Replace("\r\n", "\n");
                    if (s.TrimStart().StartsWith("GENERAL NOTES", StringComparison.OrdinalIgnoreCase) || NoteLabels.Contains(s.Trim())
                        || (s.StartsWith(" \n", StringComparison.Ordinal) && s.Split('\n').Length == NoteLabels.Length + 1))
                    {
                        list.Add(o);
                        continue;
                    }
                }
                // Lines and rectangles give no box (run 2026-12-04 12:44 found 0 of each): use their end points.
                Point a = null, z = null;
                if (o is Tekla.Structures.Drawing.Line ln) { a = ln.StartPoint; z = ln.EndPoint; }
                else if (o is Tekla.Structures.Drawing.Rectangle rc) { a = rc.StartPoint; z = rc.EndPoint; }
                else
                {
                    RectangleBoundingBox b = null;
                    try { b = ((IAxisAlignedBoundingBox)o).GetAxisAlignedBoundingBox(); } catch { }
                    if (b != null) { a = b.MinPoint; z = b.MaxPoint; }
                }
                if (a == null || z == null) continue;
                if (Math.Min(a.X, z.X) >= zone.MinX && Math.Max(a.X, z.X) <= zone.MaxX && Math.Min(a.Y, z.Y) >= zone.MinY && Math.Max(a.Y, z.Y) <= zone.MaxY) list.Add(o);
            }
            return list;
        }

        /// <summary>Problems with the notes table on the sheet: parts missing, texts outside it or too close.</summary>
        private static List<string> CheckNotes(ContainerView sheet, SheetFrame frame, IList<KeyValuePair<string, PaperBox>> views)
        {
            var problems = new List<string>();
            NotesTable table = NotesTable.At(frame, NoteLabels.Length);
            List<DrawingObject> objects = NotesObjects(sheet, frame);
            var texts = objects.OfType<Text>().ToList();
            int rects = objects.Count(o => o is Tekla.Structures.Drawing.Rectangle), lines = objects.Count(o => o is Tekla.Structures.Drawing.Line);
            if (rects != 1 || lines != 1) problems.Add("notes table frame: " + rects + " rectangles and " + lines + " lines, expected 1 and 1");
            if (texts.Count(t => (t.TextString ?? "").Trim() == "GENERAL NOTES") != 1) problems.Add("notes header missing or doubled");
            PaperBox BoxOf(Text t)
            {
                RectangleBoundingBox b = t.GetAxisAlignedBoundingBox();
                return new PaperBox(b.MinPoint.X, b.MaxPoint.X, b.MinPoint.Y, b.MaxPoint.Y);
            }
            var labels = new List<PaperBox>();
            var values = new List<PaperBox>();
            for (int i = 0; i < NoteLabels.Length; i++)
            {
                Text label = texts.FirstOrDefault(t => t.TextString == NoteLabels[i]);
                if (label == null) { problems.Add("notes label missing: " + NoteLabels[i]); labels.Add(null); values.Add(null); continue; }
                PaperBox lb = BoxOf(label);
                labels.Add(lb);
                Text value = texts.FirstOrDefault(t => t != label && !NoteLabels.Contains(t.TextString) && (t.TextString ?? "").Trim() != "GENERAL NOTES"
                    && Math.Abs((BoxOf(t).MinY + BoxOf(t).MaxY) / 2.0 - table.RowCentreY[i]) < NotesTable.RowMm / 2.0);
                values.Add(value == null ? null : BoxOf(value));
            }
            problems.AddRange(table.Check(labels, values));
            foreach (KeyValuePair<string, PaperBox> v in views)
                if (table.Outer.Overlaps(v.Value, 0)) problems.Add("notes table overlaps " + v.Key);
            return problems;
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
            int jambs = JambChains(page, page.Front(), null, null).Count;
            if (jambs > 0) problems.Add(jambs + " elevation bar chains still inside the wall");
            int outlinesIn = OutlineShifts(page, page.Front(), null, null).Count;
            if (outlinesIn > 0) problems.Add(outlinesIn + " outline chains still inside the bar chains");
            int endTags = EndViewTags(page, page.Front(), true, null);
            if (endTags > 0) problems.Add(endTags + " END view chains without a plain 'N x' tag");
            int tb = TopAndBottomCallouts(page, page.Front(), true, null);
            if (tb > 0) problems.Add(tb + " bent-bar callouts still show the count instead of T. & B.");
            int faces = FaceLabels(model, drawing, page, page.Front(), true, null);
            if (faces > 0) problems.Add(faces + " face names missing or off");
            int hiddenOff = HiddenBars(page, page.Front(), true, null);
            if (hiddenOff > 0) problems.Add(hiddenOff + " cut-view bars still hide the bars behind them");
            int texts = TextSizes(page, page.Front(), true, null);
            if (texts > 0) problems.Add(texts + " objects with text heights off Rev 2");
            problems.AddRange(CheckNotes(drawing.GetSheet(), frame, boxes));
            log("check " + when + ": " + (problems.Count == 0 ? "ok (" + k + " kept, " + l + " outline)" : string.Join("; ", problems)));
            if (problems.Count > 0) throw new InvalidOperationException(string.Join("; ", problems));
        }

        /// <summary>
        /// 2g: in every view but the elevation, bars hidden behind other bars print dashed
        /// (HideLinesHiddenByReinforcement = false), as Rev 2. Returns how many bars still hide them; sets them unless
        /// <paramref name="dry"/>. The attributes property is re-declared per bar class, so it is found by reflection
        /// from the bar's own type down (GetProperty("Attributes") is ambiguous, hidden report 2026-12-08 17:49).
        /// </summary>
        private static int HiddenBars(Page page, string front, bool dry, Action<string> log)
        {
            int count = 0;
            foreach (KeyValuePair<string, View> kv in page.ViewObjects.Where(k => k.Key != front))
            {
                int view = 0;
                DrawingObjectEnumerator en = kv.Value.GetAllObjects();
                while (en.MoveNext())
                {
                    if (!(en.Current is ReinforcementBase bar)) continue;
                    System.Reflection.PropertyInfo prop = OwnProperty(bar.GetType(), "Attributes");
                    object a = prop?.GetValue(bar, null);
                    System.Reflection.PropertyInfo hide = a == null ? null : OwnProperty(a.GetType(), "HideLinesHiddenByReinforcement");
                    if (hide == null || !(hide.GetValue(a, null) is bool on) || !on) continue;
                    count++;
                    view++;
                    if (dry) continue;
                    hide.SetValue(a, false, null);
                    if (!prop.CanWrite) throw new InvalidOperationException("bar attributes cannot be set on " + kv.Key);
                    prop.SetValue(bar, a, null);
                    if (!bar.Modify()) throw new InvalidOperationException("Tekla refused the hidden line setting on a bar in " + kv.Key);
                }
                if (view > 0) log?.Invoke(kv.Key + ": " + view + " bars hide the bars behind them" + (dry ? "" : " (now drawn dashed)"));
            }
            log?.Invoke("cut-view bars hiding the bars behind them: " + count + (dry ? "" : " (changed)"));
            return count;
        }

        private static System.Reflection.PropertyInfo OwnProperty(Type type, string name)
        {
            for (Type t = type; t != null; t = t.BaseType)
            {
                System.Reflection.PropertyInfo p = t.GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            return null;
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
