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

## Later

- W10-26 and W10-47 (page 3 rebar sections; sectionsProps still uses hardware settings).
- Test on 5+ new walls, then a Tekla button.
- Bugs: `BookletPlan` PieceMark shortens W10-47 to W10; hardware count bug; collate script issues.

## Backups (do not delete)

- Model: `D:\TEKLA_BACKUP\Paisley_Exam_20261201_171501`, `AUTOSAVE_Paisley_20261201_172550`, `Paisley_Exam_20261202_101539_before_marktest`, `Paisley_Exam_20261202_123436_before_run2`.
- Code: `D:\Github\TeklaDrawings2D_backup_*`, latest `_20261202_1230_run2`.

All code changes on `feature1/tahseen` are uncommitted.
