# PROGRESS.md

Update this at the end of every session. Last update: 2026-12-03.

## Current state (W10-78 page 2)

Run 2 saved the page at about 12:41 on 2026-12-02 with RESULT PASS (43 kept chains, 6 outline dimensions).

- END 2: 7 correct chains. A-A: 17 chains (15 plus 2 x 10M-740). All views at 1:50.
- Elevation: 5 edge chains with Rev 2 spacings, 14 callouts.
- Section label reads "A - A".

## Done

1. `--create-only` regenerates pages 1-3 safely from the macros (after drawings were lost on 2026-12-01).
2. `--placing-chains`, `--placing-audit`, `--placing-plan` (read-only reports and dry run).
3. `--native-mark-test`: proved marks must be built in code; firm `.rm` presets cannot be loaded.
4. `--placing-run1`: deleted the 3 diagonal 10M-600 cut-view chains, set cut views to elevation scale.
5. `--placing-run2`: cut chains, edge chains with mark tags, callouts, A - A label.

## Decisions

- 2026-12-02: delete the 3 diagonal 10M-600 cut-view chains; keep the extra 10M-1830 elevation callout as REVIEW; edge chain label is the mark ("RB10M 0066 / x , 4 x").
- Keep-set rule: straight bar runs into the view (|z| >= 0.95) keep; |z| <= 0.05 delete; between is REVIEW.
- Edge chains only for bent bars wrapping through the thickness (span >= 50 mm, diameter < 20).

## Run 3 (ran 2026-12-02 13:48, page saved)

Run 3 saved W10-78 page 2. The reopen tag check failed only because it used old set indexes (order changes after reopen); fixed to find edge chains from a fresh plan. Dry run at 13:50 confirmed: tags in run 3 form, side push 0, no view moves. No backup was taken before run 3; latest backup is before run 2. Open: 4 callout leaders over 40 mm and 3 crossings (tips deep in the wall; Rev 2 puts some labels inside the door opening). Stripping, air and class are empty in the model.

Details:

`--placing-run3 --mark X --dry` first, then with `--backup-done`. Code: `PlacingRun3.cs`, pure rules `PlacingRun3Rules.cs` (offline test `run3_test` 22/22). Steps: edge tags as plain "x , N x" with the other tags cleared; side edge chains pushed to 30 mm; callouts re-placed on all four sides (leader limit 40 mm); "VIEW" dropped from captions; views moved inside the frame; GENERAL NOTES in the right column above the title block (weight and volume blank). Frame and column positions are layout-template constants in `SheetFrame`.

## Open issues in the Run 2 PDF (Run 3 targets)

1. Edge chain lower tag prints repeated text ("x , x , x , 10 x"). Clear the other preset tags or set all tags in code.
2. Top edge chains and the callout band go above the sheet border; left chains go past the left border. Move the elevation down/right, END 2 under it, A-A to the right.
3. Callouts crowded top-left, leaders up to 75 mm.
4. END 2 still captioned "VIEW END 2".
5. General notes missing.
6. MARK QTY not checked (needs Content Manager screenshot).

## 2026-12-03: W10-78 regenerated, Run 3 with A-A tags at the top

- The points test (2026-12-02) had been saved and left a magenta "?" chain, so page 2 was regenerated:
  - all 3 pages deleted, then `--create-only`, Run 1, Run 2 and Run 3, all PASS;
  - Run 3 saved at 15:26.
- The chain rebuild (step 1c) is report only. It must never run for real: Tekla loses the point association and prints "?".
- Moving the A-A tags from the left end to the right end also moves the dimension lines outward, by 6 to 28 mm on 8 chains. Run 3 now records each line before the flip, moves it back through the set Distance, and checks it.
- The dry run cannot see this, because it does not flip the tags.
- `--probe-selected --tag NAME` writes `probe_NAME.txt` with every property of the selected objects (for before/after diffs).
- Plan for the next steps: `C:\Users\fo\.claude\plans\breezy-shimmying-magpie-of-39eb9af3-5442-464c-9d21-affb0cec909d.md` (gaps B2-B10, probes, then W10-26, W10-175, then all walls).
- Backups: `D:\TEKLA_BACKUP\Paisley_Exam_20261203_125509_before_regen`, `_130303_after_create`, `_130502_before_run2`, `_130632_before_run3`, `_154329_after_run3`.
- `--probe-page --mark X` (read only, closes without saving) wrote `probe_page_W10-78.txt`. It found:
  - **Caption scale:** the cut-view caption scale is `TagsAttributes.TagA2` (SCALE property).
  - **Section symbol:** the section mark has `LeftSymbol.Shape = None` and the right one `SymbolShape8`.
  - **Chain points:** Run 2 chains have every point on the bar line and are linked to the Part and the Rebar, with no "?". So the "?" came from the Modify after the create, not from the create.
  - **Not exposed:** the layout name and the BOM table are not in the API.
- Rev 2 vs our page frame:
  - Rev 2 has one frame at 12.7 mm, and its column starts at 360.4.
  - Ours has an inner frame at 31.2 / 24.2, and the column starts at 347.4.
  - So our drawing area is 31 mm narrower and 23 mm shorter. This is a different layout; ask the user which layout Rev 2 used.
- Cut A is at x 2560 (middle of the wall). Rev 2's cut is at about x 2080, and with that cut the Rev 2 A-A chains match exactly (the view looks left). So the chain choice follows from the cut position. Where the cut goes is still to decide.
- Run 3 batch 1 (coded, not yet run):
  - even 9 mm pitch for the cut-view chains;
  - the scale removed from the cut-view captions;
  - the section symbol at both ends;
  - the callout frame on the first line only.

## Decisions 2026-12-03 (user)

- **Cut "A":** move it to where Rev 2 has it (about x 2080 on W10-78), through a general rule based on the geometry and openings, not a fixed number. The rule is still to be derived from W10-78, W10-26 and W10-175.
- **Face names on the elevation:**
  - SIDE A = left outer edge, SIDE B = right outer edge.
  - END 1 = top edge, END 2 = bottom edge.
  - SIDE C / D = opening jambs.
  - END 3 / 4 / 5 = opening sills and heads.
  - The older `PlacingModelRebuild.PlaceMeshFaceNames` and `FindWallOpenings` already hold a similar rule set (doors only: both jambs SIDE C, no head name), which can be reused.
- **GENERAL NOTES:** a framed table at the top of the column, as in Rev 2. This depends on the layout question: in our layout the BOM is at the top.
- **"x , 7 x" jamb edge chain:** goes outside the wall once the layout gives more width.
- **Weight and volume:** keep the model weight; volume blank plus REVIEW.
- **DRAWN BY / ENGINEER / DATE:** fill them from the project profile, `config/placing_profile.paisley.json`. The user-property names still have to be found: type a test value by hand, then run `--probe-selected`, which now lists the drawing's user properties.
- **Layout:** the name is still unknown (the user's answer had placeholders).
- Run 3 batch 2 (coded): END 2 chains at a 10 mm pitch, A-A at 8 mm; bar chains group two equal spaces.

## 2026-12-03 evening: batch 2 saved, Phase 1 started

- Run 3 batch 2 saved W10-78 page 2 at 17:47 (PASS). Backup before it: `D:\TEKLA_BACKUP\Paisley_Exam_20261203_174241_before_run3_batch2`.
  - Grouping two equal spaces moves dimension lines (first try 17:45 FAILED, A-A 18 mm wider, nothing saved). Grouping now runs first, and every line is moved back (up to 3 passes).
  - Callouts: the current placement is scored; labels also get spots within 6 mm of where they are (not on a bar). 0 overlaps, 2 crossings, 3 leaders over 40 mm.
- When the exe runs from `bind\Release
et48`, reports go to `bind\Release
et48\Export\...`.
- Phase 1 (plan file): 12.7 mm layout plus 3-zone view placement.
  - The frame now comes from `config/placing_profile.paisley.json` (`PlacingProfile.cs`). Today's values are the 31.2 mm layout.
  - The view layout snaps the elevation to the top-left; A-A is top-aligned and centred before the column; END 2 sits right under the elevation.
  - The layout name is not in the API. The user checks Drawing Properties > Layout; if a 12.7 mm layout exists, it gets saved into a model-folder copy of `SP_M.CU_REINFORCING_PLACING_PROPS_11X17`.
  - `--probe-page` now lists the cast unit and main part UDAs. The main part has ST_CONCCLASS F2, ST_COVER 25 mm and ST_STRIPPING 3500, yet the template notes table prints only MIN. COVER. Which UDAs the template reads is still unknown.
- Gaps seen in the 17:47 PDF:
  - END 2 top tags still print "5 x", not "x , 5 x";
  - the END 2 10M-3120 chain has extra points;
  - the A-A lower tags read "2 x".

## 2026-12-04: the layout already matches Rev 2 (print scale finding)

- The notes table run saved page 2 at 12:46 (PASS). Backup before it: `D:\TEKLA_BACKUP\Paisley_Exam_20261204_124226_before_notes_table`.
- Our PDFs print the sheet scaled 0.909 with a 19.65 / 12.65 mm offset; Rev 2 prints 1:1. Mapped back to the sheet, our layout (WETCAST / WETCAST_REINF_PLACING_METRIC) has the Rev 2 frame:
  - 12.7 mm frame;
  - column at 360.4;
  - title top 59.9;
  - same title rows.
- Only the top table differs: Rev 2 has GENERAL NOTES where ours has CAST_UNIT_REBAR_MESH_NOTE.
- The old `SheetFrame` constants (31.2 / 24.2 / 84.4 / 67.2) were print mm. They are now sheet mm (12.7 / 71.4 / 59.9), in `config/placing_profile.paisley.json` and as defaults.
- The view box bottom now goes down to the Tekla view frame bottom, where the caption prints. (12:46 PDF: END 2 sat on "TOP IN FORM 1:50".)
- The notes table is back at Rev 2 size: font 2.5, header 3.3, pads 1.5 / 1.9. Old tables at the print-mm place are found by label text or by a zone 20 mm wider.
- `scratchpad/sheetpdf.py` finds the print transform from the sheet edge and gives sheet mm.
- The user should print at 1:1 to compare with Rev 2.

## Later

- W10-26 and W10-47 (page 3 rebar sections; sectionsProps still uses hardware settings).
- Test on 5+ new walls, then a Tekla button.
- Bugs: `BookletPlan` PieceMark shortens W10-47 to W10; hardware count bug; collate script issues.

## Backups (do not delete)

- Model: `D:\TEKLA_BACKUP\Paisley_Exam_20261201_171501`, `AUTOSAVE_Paisley_20261201_172550`, `Paisley_Exam_20261202_101539_before_marktest`, `Paisley_Exam_20261202_123436_before_run2`.
- Code: `D:\Github\TeklaDrawings2D_backup_*`, latest `_20261202_1230_run2`.

All code changes on `feature1/tahseen` are uncommitted.

## 2026-12-04 17:13: cut "A" experiment (`--placing-cut-test`, never saves)

- The run passed: the cut moved from x 2560 to x 2080, and the page closed without saving.
- When the cut moves, Tekla keeps all 18 A-A sets and all 36 bars. Nothing in A-A updates by itself, so moving the cut alone changes nothing on the page.
- Rev 2 A-A labels (PyMuPDF, page 2), compared by length:
  - Rev 2 does have the 1990 (0133 / 0153), 740 (0154) and 1830 (0145) chains. The earlier "extra chains because of the cut" finding was wrong.
  - Rev 2 left side: 740, 15M-1990, 2570, 1830, 10M-5020, 15M-5020, 1430, 2440, plus one more 10M-1430 label at the far left.
  - Rev 2 right side: 2440, 740, 15M-5020, 1830, 2570, 10M-1990.
  - Our left side: 740 twice, 15M-2440, 15M-1990, 15M-5020, 10M-5020, 2570, 1830, 10M-1990, 1430.
  - Our right side: 15M-2440, 15M-1990, 15M-5020, 2570, 1830, 10M-1990, 1430.
- So the real difference is which side each chain goes on, and the duplicates. It is not where the cut is.
- Next: a read-only report of each A-A chain's side and its bars' face position, to find the rule for which side a chain goes on.
- Sweep of crossed bars per 10 mm cut interval: in `last_run.txt` of 17:13.
- 2026-12-04 side report (`SideReport` in the cut test, read only):
  - On our page, every A-A chain sits on its own bar's side: a bar on the +x face gets a RIGHT chain, a bar on the -x face gets a LEFT chain. That gives 8 LEFT + 9 RIGHT chains plus 1 outline set.
  - Rev 2's left side holds the +x bars, including 0156 (10M-5020, a bar on the +x face only). So **Rev 2's A-A looks the other way (it is mirrored)**: Rev 2 left = our right.
  - After mirroring, 14 of the 17 chains match by face.
  - Rev 2 has no chain for 0133 on +x and none for 0153 on -x. The -x 0062 (10M-1430) is drawn far out on the other side, at the left edge.
  - The rule for these 3 is not clear yet (0133 and 0153 sit at about the same height near the opening). Check W10-26 and W10-175 before writing a rule; REVIEW until then.

## 2026-12-07: user PDF (1:1) compared with Rev 2

- **The 2026-12-04 changes are lost.** The PDF still has the old unframed notes at x 349.5, and the model `.db1` was last saved 2026-12-03 18:50.
  - The 12-04 `.dg` files (12:46, 15:31) exist, but the drawing list points to the 17:47 version.
  - Run 3 has to be redone, then File > Save of the model.
- Matches Rev 2:
  - the BOM;
  - the top and right elevation chains;
  - the RB10M 0148 / 0073 edge chains;
  - the END 2 dimensions. Rev 2 also has "713 794 400 300 2266 647", so the earlier "extra points" finding was wrong.
  - the A-A chain lengths;
  - the notes values.
- Differs from Rev 2:
  - Face labels are missing: SIDE A, SIDE B, SIDE C x2, END 1, END 2.
  - The jamb chain (1284 / 320 / 5@360 / 71) should sit outside the left edge.
  - Bent-bar callouts: Rev 2 prints "RB10M 0072 T. & B." where ours prints "x 2".
  - The 10M-1830 callout is not in Rev 2.
  - END 2 tags: every Rev 2 tag is a plain "N x". Ours has "x , N x" on the bottom 4. The earlier note asking for "x , N x" was wrong.
  - END 2 chain order, from the view outward:
    - top: Rev 2 has 10M-3120, 15M-3120, 10M-2460;
    - bottom: Rev 2 has 10M-3370, 15M-3370, 10M-310, 10M-2460.
  - A-A: Rev 2 is mirrored and its cut is at about x 2050-2080. Its tags read "x , N x"; ours read "N x".
  - Title: Rev 2 has DRAWN BY SJN, ENGINEER HR, their dates and revision 2.
  - Top table: Rev 2 has GENERAL NOTES at the top and no MIN. COVER table.
- 2026-12-07 12:55: Run 3 was redone and passed. The page was saved and read back OK, and the model was saved at 12:56:03, after the drawing (12:55:42). The notes table is at 360.4..419.1 x 62.9..95.3 with 6 of 7 values (volume blank). Backup before the run: `D:\TEKLA_BACKUP\Paisley_Exam_20261207_124820_before_run3_redo`.
- 2026-12-07 Run 3 batch 3 (coded, built; offline `run3_test` 65/65 pass; not run yet):
  - 2b: an elevation edge chain whose line is inside the wall (the jamb chain) moves 10 mm past the outermost chain on its up side.
  - 2c: END view bar chains get a plain "N x" lower tag, where N is the shape count of the linked bars. Lines are put back afterwards.
  - 2d: bent-bar callouts with exactly one bar on each face (depth gap ≥ 20 mm) print "T. & B." instead of "x 2".
  - 2e: face names (`FaceNames` in `PlacingRun3Rules.cs`), placed from the main part outline and `FindWallOpenings` (now internal). Labels are 2.4 mm Arial and are placed by their box.
  - `ViewBox` allows 4 mm of text past the start of each chain (the END 2 "86" printed 1.3 mm over the frame).
  - `CheckAll` checks all four steps.
- Rev 2 A-A tags are mixed ("x , 2 x", "2 x , x", "2 x"), so they are left as they are.

### 2026-12-07 16:17 batch 3 dry run: PASS
- jamb chains: 0073 "x , 10 x" (inside the wall at 87.8) moves right to 118.7; 0148 "x , 7 x" (at 45.7) moves left to -40. Same sides as Rev 2.
- END 2 lower tags to "N x": 5, 8, 1, 1, 5, 8, 1. Same set as Rev 2.
- T. & B.: 4 callouts (0072 x2, 0074 x2). Same as Rev 2.
- face names: 6 planned (SIDE A/B, END 1/2, SIDE C x2). END 1/2 move 12 mm off cut A, which sits at the wall centre (51.2).
- backup: D:\TEKLA_BACKUP\Paisley_Exam_20261207_161858_before_run3_batch3 (model .db1 12:56:03)

### 2026-12-07 18:41 batch 3 real run: FAIL (nothing saved, drawing closed without saving)
- Tags, jamb chains, END 2 "N x", T. & B. and face names all applied and checked ok; the callout step then failed: "callout labels would overlap (2)".
- Cause 1: the 0073 jamb chain went 10 mm past the right **height dimension** (108.7, 6 mm off the wall) to 118.7, right on the three right callouts (0030, 0153, 0133 at ~120). Fix: only bar chains count as "outermost"; with no bar chain on that side the jamb goes to the first side slot (edge + 30 = 132.4), same as the left 0148 at -30. Rule `TagRules.JambTarget`.
- Cause 2: the dry run did not see it. Dry callout plan now gets the jamb moves and the planned face-name boxes (`FaceNames.Box`, ~2.1 mm a character x 3.6) as obstacles.
- SIDE C labels overlap the current RB25M 0138 and RS10M 0062 callouts; the planner moves those.
- Build ok, run3_test 70/70. Backup 16:18 still valid (nothing saved since).

### 2026-12-07 18:45 dry run: FAIL (good catch, nothing changed)
- 0073 now goes to 132.4 (first slot). Dry plan now sees the face names: SIDE C hits RB25M 0138 and RS10M 0062; the full re-plan still left 1 overlap.
- Change: callouts that clash now (with the 0.8 mm pad) are re-planned alone, the others stay fixed; the better of that and the full re-plan is used. On a remaining overlap the log now names the pair ("OVERLAP ...").

### 2026-12-07 18:55 dry run: FAIL, cause found
- Last overlap: RB25M 0138 (tip 65.4,-27.8, inside the door) placed on chain 2 = the overall width outline dimension, line 6.3 mm under the wall. The below band (20 mm, rows to 13.25) had no row past that line (needs 13.85).
- Fix: above/below with no bar chain, the band widens to reach past an outline line (`RowPastOutline` 17 mm), so 0138 can sit under the overall dimension (Rev 2 also has 0138 under the wall).
- The log now names each obstacle and counts clear spots for a label that still overlaps.

### 2026-12-07 19:15 PDF check
- The 19:15 PDF is still the old page: batch 3 was only dry-run (19:04 PASS); no real run logged.
- The "Rev 2" the user sent is FOR FABRICATION\OLD (md5 e903..., END 2 "x , N x", mark 0075). User confirmed benchmark = FOR FABRICATION\P22-132.W10-78.Rev 2.pdf (md5 c329..., END 2 "N x", mark 0148). Batch 3 stays.
- Backup before the real run: D:\TEKLA_BACKUP\Paisley_Exam_20261207_192138_before_run3_batch3c

### 2026-12-07 19:22 batch 3 real run: PASS, drawing saved — model NOT yet saved (.db1 19:15:02)
- All step checks ok; REVIEW 2 leaders > 40 mm, 1 crossing.
- Rev 2 FOR FABRICATION page 2 right column: GENERAL NOTES at top (y 12.7..45), BOM under it, no MIN. COVER box. Ours: layout's MIN. COVER table on top, notes above the title block. Layout table; API cannot move it -> user decision (layout editor or leave).
- New read-only diff: scratchpad `diff_rev2.py` (self-check 0/0). Baseline on the 19:15 (pre-batch-3) PDF: drawing missing 35 / extra 45, column missing 7 / extra 4 (names, dates, rev, weight, volume). Some counts are text-split noise ("10M - " + "1990").

### 2026-12-08 Phase 1: 1:1 black-and-white PDF export by code
- Tekla 2026 `DPMPrinterAttributes` (reflection): PaperSize Auto/A0..A5 only, ScalingMethod Auto/Scale, ScaleFactor, ColorMode Color/BlackAndWhite/GreyScale; no pen table, no named settings. Pen widths come from `<user>_PdfPrintOptions.xml` (ours `fo_`: 153->0, 160->1, 162->2, GreyScale; Rev 2 `SP_11x17`: 153->3, 160/161/163/155->2, 162->5, 165->4, 164->1).
- Rev 2 measured: dims/rebar 0.2 mm, wall outline 0.3, frame/tables 0.5; annotations 9 pt (~2.4 mm), captions 12 / 11.25 pt, "1:50" 7.5 pt; ~9.1k dashed segments (ours 0.1/0.2 mm, 6.8 pt, ~5.2k).
- New `src/Drawings/PlacingPdf.cs`: `PdfPrint.OneToOne` (Scale 1, BlackAndWhite, Landscape, paper Auto) used by `DrawingGenerator.PrintToFile` and the post-processor print too; new read-only `--placing-pdf --mark <PIECE>` prints the placing page to `Export\pdf\<piece>_p<N>_<ts>.pdf`, closes without saving.
- Next: user saves the model, runs --placing-pdf; check 1:1, B&W, batch 3 items, line weights (pen table decision: user options file vs akit macro loading SP_11x17).

### 2026-12-08 --placing-pdf: no file from the API print
- 3 runs: PrintDrawing returned true for Scale/Auto x B&W/Color (incl. the 12-01 working Auto+Color), but no PDF was written anywhere (Export\pdf, Downloads, model folder). Tekla logs show nothing about printing. Drawing closed without saving; nothing changed.
- The 12-01 code-printed PDF (Export\CivilDrawings\new with macros\PDF\W10-78_-_2.pdf) was 457 x 305 mm (not 1:1).
- Decision proposed: print manually from Tekla's Print drawings dialog with SP_11x17 loaded (gives Rev 2 pens + 1:1); keep the API exporter for later (macro route). Move on to Phase 2 (text sizes, hidden lines).

### 2026-12-08 batch 4 step 1: text heights (coded, not run)
- Focus: drawing content first; PDF printing parked (manual print for now).
- `TextRules` (PlacingRun3Rules.cs): annotations 2.4 mm (Rev 2 9 pt), elevation caption 3.2, cut captions 3.0, scale line 2.0, section letters 3.2.
- `MarkFont()` in Run 2 and Run 3: 1.8 -> 2.4 mm.
- Run 3 step 2f `TextSizes`: every dimension set (text + 6 tags), every mark, view captions (TagA1/TagA2), section mark tags, all views; commit, re-read, check, put dimension lines back (up to 3 passes). In CheckAll too.
- Callout boxes: cap 26 x 7 grows by 2.4/1.8; a dry run scales the current boxes the same way.
- Build ok; run3_test 73/73 (project file recreated in the scratchpad).

### 2026-12-08 dry run 12:37: 11 overlaps with 2.4 mm callouts (fixed in code, not run)
- Cause: 2.4 mm callout boxes (18.6-22.9 x 9.7 mm) did not fit the 17.7 mm side gaps / 10.2 mm top gap, because the outline dimensions sat 6.3 mm off the wall, inside the bar chains.
- Fix (follows Rev 2: outline dims outermost): new Run 3 step 2b' `OutlineShifts`. On each side that has bar chains, the outline sets move to `TagRules.OutlineTarget` = outermost bar chain + 10 mm x (order+1). Commit, re-read, check; CheckAll adds "outline chains still inside the bar chains". The dry run feeds these moves to the callout planner and the view-layout width.
- SideFirstPaper unchanged. Build ok; run3_test 75/75.
- 13:34 dry run: RESULT PASS. 3 outline moves (left -6.3 to -50, right 108.7 to 142.4, top 41.1 to 79.3); text heights off: 34 sets, 14 marks, 3 captions, 1 section mark; callouts overlaps 0, crossings 1, longest 40.1 mm.
- Backup D:\TEKLA_BACKUP\Paisley_Exam_20261208_133526_before_run3_batch4a (model saved 12:17:11). Next: real run.
- 13:39 real run: RESULT FAIL at view layout, nothing saved (closed without saving). All steps before passed (outline ok, text heights ok, callouts overlaps 0 crossings 0, longest 40.5 mm). A-A section 140.5 mm wide was 0.1 mm short: the outline moves made the elevation 10 mm wider on the right, and the dry run only allowed for the left.
- Fix: `MinViewGap` 2 mm between the elevation and the section, used only when the 4 mm `ViewGap` leaves no room; the dry run now widens the elevation on the right too for a right outline move. run3_test 77/77, build ok.
- 13:43 real run: RESULT PASS, saved (drawing .dg 13:43:17), check after reopen ok (43 kept, 6 outline). Callouts overlaps 0, crossings 0, longest 40.5 mm (1 REVIEW over 40). A-A moved to x 217..357.5 (2 mm gap). Model .db1 still 12:17:11: File > Save pending.

### 2026-12-08 A-A step 1a: flip test (coded, not run)
- Model saved 13:51:20 after the 13:43 run 3.
- PDF 13:43 vs Rev 2: A-A tags at 2.4 mm collide at the 8 mm pitch and print 0.9 mm past the top frame (TagAllowance 20 is for 1.8 mm text); 17 bar chains vs Rev 2 15.
- `--placing-cut-test --mark X --flip` (never saves): swaps the section mark's left/right points, commits, logs the cut points and A-A view axes before/after and the full side report after; closes without saving.
- Agreed next (1b/1c, after the test): one chain per face for two marks with the same wall span (±5 mm) on both faces (larger bar on +x; then length, then position mark; REVIEW); CutChainPitch 9; TagAllowance x 2.4/1.8.
- 13:56 flip test: PASS, nothing saved. Tekla took the swapped cut points but A-A did not change (view axes x 0,-1,0 before and after, same 18 sets and sides). A real mirror needs a new section view (loses the macro chains): later, separate never-save test.
- 1b/1c (coded, not run): `PlacingPlanRules.FaceDuplicates` (cut views): two marks with one bar on each face over the same wall span (±5 mm) get one chain per face; order diameter, length, position mark; the first keeps +, the second keeps -. The plan marks the other chain DELETE (run 1 deletes it) and never ADDs it. W10-78: drop 0133 on + and 0153 on -, as Rev 2. CutChainPitch 8 -> 9. ViewBox tag room x 2.4/1.8. run3_test 79/79, build ok.
- Run order: --placing-plan (check 2 DELETE in A-A only), backup, --placing-run1, --placing-run3 --dry, --placing-run3.
- 17:33 --placing-plan: PASS. DELETE 2, both A-A (set 9 0133 +x, set 12 0153 -x); END 2 untouched (7 KEEP, 1 LEAVE); KEEP 41, LEAVE 6. Model saved 17:19. Backup D:\TEKLA_BACKUP\Paisley_Exam_20261208_173426_before_run1_aa15.
- 17:35 run 1: PASS, deleted A-A set 9 (0133 +x) and set 12 (0153 -x), saved, reopen check ok (keep 41, leave 6). A-A now 15 bar chains.
- 17:35 run 3 dry: PASS. 13 A-A chains to the 9 mm pitch (sides 13.2..58.2 / 13.2..67.2, narrower than before); A-A box top 271.4 with the bigger tag room, moved down 6.7 to 264.7; callouts overlaps 0, longest 38.5 mm. Backup D:\TEKLA_BACKUP\Paisley_Exam_20261208_173554_before_run3_aa15.
- 17:36 run 3: PASS, saved, reopen ok (41 kept, 6 outline). A-A 15 chains at 9 mm, x 219.5..357, top text at 18.5 mm from the sheet top (frame 12.7): inside. Callouts overlaps 0, crossings 0, longest 38.5 mm. Model .db1 still 17:19: File > Save pending.

### 2026-12-08 batch 4 step: hidden lines (report coded, not run)
- User saved the model after the 17:36 run.
- API (reflection, Tekla 2026): Part.PartAttributes DrawHiddenLines / DrawOwnHiddenLines / VisibleLines / HiddenLines / OwnHiddenLines; every ReinforcementBase attributes class has HideLinesHiddenByPart, HideLinesHiddenByReinforcement, VisibleLines, HiddenLines, ReinforcementVisibility, ReinforcementRepresentation.
- New read-only `--placing-hidden-report --mark X` (src/Drawings/PlacingHidden.cs): per view, parts and bars grouped by these settings; closes without saving. Fix comes after the user reviews it.
- 17:49 report run: FAIL 'Ambiguous match found' (Attributes is re-declared with new on the bar classes), nothing saved. Fixed: property looked up from the object's own type down to its bases (DeclaredOnly). Build ok.
- 17:51 report: PASS, nothing saved. All 3 views the same: parts DrawHiddenLines=True, DrawOwnHiddenLines=True (hidden SlashedLine); bars (26 groups + 10 singles per view) HideLinesHiddenByPart=False already, HideLinesHiddenByReinforcement=True, DoubleLine, visibility All.
- Dashed path items by view (PyMuPDF, ours 17:36 vs Rev 2): elevation 3121 vs 3460; END 2 1072 vs 2902; A-A 1118 vs 3017. So the gap is in the cut views. HideLinesHiddenByPart=false would change nothing; the lever is HideLinesHiddenByReinforcement (bars behind bars), proposed false on END 2 and A-A bars only.
- Run 3 step 2g `HiddenBars` (coded, built, not run): in every view but the elevation, bars with HideLinesHiddenByReinforcement=True set to false (reflection on the bar's own Attributes), commit, re-read, recheck, dimension lines put back (up to 3 passes); CheckAll adds 'cut-view bars still hide the bars behind them'. Expect 72 bars (36 END 2 + 36 A-A).
- 2026-12-09 10:27 dry run: PASS, 72 bars to change (36 A-A + 36 END 2), nothing else to move. Model saved 12-08 17:41. Backup D:\TEKLA_BACKUP\Paisley_Exam_20261209_102801_before_run3_hidden.
- 10:29 real run: PASS, saved, reopen ok; 72 bars changed, lines moved 0. PDF 10:3x: dashed items END 2 1072 -> 300, A-A 1118 -> 103; solid END 2 2508 -> 3938, A-A 3769 -> 4960 (Rev 2 END 2 2588 solid / 2902 dashed, A-A 4018 / 3017). Bars behind bars now print solid, not dashed. Visually A-A bars now solid like Rev 2; dash counts are not a reliable metric across printers (Rev 2 from another PDF writer). User to judge; revert = set True again (code) or backup _20261209_102801. Model .db1 still 12-08 17:41.
- User kept option A (bars behind bars shown) and saved the model.

### 2026-12-09 batch 4: callout edge band + END chain order (coded, not run)
- 10M-1830 (0145): no model rule tells it from 10M-740 (0154, same kind, Rev 2 keeps it). Left as is; REVIEW until W10-26 (LEVEL 10) / W10-47 (LEVEL 05) are compared.
- `PlacingRun3Rules.EdgeBand` 10 mm: a callout whose bar is within 10 mm (paper) of the wall top/bottom goes in that band (EdgeSide / InEdgeBand / EdgeSpots). A label outside its band counts as a mover, and the "keep current" check no longer keeps it. REVIEW if it still cannot go there.
- `EndChainOrder` (END views, not A-A): from the view outward, multi-bar chains first, then single bars; then smaller diameter, shorter bar, position mark. Matches Rev 2 W10-78 END 2 top and bottom. `RepackInOrder` applies it at the END pitch.
- run3_test 84/84, build ok.
- 11:19 dry run: PASS but the 2 edge-band movers (0138 bottom, 0128 10M-310 top) clashed when moved alone (overlaps 1), so the full re-plan won and moved most labels (2 leaders over 40: 45.1, 41.3). END 2 order ok: 10M chains stay innermost (4.6 mm), then 15M at 14.6, then the single bars (top 2460; bottom 310, 2460), as Rev 2.
- Fix: the partial plan grows in up to 3 rounds; labels the movers hit (box, leader through a box, crossing leaders) move with them. Build ok.
- 11:25 dry run: growth worked but 0128 into the top band pushed RB10M 0072 below with a 67.3 mm leader. Fix: edge-band moves are tried one at a time and kept only if they add no overlap, crossing or long leader (else the label stays, REVIEW); the full re-plan is used only when a few moves cannot clear the overlaps. Build ok.
- 11:29 dry run: PASS. Only 0138 moves (below, leader 19.1 mm); 0128 stays left (REVIEW: top band full); END 2 5 chains reordered; overlaps 0, crossings 0, longest 38.5 mm. Backup D:\TEKLA_BACKUP\Paisley_Exam_20261209_113021_before_run3_edge_end2.
- 11:34 real run: PASS, saved, reopen ok (41 kept, 6 outline). PDF: RB25M 0138 under the wall (leader 19 mm); END 2 in Rev 2 order (top 2460, 15M-3120, 10M-3120 | view | 10M-3370, 15M-3370, 310, 2460); 1 REVIEW (0128 top band full). Model .db1 still 11:18.
- User wants double-click on a chain to open "Rebar dimension mark" (native object), not "Straight dimension". Reflection again (Tekla 2026 Drawing.dll): no public type for a rebar dimension mark; only StraightDimensionSet / Mark / MarkSet. So the API cannot create or convert them; the only route is a UI macro (not tested). Proposed: user records one "Add rebar dimension mark" in Tekla's macro recorder and shares the .cs; then a never-save test.

### 2026-12-09 tag test (coded, not run)
- `--placing-tag-test --mark X [--keep-open]` (PlacingRun3.TagTest, never saves): (1) every dimension set: bars linked via GetRelatedObjects and the six tag contents; counts bar chains not linked. (2) every bar chain: a count written as text ("5 x", "x , 4 x", `TagRules.CountText`) becomes prefix text + PropertyElement(ReinforcementMarkPropertyElementTypes.Number()) + " x"; commit, read back. --keep-open leaves the page open unsaved to look at (close with Don't Save).
- Rebar dimension mark: user records one with the macro recorder and shares the .cs.
- 12:02 tag test (--keep-open): PASS. All 27 bar chains are linked to their bars (A-A 15/16, END 2 7/8, elevation 5/9; the rest outline), 0 unlinked. A-A lower tags were already live (macro preset: Space Prop() Space 'x'). Changed to live Number: 12 (END 2 7 'N x', elevation 5 'x , N x').
- The page was left open and the user did File > Save at 12:11: a drawing .dg was written 12:11:21, so the test tags are probably SAVED in W10-78 - 2. To check on screen. If the counts print right, Run 3 must accept Prop(Number) as done (else it rewrites text); if not, rerun Run 3 (rewrites the text tags) or restore backup _20261209_113021.
- After a Tekla restart (a stale TeklaStructures pid 29388 from 12-03 was running) the user printed the page: the live tags ARE saved and print wrong. Elevation: 'x , 4 x , x , x' (0066/0062), 'x , x , x , 10 x' (0073), 'x , x , 7 x' (0148). END 2: top '5 x' / '8 x' / '1 x' fine, bottom 'x , 5 x', 'x , 8 x', 'x , 1 x', 'x , 1 x'. So a Number property in a straight-dimension tag adds its own 'x ,' parts: not usable as built. A-A (macro preset Space Space Prop Space 'x' Space) prints right.
- Restore: Run 3 retags all edge chains ('x , N x' text) and END tags ('N x' text) every real run. Backup D:\TEKLA_BACKUP\Paisley_Exam_20261209_170704_before_run3_restore_tags.
- 17:13 dry run: FAIL, 8 callout overlaps (nothing saved). Tekla now reports the callout boxes 1.27x wider (22.4-28.1 x 11 mm) than before the restart (17.8-22.1) and than they print (RB10M 0072 18.7 mm). Tags: 5 edge chains read 'x ,  x' and 7 END 2 chains to 'N x' (both restored by the real run), 12 sets with text heights off (the test tags).
- Fix: callout width capped by `TextRules.LabelWidth(chars)` (0.78 x 2.4 mm per character + 2 mm frame), chars = max(position mark length, 10). Build ok.
- 17:16 dry run: FAIL, 2 overlaps. The 10-character cap made every box 20.7 mm, so short labels (10M - 600) grew and the current 0074 / 0030 pair counted as a clash.
- Fix: box width from the label text: `TextRules.TextWidth` (Arial advance widths, cap height 0.716 em, x0.98) + 2 mm (`LabelWidth`); the line is "10M - 2460" for a straight bar under 20M, else the position mark (`LabelLine`). Gives the pre-restart boxes: RB10M 0072 21.1, 10M - 600 16.8. run3_test 86/86 (project file recreated again: temp cleanup), build ok.
- 17:18 dry run: PASS but not taken: Tekla's mark height is also inflated (11 mm, capped 9.3, was 8.3), so the current page showed 5 false overlaps and 8 labels would move, 4 of them into the wall. Fix: `TextRules.LabelHeight(2)` = 8.3 mm caps the height too. Build ok.
- 17:20 dry run: PASS. Boxes 16.8-21.2 x 8.3 from the text; current callouts have 0 overlaps and stay (only 0128 REVIEW, top band full). 5 edge tags + 7 END 2 tags + 12 text heights to restore. Backup before the real run: D:\TEKLA_BACKUP\Paisley_Exam_20261209_170704_before_run3_restore_tags (model unchanged since 16:52).
- 17:26 real run: PASS, saved, reopen ok (41 kept, 6 outline); callouts 14, overlaps 0, longest 38.5 mm; 1 REVIEW (0128 top band full). PDF: tags restored (elevation 'x , 4 x' / 'x , 7 x' / 'x , 10 x', END 2 '5 x' / '8 x' / '1 x'), 0138 below the wall, END 2 in Rev 2 order. Model .db1 saved 17:27:51 (after the run).
- Next: user records one "Add rebar dimension mark" (SP_Rebar_Dimension_Mark_2021_LFT_Tag) macro, closes with Don't Save, copies the .cs to Export\; then a never-save macro test.

### 2026-12-09 native rebar dimension mark test (coded, not run)
- Tekla stock macro `Environments\common\macros\drawings\Create dimension marks for all rebars.cs` uses `akit.Callback("acmd_create_marks_selected", "RebarNewDimMark", "View_10 window_1")` on selected bars.
- `--placing-dimmark-test --mark X [--bar ID] [--keep-open]` (PlacingRun3.DimMarkTest, never saves): opens the placing page, selects ONE bar in the elevation (most shape points = bent, or --bar), writes a temp macro TE_RebarDimMarkTest.cs to model macros\modeling and \drawings (deleted after), runs it, logs drawing object types in the view before/after.
- Preset: no akit dialog name found for rebar dimension mark properties, so the mark uses what Tekla has loaded. User can load SP_Rebar_Dimension_Mark_2021_LFT_Tag in that dialog first. Build ok.
- 18:14 test: FAIL, RunMacro returned false for the bare name and ..\drawings\ (the model macros folder is not on Tekla's macro path; SP_M macros ran from METRIC_FIRM2021\macros\modeling). Bar 353424184 (RB10M 0072, 6 shape points) was selected ok; nothing created; page left open. Fix: temp macro written to every existing XS_MACRO_DIRECTORY / XS_FIRM\macros / model macros drawings+modeling folder (deleted after), tried by bare name, ..\drawings\ and absolute path; logs XS_MACRO_DIRECTORY. Build ok.
- 18:20 test: RunMacro started from the firm folder (XS_MACRO_DIRECTORY = METRIC_FIRM2021\macros\;...\bin\Env\Common\Macros\), finished in 0.5 s, but the view's object census did not change (FAIL). Temp macro files deleted. No macro error in the Tekla log. Either the command made nothing (window name 'View_10 window_1'?) or the API does not enumerate rebar dimension marks (no class for them). Next: user checks the open page on screen; if none, makes one by hand and runs --probe-selected on it.
- 12-10: screenshot of the open page: no new dimension on 0072, so the command made nothing. User cannot get the macro recorder to work; no screen-control tool in this session. Added `--stock` to the test: runs Tekla's stock macro body (select all drawing parts, acmd_create_marks_selected RebarNewDimMark, restore filter) on the whole page, never saves; also waits for IsMacroRunning to start (up to 10 s) and counts objects in every view. Build ok.
- 10:43 --stock test: macro started (IsMacroRunning never seen true in 10 s), census unchanged, FAIL. The API census may not list rebar dimension marks at all.
- Found the engineer's firm drawing macros in METRIC_FIRM2021\macros\drawings: SP_REBAR_GroupDIMS.cs uses the Tekla 2026 macro format: wpf.InvokeCommand Dimensions.RebarDimensionMarkProperties, rebar_dim_dial gr_dim_get_menu = SP_Rebar_Dimension_Mark_2021, gr_dim_get, dim_apply, dim_ok, then wpf.InvokeCommand Dimensions.AddRebarDimensionMark. SP_REBAR_FixDBLMarks_BySelection.cs uses dim_modify on selected marks.
- Test default now uses that body on the API-selected bar, preset `--preset` (default SP_Rebar_Dimension_Mark_2021_LFT_Tag). Build ok.
- 10:50 test (engineer macro body, preset LFT_Tag, bar 0072 selected by API): macro started, census unchanged (FAIL). The census cannot see rebar dimension marks, so the result is only visible on screen; AddRebarDimensionMark may also be waiting for picks. Asked user for a screenshot incl. the status bar prompt.
- User reran: no pick prompt, nothing on screen, so the macro commands never ran. Likely cause: the test deleted the temp macro 13 s after RunMacro, before Tekla compiled it (IsMacroRunning never true). Fix: the temp macro is kept (overwritten next run), wait for start up to 30 s. Build ok.
- 11:04 test (temp macro kept, 30 s wait): RunMacro True, IsMacroRunning never true, nothing on screen, no pick prompt. Correction: the .cs.dll files beside the firm macros are copies from 2026-08-19 (SP_M.CU_PG2 ran fine with no .dll), so a missing .dll does not prove the macro never ran.
- Why FAIL every time: (1) the PASS check counts API drawing objects and the API has no rebar dimension mark class, so it can never see one (log FAIL even if made); (2) on screen nothing appeared either, so RunMacro started from the exe while the drawing editor is open seems not to run the drawing commands (or AddRebarDimensionMark needs a UI selection/pick). Not proven which. Next: user runs TE_RebarDimMarkTest (or SP_REBAR_GroupDIMS) by hand from Applications & components on the open page to split (2).
