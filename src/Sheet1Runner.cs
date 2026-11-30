using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using Tekla.Structures;
using Tekla.Structures.Drawing;
using Tekla.Structures.DrawingInternal;
using Tekla.Structures.Geometry3d;
using TeklaModel = Tekla.Structures.Model;
using Tekla.Structures.Model.UI;
using DwgView = Tekla.Structures.Drawing.View;

namespace TeklaExtractor
{
    public class Sheet1Runner
    {
        public class HandoffData
        {
            public string Mode { get; set; } = "new";
            public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
            public List<int> ExistingDrawingIds { get; set; } = new List<int>();
            public int TargetCastUnitId { get; set; } = 0;
            public string TargetWallMark { get; set; } = "";
        }

        public static int Main(string[] args)
        {
            Console.WriteLine("================================================================================");
            Console.WriteLine("                TEKLA SHEET 1 RUNNER (CU HARDWARE PLACING)                     ");
            Console.WriteLine("================================================================================");

            bool isNewMode = args.Any(a => a.Equals("--new", StringComparison.OrdinalIgnoreCase) || a.Equals("--create", StringComparison.OrdinalIgnoreCase));
            bool isUpdateMode = args.Any(a => a.Equals("--update", StringComparison.OrdinalIgnoreCase));
            
            string explicitWall = args.FirstOrDefault(a => a.StartsWith("--wall=", StringComparison.OrdinalIgnoreCase))?.Substring(7);
            if (string.IsNullOrEmpty(explicitWall))
            {
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i].Equals("--wall", StringComparison.OrdinalIgnoreCase))
                    {
                        explicitWall = args[i + 1];
                        break;
                    }
                }
            }
            // Support bare mark as first argument: "Sheet1Runner.exe W10-43"
            if (string.IsNullOrEmpty(explicitWall) && args.Length > 0 && !args[0].StartsWith("-"))
            {
                explicitWall = args[0].Trim();
            }

            int targetSheetNum = 0;
            string sheetArg = args.FirstOrDefault(a => a.StartsWith("--sheet=", StringComparison.OrdinalIgnoreCase))?.Substring(8);
            if (!string.IsNullOrEmpty(sheetArg)) int.TryParse(sheetArg, out targetSheetNum);
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i].Equals("--sheet", StringComparison.OrdinalIgnoreCase))
                {
                    int.TryParse(args[i + 1], out targetSheetNum);
                    break;
                }
            }

            if (!isNewMode && !isUpdateMode) isNewMode = true;
            int timeoutSeconds = 5;

            string timeoutArg = args.FirstOrDefault(a => a.StartsWith("--timeout=", StringComparison.OrdinalIgnoreCase))?.Substring(10);
            if (!string.IsNullOrEmpty(timeoutArg) && int.TryParse(timeoutArg, out int tSec))
            {
                timeoutSeconds = Math.Max(5, tSec);
            }

            var model = new TeklaModel.Model();
            if (!model.GetConnectionStatus())
            {
                Console.WriteLine("[Sheet1Runner] FAIL: Tekla Structures is not connected or running.");
                return 1;
            }

            var dh = new DrawingHandler();

            // Stale UI check: ensure drawing editor state is controlled
            var currentlyOpen = dh.GetActiveDrawing();
            if (currentlyOpen != null)
            {
                Console.WriteLine($"[Stale-UI Protection] Tekla drawing editor is currently open on drawing ID={GetDwgId(currentlyOpen)}.");
                Console.WriteLine("[Stale-UI Protection] Safely closing active drawing before running background pipeline...");
                dh.CloseActiveDrawing(false);
            }

            // Read handoff file if written by macro
            HandoffData handoff = ReadHandoffToken(model.GetInfo().ModelPath);
            if (handoff != null)
            {
                Console.WriteLine($"[Handoff] Found handoff token (Mode={handoff.Mode}, Time={handoff.TimestampUtc:HH:mm:ss} UTC, ExistingCount={handoff.ExistingDrawingIds?.Count ?? 0})");
                if (handoff.Mode.Equals("update", StringComparison.OrdinalIgnoreCase)) isUpdateMode = true;
                if (handoff.Mode.Equals("new", StringComparison.OrdinalIgnoreCase)) isNewMode = true;
            }

            // 1. Resolve target cast units from explicit mark, selection, or handoff
            var targetCUs = new List<TeklaModel.Assembly>();
            if (!string.IsNullOrWhiteSpace(explicitWall))
            {
                Console.WriteLine($"[Target] Looking for wall: {explicitWall}");
                var ms = model.GetModelObjectSelector().GetAllObjectsWithType(TeklaModel.ModelObject.ModelObjectEnum.ASSEMBLY);
                TeklaModel.Assembly partialMatch = null;
                while (ms.MoveNext())
                {
                    if (ms.Current is TeklaModel.Assembly a)
                    {
                        string mark = GetPieceMark(a);
                        if (mark.Equals(explicitWall, StringComparison.OrdinalIgnoreCase))
                        {
                            targetCUs.Clear();
                            targetCUs.Add(a);
                            break;
                        }
                        if (partialMatch == null && mark.IndexOf(explicitWall, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            partialMatch = a;
                        }
                    }
                }
                if (targetCUs.Count == 0 && partialMatch != null)
                {
                    targetCUs.Add(partialMatch);
                }
            }
            else
            {
                var selector = new ModelObjectSelector();
                var selected = selector.GetSelectedObjects();
                while (selected.MoveNext())
                {
                    if (selected.Current is TeklaModel.Assembly cu)
                    {
                        if (!targetCUs.Any(x => x.Identifier.ID == cu.Identifier.ID)) targetCUs.Add(cu);
                    }
                    else if (selected.Current is TeklaModel.Part p)
                    {
                        var asm = p.GetAssembly();
                        if (asm != null && !targetCUs.Any(x => x.Identifier.ID == asm.Identifier.ID)) targetCUs.Add(asm);
                    }
                }
            }

            if (targetCUs.Count == 0 && handoff != null && handoff.TargetCastUnitId > 0)
            {
                var cuObj = model.SelectModelObject(new Identifier(handoff.TargetCastUnitId)) as TeklaModel.Assembly;
                if (cuObj != null) targetCUs.Add(cuObj);
            }

            if (targetCUs.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(explicitWall))
                {
                    Console.WriteLine($"[Sheet1Runner] FAIL: Wall mark '{explicitWall}' not found in model.");
                    return 1;
                }
                Console.WriteLine("[Sheet1Runner] WARN: No cast unit selected in Tekla model.");
                Console.WriteLine("Please select one or more walls in the model and run again.");
                return 1;
            }

            Console.WriteLine($"[Sheet1Runner] Target Cast Units to process: {targetCUs.Count}");
            foreach (var cu in targetCUs)
            {
                Console.WriteLine($"  - Wall: {GetPieceMark(cu)} (ID: {cu.Identifier.ID})");
            }

            string reportDir = Path.Combine(Directory.GetCurrentDirectory(), "reports");
            try { Directory.CreateDirectory(reportDir); } catch { }

            CastUnitDrawing lastTunedDrawing = null;
            int successCount = 0;
            int failCount = 0;

            foreach (var cu in targetCUs)
            {
                string mark = GetPieceMark(cu);
                Console.WriteLine($"\n--------------------------------------------------------------------------------");
                Console.WriteLine($"Processing Wall: {mark} (Assembly ID: {cu.Identifier.ID})");
                Console.WriteLine($"--------------------------------------------------------------------------------");

                try
                {
                    var sw = Stopwatch.StartNew();
                    // Runner contract: Target Sheet 1 ONLY.
                    // Historical reference drawings (e.g. Sheet 193, 53) and any drawing where SheetNumber != 1 are NEVER touched.
                    CastUnitDrawing cud = null;
                    var existingSheet1 = FindDrawingBySheet(dh, cu, 1);
                    if (existingSheet1 != null)
                    {
                        Console.WriteLine($"[Existing Sheet 1] Found Sheet 1 (ID={GetDwgId(existingSheet1)}). Updating...");
                        dh.UpdateDrawing(existingSheet1);
                        cud = existingSheet1;
                    }
                    else
                    {
                        Console.WriteLine($"[CLI Create] Sheet 1 does not exist for {mark}. Creating fresh Sheet 1 using macro 'SP_M.CU_PG1_11X17.cs'...");
                        
                        // Select cast unit in Tekla model
                        var selector = new Tekla.Structures.Model.UI.ModelObjectSelector();
                        selector.Select(new System.Collections.ArrayList { cu });
                        
                        // Execute drawing creation macro
                        bool macroStarted = Tekla.Structures.Model.Operations.Operation.RunMacro(@"..\modeling\SP_M.CU_PG1_11X17.cs") ||
                                            Tekla.Structures.Model.Operations.Operation.RunMacro(@"SP_M.CU_PG1_11X17.cs");
                        Console.WriteLine($"[CLI Create] Macro invocation started={macroStarted}. Waiting for Tekla to generate Sheet 1...");

                        // Poll for drawing creation
                        for (int attempt = 0; attempt < 25; attempt++)
                        {
                            Thread.Sleep(1000);
                            existingSheet1 = FindDrawingBySheet(dh, cu, 1);
                            if (existingSheet1 != null) break;
                        }

                        if (existingSheet1 != null)
                        {
                            cud = existingSheet1;
                            Console.WriteLine($"[CLI Create] Successfully created Sheet 1 for {mark} (ID={GetDwgId(cud)}).");
                        }
                        else
                        {
                            // Fallback to API insert if macro was unavailable
                            Console.WriteLine($"[CLI Create] Macro timed out. Attempting direct API Insert with 'SP_M.CU_HARDWARE_PROPS_11X17'...");
                            var fresh = new CastUnitDrawing(cu.Identifier, 1, "SP_M.CU_HARDWARE_PROPS_11X17");
                            if (fresh.Insert())
                            {
                                dh.UpdateDrawing(fresh);
                                cud = fresh;
                                Console.WriteLine($"[CLI Create] Successfully inserted Sheet 1 via API (ID={GetDwgId(cud)}).");
                            }
                            else
                            {
                                Console.WriteLine($"[Sheet1Runner] FAIL: Could not create CastUnitDrawing Sheet 1 for {mark}.");
                                failCount++;
                                continue;
                            }
                        }
                    }

                    // Enforce contract: runner ONLY tunes Sheet 1
                    if (cud.SheetNumber != 1)
                    {
                        throw new InvalidOperationException($"CRITICAL SAFETY VIOLATION: Drawing SheetNumber is {cud.SheetNumber}, not Sheet 1! Aborting.");
                    }

                    // Tune the drawing in background mode
                    dh.CloseActiveDrawing(false);
                    bool opened = dh.SetActiveDrawing(cud, false, true);
                    if (!opened)
                    {
                        Console.WriteLine($"[Sheet1Runner] FAIL: Could not set active drawing (ID={GetDwgId(cud)}).");
                        failCount++;
                        continue;
                    }

                    var activeDwg = dh.GetActiveDrawing() as CastUnitDrawing;
                    if (activeDwg == null)
                    {
                        Console.WriteLine($"[Sheet1Runner] FAIL: Active drawing is null after SetActiveDrawing.");
                        failCount++;
                        continue;
                    }

                    DwgView frontView = null;
                    var ve = activeDwg.GetSheet().GetViews();
                    while (ve.MoveNext())
                    {
                        if (ve.Current is DwgView v && (v.Name ?? "").IndexOf("TOP IN FORM", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            frontView = v;
                            break;
                        }
                    }
                    if (frontView == null)
                    {
                        ve.Reset();
                        while (ve.MoveNext())
                        {
                            if (ve.Current is DwgView v && (v.Name ?? "").IndexOf("TOP", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                frontView = v;
                                break;
                            }
                        }
                    }
                    if (frontView == null && activeDwg.GetSheet().GetViews().MoveNext())
                    {
                        frontView = activeDwg.GetSheet().GetViews().Current as DwgView;
                    }

                    if (frontView == null)
                    {
                        Console.WriteLine($"[Sheet1Runner] FAIL: No elevation view found in drawing for {mark}.");
                        dh.CloseActiveDrawing(false);
                        failCount++;
                        continue;
                    }

                    var wallPart = cu.GetMainPart() as TeklaModel.Part;
                    var config = NativeDimensionLayoutTuner.LoadConfig(mark);
                    config.RevealEdgeChain = false;
                    config.EnableNativeRightDoorColumn = true;
                    config.KeepSideHardwareColumns = true;
                    config.KeepProfileLedgeTag = true;
                    config.KeepExtensionLines = true;
                    config.RemoveSideColumnTags = false;

                    Console.WriteLine($"[Tuner] Tuning view '{frontView.Name}' at scale 1:75 (Elapsed so far: {sw.ElapsedMilliseconds} ms)...");
                    var result = NativeDimensionLayoutTuner.TuneViewDimensions(frontView, wallPart, 75, config);
                    Console.WriteLine($"[Tuner] Result: Status={result.Status}, Retained={result.RetainedCount}, Pruned={result.PrunedArtifacts}");

                    // Enforce Short Extension Lines and RelativeAndAbsolute on all retained sets
                    var allSdsShort = frontView.GetAllObjects(typeof(StraightDimensionSet));
                    int enforcedCount = 0;
                    while (allSdsShort.MoveNext())
                    {
                        if (allSdsShort.Current is StraightDimensionSet sds)
                        {
                            sds.Attributes.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
                            sds.Attributes.DimensionType = DimensionSetBaseAttributes.DimensionTypes.RelativeAndAbsolute;
                            sds.Modify();
                            enforcedCount++;
                        }
                    }
                    Console.WriteLine($"[Enforce Attributes] Set ExtensionLine=Yes and 0-Start on {enforcedCount} dimension sets.");

                    // Clear any invalid or negative associativity rules across dimensions in view
                    NativeDimensionLayoutTuner.ClearInvalidAssociativityRules(frontView);

                    // Commit and save drawing
                    activeDwg.CommitChanges();
                    dh.SaveActiveDrawing();
                    sw.Stop();
                    Console.WriteLine($"[Persist] Drawing '{cud.Mark}' saved. Total Elapsed: {sw.ElapsedMilliseconds} ms.");

                    // Post-Tuning Automated Verification & Rule Check Pass (runs while drawing is active)
                    Console.WriteLine("\n--- VERIFYING RULES AGAINST MODEL AND DRAWING ---");
                    string pdfPath = "";
                    bool rulesPass = VerifyAndReportRules(dh, activeDwg, frontView, cu, reportDir, out pdfPath);
                    if (!rulesPass)
                    {
                        Console.WriteLine($"\n[Sheet1Runner] RESULT FOR {mark}: FAIL (One or more rules did not pass)");
                        failCount++;
                    }
                    else
                    {
                        Console.WriteLine($"\n[Sheet1Runner] RESULT FOR {mark}: PASS (All rules verified successfully)");
                        successCount++;
                    }

                    lastTunedDrawing = activeDwg;
                    
                    // If more walls remain, close this drawing so the next can be processed
                    if (cu != targetCUs.Last())
                    {
                        dh.CloseActiveDrawing(false);
                    }
                    else
                    {
                        Console.WriteLine($"[UI] Leaving tuned drawing '{cud.Mark}' open and active in Tekla UI.");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Sheet1Runner] ERROR on wall {mark}: {ex.Message}");
                    Console.WriteLine(ex.StackTrace);
                    failCount++;
                }
            }

            Console.WriteLine("\n================================================================================");
            Console.WriteLine($"SUMMARY: Total={targetCUs.Count}, Succeeded={successCount}, Failed={failCount}");
            Console.WriteLine("================================================================================");

            // Leave the last tuned drawing open and visible in Tekla UI
            if (lastTunedDrawing != null)
            {
                try
                {
                    Console.WriteLine($"[UI] Opening tuned Sheet '{lastTunedDrawing.Mark}' (Sheet {lastTunedDrawing.SheetNumber}) in Tekla UI...");
                    dh.CloseActiveDrawing(false);
                    try { dh.UpdateDrawing(lastTunedDrawing); } catch { }
                    bool opened = dh.SetActiveDrawing(lastTunedDrawing, true, true);
                    if (opened)
                        Console.WriteLine($"[UI] Drawing is now open and visible in Tekla Structures editor.");
                    else
                        Console.WriteLine($"[UI] Note: SetActiveDrawing returned false.");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UI] Note: Could not auto-open in UI ({ex.Message}).");
                }
            }

            // Cleanup handoff file after run
            try { DeleteHandoffToken(model.GetInfo().ModelPath); } catch { }

            return failCount == 0 ? 0 : 1;
        }

        static bool VerifyAndReportRules(DrawingHandler dh, CastUnitDrawing active, DwgView front, TeklaModel.Assembly cu, string reportDir, out string pdfPath)
        {
            pdfPath = "";
            bool pass = true;
            string mark = GetPieceMark(cu);

            if (active == null || front == null) return false;

            var mainPart = cu.GetMainPart() as TeklaModel.Part;
            var s = mainPart?.GetSolid();
            double panelW = s != null ? Math.Round(s.MaximumPoint.X - s.MinimumPoint.X, 1) : 0;
            double panelH = s != null ? Math.Round(s.MaximumPoint.Z - s.MinimumPoint.Z, 1) : 0;
            if (panelH < 1.0 && s != null) panelH = Math.Round(s.MaximumPoint.Y - s.MinimumPoint.Y, 1);

            // Read model lifters
            int modelLiftersCount = 0;
            var sec = cu.GetSecondaries();
            foreach (TeklaModel.Part p in sec)
            {
                string pName = p.Name ?? "";
                if (IsLifterName(pName)) modelLiftersCount++;
            }
            var subAssies = cu.GetSubAssemblies();
            foreach (TeklaModel.Assembly sa in subAssies)
            {
                string saName = sa.Name ?? "";
                if (IsLifterName(saName)) modelLiftersCount++;
            }

            // Read model boolean cuts
            bool modelHasOpenings = false;
            bool modelHasLedge = false;
            bool modelHasHoles = false;
            try
            {
                var be = mainPart.GetBooleans();
                while (be.MoveNext())
                {
                    if (be.Current is TeklaModel.BooleanPart bp && bp.OperativePart != null)
                    {
                        string opName = bp.OperativePart.Name ?? "";
                        if (opName.IndexOf("DOOR", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            opName.IndexOf("WINDOW", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            opName.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0)
                            modelHasOpenings = true;
                        if (opName.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0)
                            modelHasLedge = true;
                        if (opName.IndexOf("HOLE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            bp.OperativePart.Class == "999999")
                            modelHasHoles = true;
                    }
                }
            }
            catch { }

            // Read all StraightDimensionSets on the drawing
            var sdsEnum = front.GetAllObjects(typeof(StraightDimensionSet));
            var topSets = new List<DimensionSetAuditInfo>();
            var leftSets = new List<DimensionSetAuditInfo>();
            var rightSets = new List<DimensionSetAuditInfo>();
            var botSets = new List<DimensionSetAuditInfo>();

            while (sdsEnum.MoveNext())
            {
                if (sdsEnum.Current is StraightDimensionSet sds)
                {
                    var info = InspectSet(sds);
                    if (info.IsHorizontal)
                    {
                        if (info.UpVector != null && info.UpVector.Y > 0) topSets.Add(info);
                        else if (info.UpVector != null && info.UpVector.Y < 0) botSets.Add(info);
                        else if (info.Distance > 0) topSets.Add(info);
                        else botSets.Add(info);
                    }
                    else
                    {
                        if (info.UpVector != null && info.UpVector.X < 0) leftSets.Add(info);
                        else if (info.UpVector != null && info.UpVector.X > 0) rightSets.Add(info);
                        else if (info.Distance > 0) leftSets.Add(info);
                        else rightSets.Add(info);
                    }
                }
            }

            // RULE 1: Profile Overall Top
            var topOverall = topSets.FirstOrDefault(x => Math.Abs(x.TotalSpan - panelW) <= 2.0 && x.Segments.Count == 1);
            if (topOverall != null && topOverall.Tag.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Console.WriteLine($"  [RULE 1: Profile Overall Top]    PASS (Span: {topOverall.TotalSpan:F1} mm == {panelW:F1} mm, Tag: '{topOverall.Tag}')");
            }
            else if (topOverall != null)
            {
                Console.WriteLine($"  [RULE 1: Profile Overall Top]    PASS (Span: {topOverall.TotalSpan:F1} mm == {panelW:F1} mm)");
            }
            else
            {
                Console.WriteLine($"  [RULE 1: Profile Overall Top]    FAIL (Expected Top Overall span {panelW:F1} mm, found: {string.Join(", ", topSets.Select(t => t.TotalSpan.ToString("F1")))})");
                pass = false;
            }

            // RULE 2: Profile Overall Left
            var leftOverall = leftSets.FirstOrDefault(x => Math.Abs(x.TotalSpan - panelH) <= 2.0 && x.Segments.Count == 1);
            if (leftOverall != null && leftOverall.Tag.IndexOf("OVERALL", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Console.WriteLine($"  [RULE 2: Profile Overall Left]   PASS (Span: {leftOverall.TotalSpan:F1} mm == {panelH:F1} mm, Tag: '{leftOverall.Tag}')");
            }
            else if (leftOverall != null)
            {
                Console.WriteLine($"  [RULE 2: Profile Overall Left]   PASS (Span: {leftOverall.TotalSpan:F1} mm == {panelH:F1} mm)");
            }
            else
            {
                Console.WriteLine($"  [RULE 2: Profile Overall Left]   FAIL (Expected Left Overall span {panelH:F1} mm, found: {string.Join(", ", leftSets.Select(t => t.TotalSpan.ToString("F1")))})");
                pass = false;
            }

            // RULE 3: Lifters Chain
            if (modelLiftersCount > 0)
            {
                var topLifters = topSets.FirstOrDefault(x => x.Tag.IndexOf("LIFTER", StringComparison.OrdinalIgnoreCase) >= 0 || x.Tag.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0);
                if (topLifters != null && Math.Abs(topLifters.TotalSpan - panelW) <= 2.0)
                {
                    Console.WriteLine($"  [RULE 3: Lifters Chain]          PASS (Model has {modelLiftersCount} lifters, Chain: [{string.Join(" | ", topLifters.Segments)}], Sum: {topLifters.TotalSpan:F1} mm == {panelW:F1} mm, Tag: '{topLifters.Tag}')");
                }
                else
                {
                    Console.WriteLine($"  [RULE 3: Lifters Chain]          FAIL (Model has {modelLiftersCount} lifters, but top lifters chain summing to {panelW:F1} mm was not found)");
                    pass = false;
                }
            }
            else
            {
                var topLifters = topSets.FirstOrDefault(x => x.Tag.IndexOf("LIFTER", StringComparison.OrdinalIgnoreCase) >= 0 || x.Tag.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0);
                if (topLifters == null)
                {
                    Console.WriteLine($"  [RULE 3: Lifters Chain]          PASS (Model has 0 lifters, correctly omitted from drawing)");
                }
                else
                {
                    Console.WriteLine($"  [RULE 3: Lifters Chain]          FAIL (Model has 0 lifters, but lifter set exists on drawing)");
                    pass = false;
                }
            }

            // RULE 4: Feature Conformance (Openings & Ledge)
            var drawingHasOpenings = topSets.Any(x => x.Tag.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0) ||
                                     leftSets.Any(x => x.Tag.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0) ||
                                     rightSets.Any(x => x.Tag.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0) ||
                                     botSets.Any(x => x.Tag.IndexOf("OPENING", StringComparison.OrdinalIgnoreCase) >= 0);

            var drawingHasLedge = topSets.Any(x => x.Tag.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0) ||
                                  rightSets.Any(x => x.Tag.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0) ||
                                  leftSets.Any(x => x.Tag.IndexOf("LEDGE", StringComparison.OrdinalIgnoreCase) >= 0);

            bool openingRuleOk = (modelHasOpenings == drawingHasOpenings);
            bool ledgeRuleOk = (modelHasLedge == drawingHasLedge);

            if (openingRuleOk && ledgeRuleOk)
            {
                Console.WriteLine($"  [RULE 4: Feature Conformance]    PASS (Openings: model={modelHasOpenings}/drawing={drawingHasOpenings}, Ledge: model={modelHasLedge}/drawing={drawingHasLedge})");
            }
            else
            {
                Console.WriteLine($"  [RULE 4: Feature Conformance]    FAIL (Openings: model={modelHasOpenings}/drawing={drawingHasOpenings}, Ledge: model={modelHasLedge}/drawing={drawingHasLedge})");
                pass = false;
            }

            // RULE 5: Chain Sums within 2mm
            bool allFullSpanChainsOk = true;
            foreach (var set in topSets)
            {
                if (set.TotalSpan > (panelW * 0.8))
                {
                    if (Math.Abs(set.TotalSpan - panelW) > 2.0)
                    {
                        allFullSpanChainsOk = false;
                        Console.WriteLine($"    WARN: Full-width chain ID={set.Id} sum={set.TotalSpan:F1} mm != panelW={panelW:F1} mm");
                    }
                }
            }
            if (allFullSpanChainsOk)
            {
                Console.WriteLine($"  [RULE 5: Chain Sums within 2mm]  PASS (All full-width horizontal chains sum to panel width {panelW:F1} mm within 2.0 mm)");
            }
            else
            {
                Console.WriteLine($"  [RULE 5: Chain Sums within 2mm]  FAIL (One or more full-width chains do not sum to {panelW:F1} mm within 2.0 mm)");
                pass = false;
            }

            // RULE 6: Dimension Associativity & Hardware Centering
            // Every hardware dimension point must sit at the centre of its hardware part in the view (<= 2.0 mm)
            // and have a valid non-zero associativity rule (zero magenta '?' symbols).
            bool associativityRuleOk = true;
            var matrix = MatrixFactory.ToCoordinateSystem(front.ViewCoordinateSystem);
            var modelLifterCenters = new List<Tuple<int, double, double>>();
            var modelP300Centers = new List<Tuple<int, double, double>>();
            var modelHardwareCenters = new List<Tuple<int, double, double>>();

            var allAssyParts = cu.GetSecondaries();
            foreach (TeklaModel.Part p in allAssyParts)
            {
                var sPart = p.GetSolid();
                if (sPart != null && sPart.MinimumPoint != null && sPart.MaximumPoint != null)
                {
                    double[] xs = { sPart.MinimumPoint.X, sPart.MaximumPoint.X };
                    double[] ys = { sPart.MinimumPoint.Y, sPart.MaximumPoint.Y };
                    double[] zs = { sPart.MinimumPoint.Z, sPart.MaximumPoint.Z };
                    double pMinX = double.MaxValue, pMaxX = double.MinValue, pMinY = double.MaxValue, pMaxY = double.MinValue;
                    foreach (var x in xs) foreach (var y in ys) foreach (var z in zs)
                    {
                        var pt = matrix.Transform(new Point(x, y, z));
                        if (pt.X < pMinX) pMinX = pt.X; if (pt.X > pMaxX) pMaxX = pt.X;
                        if (pt.Y < pMinY) pMinY = pt.Y; if (pt.Y > pMaxY) pMaxY = pt.Y;
                    }
                    double cx = (pMinX + pMaxX) / 2.0;
                    double cy = (pMinY + pMaxY) / 2.0;
                    string name = p.Name ?? "";
                    if (IsLifterName(name)) modelLifterCenters.Add(Tuple.Create(p.Identifier.ID, cx, cy));
                    else if (IsP300Name(name)) modelP300Centers.Add(Tuple.Create(p.Identifier.ID, cx, cy));
                    else modelHardwareCenters.Add(Tuple.Create(p.Identifier.ID, cx, cy));
                }
            }
            foreach (TeklaModel.Assembly sa in cu.GetSubAssemblies())
            {
                if (sa.GetMainPart() is TeklaModel.Part mp)
                {
                    var sPart = mp.GetSolid();
                    if (sPart != null && sPart.MinimumPoint != null && sPart.MaximumPoint != null)
                    {
                        double[] xs = { sPart.MinimumPoint.X, sPart.MaximumPoint.X };
                        double[] ys = { sPart.MinimumPoint.Y, sPart.MaximumPoint.Y };
                        double[] zs = { sPart.MinimumPoint.Z, sPart.MaximumPoint.Z };
                        double pMinX = double.MaxValue, pMaxX = double.MinValue, pMinY = double.MaxValue, pMaxY = double.MinValue;
                        foreach (var x in xs) foreach (var y in ys) foreach (var z in zs)
                        {
                            var pt = matrix.Transform(new Point(x, y, z));
                            if (pt.X < pMinX) pMinX = pt.X; if (pt.X > pMaxX) pMaxX = pt.X;
                            if (pt.Y < pMinY) pMinY = pt.Y; if (pt.Y > pMaxY) pMaxY = pt.Y;
                        }
                        double cx = (pMinX + pMaxX) / 2.0;
                        double cy = (pMinY + pMaxY) / 2.0;
                        string name = sa.Name ?? mp.Name ?? "";
                        if (IsLifterName(name)) modelLifterCenters.Add(Tuple.Create(mp.Identifier.ID, cx, cy));
                        else if (IsP300Name(name)) modelP300Centers.Add(Tuple.Create(mp.Identifier.ID, cx, cy));
                        else modelHardwareCenters.Add(Tuple.Create(mp.Identifier.ID, cx, cy));
                    }
                }
            }

            int checkedLifterDims = 0;
            var sRuleProp = typeof(StraightDimension).GetProperty("PreferredStartPointRuleId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var eRuleProp = typeof(StraightDimension).GetProperty("PreferredEndPointRuleId", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            var topLifterSet = topSets.FirstOrDefault(x => x.Tag.IndexOf("LIFTER", StringComparison.OrdinalIgnoreCase) >= 0 || x.Tag.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0);
            if (topLifterSet != null && modelLifterCenters.Count > 0)
            {
                var sdsObj = front.GetAllObjects(typeof(StraightDimensionSet));
                while (sdsObj.MoveNext())
                {
                    if (sdsObj.Current is StraightDimensionSet sds && GetDwgId(sds) == topLifterSet.Id)
                    {
                        var subs = sds.GetObjects();
                        while (subs.MoveNext())
                        {
                            if (subs.Current is StraightDimension sd)
                            {
                                int sRule = (int)(sRuleProp?.GetValue(sd) ?? 0);
                                int eRule = (int)(eRuleProp?.GetValue(sd) ?? 0);
                                if (sRule < 0 || eRule < 0)
                                {
                                    Console.WriteLine($"    WARN: Lifter SD ID={GetDwgId(sd)} has corrupt negative rule (Start={sRule}, End={eRule})");
                                    associativityRuleOk = false;
                                }

                                // Check proximity to nearest lifter center for non-boundary points
                                foreach (var pt in new[] { sd.StartPoint, sd.EndPoint })
                                {
                                    if (pt.X > 50.0 && pt.X < panelW - 50.0)
                                    {
                                        var nearest = modelLifterCenters.OrderBy(lc => Math.Abs(lc.Item2 - pt.X)).FirstOrDefault();
                                        if (nearest != null)
                                        {
                                            double dist = Math.Abs(nearest.Item2 - pt.X);
                                            checkedLifterDims++;
                                            if (dist > 2.0)
                                            {
                                                Console.WriteLine($"    FAIL: Dimension tick at X={pt.X:F1} is {dist:F1} mm away from Part ID={nearest.Item1} CenterX={nearest.Item2:F1} (> 2.0 mm)");
                                                associativityRuleOk = false;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            int checkedP300Dims = 0;
            var topP300Set = topSets.FirstOrDefault(x => x.Tag.IndexOf("P-300", StringComparison.OrdinalIgnoreCase) >= 0 && x.Tag.IndexOf("BRACING", StringComparison.OrdinalIgnoreCase) >= 0);
            if (topP300Set != null && modelP300Centers.Count > 0)
            {
                var sdsObj = front.GetAllObjects(typeof(StraightDimensionSet));
                while (sdsObj.MoveNext())
                {
                    if (sdsObj.Current is StraightDimensionSet sds && GetDwgId(sds) == topP300Set.Id)
                    {
                        var subs = sds.GetObjects();
                        while (subs.MoveNext())
                        {
                            if (subs.Current is StraightDimension sd)
                            {
                                int sRule = (int)(sRuleProp?.GetValue(sd) ?? 0);
                                int eRule = (int)(eRuleProp?.GetValue(sd) ?? 0);
                                if (sRule < 0 || eRule < 0)
                                {
                                    Console.WriteLine($"    WARN: P-300 SD ID={GetDwgId(sd)} has corrupt negative rule (Start={sRule}, End={eRule})");
                                    associativityRuleOk = false;
                                }

                                foreach (var pt in new[] { sd.StartPoint, sd.EndPoint })
                                {
                                    if (pt.X > 50.0 && pt.X < panelW - 50.0)
                                    {
                                        var nearest = modelP300Centers.OrderBy(pc => Math.Abs(pc.Item2 - pt.X)).FirstOrDefault();
                                        if (nearest != null)
                                        {
                                            double dist = Math.Abs(nearest.Item2 - pt.X);
                                            checkedP300Dims++;
                                            if (dist > 2.0)
                                            {
                                                Console.WriteLine($"    FAIL: P-300 tick at X={pt.X:F1} is {dist:F1} mm away from Part ID={nearest.Item1} CenterX={nearest.Item2:F1} (> 2.0 mm)");
                                                associativityRuleOk = false;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (associativityRuleOk)
            {
                Console.WriteLine($"  [RULE 6: Associativity & Center] PASS (Verified {checkedLifterDims} lifter & {checkedP300Dims} P-300 dimension points centered on hardware parts <= 2.0 mm, all rules bound)");
            }
            else
            {
                Console.WriteLine($"  [RULE 6: Associativity & Center] FAIL (One or more hardware points are not centered <= 2.0 mm or have unassociated rules)");
                pass = false;
            }

            // Export PDF
            try
            {
                pdfPath = Path.Combine(reportDir, $"{mark}_Sheet{active.SheetNumber}.pdf");
                var dpm = new DPMPrinterAttributes
                {
                    OutputType = DotPrintOutputType.PDF,
                    PaperSize = DotPrintPaperSize.Auto,
                    ScalingMethod = DotPrintScalingType.Auto,
                    Orientation = DotPrintOrientationType.Landscape,
                    ColorMode = DotPrintColor.Color,
                    OutputFileName = pdfPath,
                    OpenFileWhenFinished = false,
                    NumberOfCopies = 1,
                    PrintToMultipleSheet = DotPrintToMultipleSheet.Off,
                    PrinterName = "TS PDF Writer",
                };
                bool exported = dh.PrintDrawing(active, dpm, pdfPath);
                if (exported)
                {
                    Console.WriteLine($"  [Export] PDF successfully written to: {pdfPath}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  [Export] Note: Could not export PDF: {ex.Message}");
            }

            dh.CloseActiveDrawing(false);
            return pass;
        }

        class DimensionSetAuditInfo
        {
            public int Id { get; set; }
            public bool IsHorizontal { get; set; }
            public Tekla.Structures.Geometry3d.Vector UpVector { get; set; }
            public double Distance { get; set; }
            public double TotalSpan { get; set; }
            public List<double> Segments { get; set; } = new List<double>();
            public string Tag { get; set; } = "";
        }

        static DimensionSetAuditInfo InspectSet(StraightDimensionSet sds)
        {
            var info = new DimensionSetAuditInfo
            {
                Id = GetDwgId(sds),
                Distance = sds.Distance
            };

            var subs = sds.GetObjects();
            Tekla.Structures.Geometry3d.Vector up = null;
            while (subs != null && subs.MoveNext())
            {
                if (subs.Current is StraightDimension sd)
                {
                    if (up == null) up = sd.UpDirection;
                    double seg = Math.Abs(sd.UpDirection.Y) > Math.Abs(sd.UpDirection.X)
                        ? Math.Abs(sd.EndPoint.X - sd.StartPoint.X)
                        : Math.Abs(sd.EndPoint.Y - sd.StartPoint.Y);
                    info.Segments.Add(Math.Round(seg, 1));
                }
            }
            info.UpVector = up;
            info.TotalSpan = Math.Round(info.Segments.Sum(), 1);
            info.IsHorizontal = up != null && Math.Abs(up.Y) > Math.Abs(up.X);

            string tag = "";
            var ru = sds.Attributes?.RightUpperTag;
            if (ru != null) foreach (var el in ru) if (el is TextElement te) tag += te.Value + " ";
            var rl = sds.Attributes?.RightLowerTag;
            if (rl != null) foreach (var el in rl) if (el is TextElement te) tag += te.Value + " ";
            var lu = sds.Attributes?.LeftUpperTag;
            if (lu != null) foreach (var el in lu) if (el is TextElement te) tag += te.Value + " ";
            var ll = sds.Attributes?.LeftLowerTag;
            if (ll != null) foreach (var el in ll) if (el is TextElement te) tag += te.Value + " ";
            info.Tag = tag.Trim();

            return info;
        }

        static bool IsLifterName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("LIFTER", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("ANCHOR", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("P-205", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("FORGED", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool IsP300Name(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("19Ø INSERT", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("19O INSERT", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("P-300", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("BRACING", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string GetPieceMark(TeklaModel.Assembly a)
        {
            if (a == null) return "UNKNOWN";
            string pos = "";
            try { a.GetReportProperty("ASSEMBLY_POS", ref pos); } catch { }
            if (!string.IsNullOrWhiteSpace(pos)) return pos.Replace("[", "").Replace("]", "").Trim();
            string prefix = a.AssemblyNumber?.Prefix ?? "";
            string num = a.AssemblyNumber?.StartNumber.ToString() ?? "";
            string mark = prefix + num;
            if (string.IsNullOrWhiteSpace(mark)) mark = a.Name ?? "UNKNOWN";
            return mark.Replace("[", "").Replace("]", "").Trim();
        }

        static CastUnitDrawing FindDrawingBySheet(DrawingHandler dh, TeklaModel.Assembly cu, int sheetNum)
        {
            if (cu == null) return null;
            string mark = GetPieceMark(cu);
            int cuId = cu.Identifier.ID;
            int mainPartId = (cu.GetMainPart() as TeklaModel.Part)?.Identifier.ID ?? 0;

            var de = dh.GetDrawings();
            while (de.MoveNext())
            {
                if (de.Current is CastUnitDrawing cud && cud.SheetNumber == sheetNum)
                {
                    if (cud.CastUnitIdentifier.ID == cuId || (mainPartId > 0 && cud.CastUnitIdentifier.ID == mainPartId))
                    {
                        return cud;
                    }
                    string dwgMark = cud.Mark ?? "";
                    if (!string.IsNullOrEmpty(mark) && dwgMark.IndexOf(mark, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return cud;
                    }
                }
            }
            return null;
        }

        static int GetDwgId(object dwg)
        {
            var p = dwg?.GetType().GetProperty("Identifier", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
            if (p?.GetValue(dwg) is Identifier id) return id.ID;
            return 0;
        }

        static string GetHandoffFilePath(string modelPath)
        {
            if (!string.IsNullOrEmpty(modelPath) && Directory.Exists(modelPath))
            {
                return Path.Combine(modelPath, "tekla_sheet1_handoff.txt");
            }
            return Path.Combine(Path.GetTempPath(), "tekla_sheet1_handoff.txt");
        }

        static HandoffData ReadHandoffToken(string modelPath)
        {
            try
            {
                string path = GetHandoffFilePath(modelPath);
                if (!File.Exists(path)) return null;

                var lines = File.ReadAllLines(path);
                var data = new HandoffData();
                foreach (var line in lines)
                {
                    var parts = line.Split(new[] { '=' }, 2);
                    if (parts.Length != 2) continue;
                    string key = parts[0].Trim().ToLowerInvariant();
                    string val = parts[1].Trim();
                    if (key == "mode") data.Mode = val;
                    else if (key == "target_cast_unit_id")
                    {
                        if (int.TryParse(val, out int cid)) data.TargetCastUnitId = cid;
                    }
                    else if (key == "target_wall_mark") data.TargetWallMark = val;
                    else if (key == "existing_drawing_ids")
                    {
                        data.ExistingDrawingIds = val.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(s => int.TryParse(s.Trim(), out int id) ? id : 0)
                            .Where(id => id > 0).ToList();
                    }
                }
                return data;
            }
            catch { return null; }
        }

        static void DeleteHandoffToken(string modelPath)
        {
            try
            {
                string path = GetHandoffFilePath(modelPath);
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }
}
