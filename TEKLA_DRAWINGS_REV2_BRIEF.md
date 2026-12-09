# TeklaDrawings2D — Engineer Rev 2 Parity & Automation Brief

Use this document as the single-source context in VS Code for aligning our Tekla Open API drawing automation (`TeklaExtractor`) with Engineer **Rev 2 (`FOR FABRICATION`)** precast drawings.

---

## 1. Core Goal
Whenever drawings are extracted through the codebase CLI/prompt, the generated PDFs must match **Engineer Rev 2** automatically (lines, weights, hidden lines, fonts/sizes, rebar chains, tags, callouts, face labels, notes, and title block) — without requiring manual Tekla UI workarounds (manual pen-table setup, manual saving/repacking, or single-wall tweaks).

Target progression:
1. **Tier 1 — Small Walls (3-Page Booklet, e.g., `W10-78`):**
   - Page 1: Hardware, Lifters, Outline, 3D View (`SP_M.CU_PG1_11X17.cs`)
   - Page 2: Combined Rebar Placing (**`TOP IN FORM` Elevation + `END 2` Plan + Section `A - A` + BOM + General Notes**) at `1:50`
   - Page 3: Reinforcing Bill of Materials & Bending Details (BBS shapes)
2. **Tier 2 — Medium Walls (4-Page Booklet, e.g., `W10-26`):**
   - Page 1: Hardware & 3D
   - Page 2: Mesh Elevation + BOM only
   - Page 3: Sections (`A - A`, `B - B`, `END 2` Plan)
   - Page 4: BBS Bending Details
3. **Tier 3 — Large Walls (5–6 Page Booklet, e.g., `W10-47`):**
   - Page 1: Hardware, Page 2: Mesh Elevation, Pages 3–4/5: Sections + Overflow, Final Page: BBS

---

## 2. Key Codebase Files & Architecture

### Disconnected Pipelines (Critical Gap)
Currently there are two separate paths in `src/`:
- **Main Batch Pipeline (`--civil-drawings`):** [`src/Civil/CivilDrawingBatchExtractor.cs`](src/Civil/CivilDrawingBatchExtractor.cs) calls the older `PrecastDimensionPostProcessor.CleanPlacing()` ([`PrecastDimensionPostProcessor.cs`](src/Drawings/PrecastDimensionPostProcessor.cs) + [`PlacingModelRebuild.cs`](src/Drawings/PlacingModelRebuild.cs)) and prints via [`src/Drawings/DrawingGenerator.cs`](src/Drawings/DrawingGenerator.cs).
- **New Rev 2 Pipeline (Standalone CLI flags in [`src/Program.cs`](src/Program.cs)):**
  - `--create-only --mark <PIECE>`: [`LocalDrawingMacroRunner.cs`](src/Drawings/LocalDrawingMacroRunner.cs) runs `SP_M.CU_PG1_11X17.cs`, `SP_M.CU_PG2_11X17.cs`, `SP_M.CU_PG3_11X17.cs`.
  - `--placing-run1`: [`PlacingRun1.cs`](src/Drawings/PlacingRun1.cs) deletes 45° diagonal `10M-600` cut-view chains and syncs cut-view scales to elevation scale.
  - `--placing-run2`: [`PlacingRun2.cs`](src/Drawings/PlacingRun2.cs) adds missing cut chains, elevation bent-bar edge chains (`RB*` / `RS*`), callouts, and `A - A` label.
  - `--placing-run3 [--dry] [--backup-done]`: [`PlacingRun3.cs`](src/Drawings/PlacingRun3.cs) & [`PlacingRun3Rules.cs`](src/Drawings/PlacingRun3Rules.cs) apply 2-space grouping, edge tags, side/jamb shifts, `END 2` `N x` tags, `T. & B.` callouts, face names (`FaceNames`), cut chain pitch (`8 mm` / `10 mm`), both-end `A` cut symbols, callout anti-collision, 3-zone view layout, and framed `GENERAL NOTES`.

> **Goal:** Integrate the `Run1 -> Run2 -> Run3` logic and fixed PDF export directly into the main automated extraction pipeline (`CivilDrawingBatchExtractor`) once validated on `W10-78`, `W10-26`, and `W10-47`.

### Supporting Files
- Sheet routing: [`src/Drawings/SheetRole.cs`](src/Drawings/SheetRole.cs) (currently hardcodes `BaseSheetCount = 4` and [`LocalDrawingMacroRunner.cs`](src/Drawings/LocalDrawingMacroRunner.cs) always runs 4 sheets for Open API).
- Placing layout profile: [`config/placing_profile.paisley.json`](config/placing_profile.paisley.json) (`WETCAST / WETCAST_REINF_PLACING_METRIC`, 11"×17" = `431.8 × 279.4 mm`, frame `12.7 mm`, column at `360.4`, title top `59.9`).
- Macros: `src/LocalMacros/SP_M.CU_PG1_11X17.cs`, `SP_M.CU_PG2_11X17.cs`, `SP_M.CU_PG3_11X17.cs`.
- Verification & audit tools: [`PlacingPlan.cs`](src/Drawings/PlacingPlan.cs), [`PlacingPlanRules.cs`](src/Drawings/PlacingPlanRules.cs), [`PlacingAudit.cs`](src/Drawings/PlacingAudit.cs), [`NativeMarkTest.cs`](src/Drawings/NativeMarkTest.cs), [`PROGRESS.md`](PROGRESS.md).

---

## 3. Verified Tekla Firm & Model Attributes on This System

### Firm Folder (`D:\TEKLA CLIENT\METRIC_FIRM2021\attributes\`)
- `CU_REINFORCING_FORM_VIEW.vi`:
  - `ViewDimensioning.aDimensioningPlugins = ",albl_AddOverallDimensions,SP_DIM_RULE_LABELS,"` (only concrete outline overall dimensions; no rebar auto-dimension rule).
  - `vrebar.BarAttr.DrawHiddenLinesHiddenByPart = 0` (causes missing hidden dashed lines behind concrete).
- `CU_REINFORCING_END 2.vi` & `CU_REINFORCING_SECTION.vi`: also have `vrebar.BarAttr.DrawHiddenLinesHiddenByPart = 0`.
- `SP_DIM_RULE_LABELS.OverallDimXml`: uses `SP_CU_DIMProp_OVERALL`, `END 1`, `END 2`, `SIDE A`, `SIDE B`.
- `SP_Options_RebarDIMS.opt` (loaded by `SP_M.CU_PG2_11X17.cs`): sets `DimensionMarkSettings`, `TaggedDimensionMarkSettings`, `DimensionLineSettings` = `SP_REBAR_DIMProp_RT_Tag`.
- `SP_REBAR_DIMProp_RT_Tag.dim`: `dim_text_height = 1.800000`, `FontName = "Arial"`, `aRightUpperTag = "<< Mark >>"`, `aRightLowerTag = "<< Mark >>"`.
- `SP_RebarMark_Straight.rm` (`1.8 mm` size-length / qty) vs `SP_RebarMark_Basic_RB.rm` (`2.38 mm` / `3.175 mm` position mark / qty). Note: `NativeMarkTest` proved firm `.rm` presets don't load reliably through API constructors, so marks must be built in code.

### Model Folder (`D:\TEKLA CLIENT\Paisley_Exam_1\Paisley_Exam\Paisley_Exam\attributes\`)
- **`SP_11x17.PdfPrintOptions.xml` (CRITICAL DISCOVERY — Engineer Pen Table & 1:1 Scale):**
  - `ScalingMethod = Scale`, `ScaleFactor = 1` (1:1 exact, not `Auto`)
  - `PaperSize = Tabloid (11x17)`, `ColorMode = BlackAndWhite`
  - `<LineThicknesses>`:
    - Color `153` (Part outline) -> **Pen `3` (`0.3 mm`)**
    - Colors `160, 161, 163, 155` (Dimensions, Rebar, Marks, Leaders) -> **Pen `2` (`0.2 mm`)**
    - Color `162` (Frame, titles, heavy strokes) -> **Pen `5` (`0.5 mm`)**
    - Color `165` -> **Pen `4` (`0.4 mm`)**
    - Colors `164, 156, 159, 152, 130..133, 9, 15` (Hidden / secondary) -> **Pen `1` (`0.1 mm`)**
- `fo_PdfPrintOptions.xml` (local user UI setting): `GreyScale`, most pens set to `0` or `1` (`0.1 mm`).
- `SP_M.CU_REINFORCING_PLACING_PROPS_11X17.cud`: maps `TOP IN FORM -> CU_REINFORCING_FORM_VIEW`, `END 2 -> CU_REINFORCING_END 2`, `Section -> CU_REINFORCING_SECTION`; `dcd.RebarDimensioningOn = 0`.
- `standard.dim`: `aRightUpperTag = "PROFILE "`, `aRightLowerTag = "OPENING "`.

---

## 4. Forensic Audit: Generated vs Engineer Rev 2 (`W10-78` Page 2)

### A. Line Weights & Scale (`DrawingGenerator.cs`)
PDF vector comparison (`1224 × 792 pt` = 17" × 11"):
- **Engineer Rev 2:** `0.1 mm` (9,447 items), `0.2 mm` (7,467 items), **`0.3 mm` (132 items)**, **`0.5 mm` (448 items)**.
- **Generated PDF:** `0.1 mm` (12,298 items), `0.2 mm` (1,178 items), **`0.3 mm` (0 items)**, **`0.5 mm` (0 items)**.
- **Root Cause:** `DrawingGenerator.PrintToFile` (lines 430–442) and `PrecastDimensionPostProcessor.cs` (lines 8413–8425) create a bare `new DPMPrinterAttributes()` with `ScalingMethod = DotPrintScalingType.Auto` (causing `0.909` shrink + offset) and `ColorMode = DotPrintColor.Color`, completely ignoring `SP_11x17.PdfPrintOptions.xml`.

### B. Hidden Dashed Lines (`5,311` vs `9,447`)
- **Generated:** `5,311` dashed items (`10,585` solid) vs **Rev 2:** `9,447` dashed items (`10,572` solid).
- **Root Cause:** `vrebar.BarAttr.DrawHiddenLinesHiddenByPart = 0` in `CU_REINFORCING_FORM_VIEW.vi`, `CU_REINFORCING_END 2.vi`, and `CU_REINFORCING_SECTION.vi`.

### C. Fonts & Text Sizes
- **Font Family:** Already **`Arial`** everywhere (`MicrosoftSansSerif` on `STUBBE'S PRECAST` header). **No font-family change needed.**
- **Already Matching Sizes:**
  - BOM & Title Block (`6.00 pt`, `12.00 pt`, `15.00 pt`) — 100% match.
  - `GENERAL NOTES` in Run 3 Batch 3 (`3.3 / 2.5 mm` -> `12.47 / 9.45 pt`) — matches Rev 2 (`12.00 / 8.99 pt`).
  - `FaceNames` in Batch 3 (`2.4 mm`) — matches Rev 2 (`8.99 pt`).
- **Too Small in Generated (Need Height Update in Code):**
  - **Dimensions, Edge Tags & Callouts:** Print at **`6.80 pt`** (`1.8 mm` in `PlacingRun2.cs` line 318, `PlacingRun3.cs` line 1868, and `SP_REBAR_DIMProp_RT_Tag.dim` line 12) vs Rev 2's **`9.00 pt`** (`~2.38–2.40 mm`). *(Callout box size estimates in `PlacingRun3.cs` lines 1286–1287 must scale up with the font height.)*
  - **View Captions (`TOP IN FORM`, `A - A`) & Scale (`1:50`):** Print at **`7.56 pt`** / **`5.67 pt`** vs Rev 2's **`12.00 pt`** (`TOP IN FORM`), **`11.25 pt`** (`A - A`), and **`7.50 pt`** (`1:50`).

### D. Markings, Views & Layout Status
1. **Stale PDF Note:** The `03.12.2026` PDF predates `PlacingRun3` Batch 3 (`2026-12-07 19:22:10`, `placing_run3_W10-78.txt`). Batch 3 already implemented and passed:
   - Jamb chains (`RB10M 0148` `x , 7 x` & `RB10M 0073` `x , 10 x`) moved outside wall (`-40 mm` / `132.4 mm`).
   - `END 2` lower tags set to plain `N x`.
   - `RB10M 0072` / `0074` callouts set to `T. & B.` with frame on first line only.
   - Face names (`SIDE A`, `SIDE B`, `END 1`, `END 2`, `SIDE C` x2).
   - Framed `GENERAL NOTES` table above title block.
   *(Need `File > Save` in Tekla if `.db1` wasn't saved after `19:22`, plus a 1:1 PDF export.)*
2. **Remaining `W10-78` Page 2 Code Gaps:**
   - **Callout Leaders:** `19:22` log still reports 2 leaders `> 40 mm` (`RS10M 0030` `56 mm`, `RS10M 0133` `48.5 mm`) and `1` leader crossing. Also review whether `10M-1830` belongs on the elevation (Rev 2 omits it on elevation because `A - A` shows it).
   - **`END 2` Chain Order:** Must follow Rev 2 inside-out ordering by diameter/length (top: `10M-3120`, `15M-3120`, `10M-2460`; bottom: `10M-3370`, `15M-3370`, `10M-310`, `10M-2460`).
   - **Section `A - A`:** Cut `A` sits at wall center `x = 2560` instead of solid pier `x ≈ 2080`; view direction is mirrored (`Rev 2 left = our right`); `17` chains vs Rev 2's `15` (`0133` / `0153` duplicate handling).
   - **Title Block & Notes Values:** Populate `DRAWN BY`, `ENGINEER`, `DATE`, `REV` from `config/placing_profile.paisley.json` into Drawing UDAs; resolve `CONC. VOLUME` (`4.53` in Rev 2 vs `3.592 m³` / `4.70 yd³` in model).
   - **Right Column Top Order (Template Limitation):** Layout template puts `MIN. COVER 25 mm` (`CAST_UNIT_REBAR_MESH_NOTE`) + `BOM` (where `LENGTH/AREA` wraps and overlaps slightly) at top, forcing `GENERAL NOTES` above the title block. Moving `GENERAL NOTES` above `BOM` requires a one-time `.lay` template edit (Open API cannot move layout tables).

---

## 5. Recommended Execution Plan (Code-First)

1. **Phase 1 — Automated 1:1 Pen-Table PDF Export (`DrawingGenerator.cs`):**
   - Load/apply `SP_11x17.PdfPrintOptions.xml` settings (`ScaleFactor = 1`, `BlackAndWhite`, exact Color->Pen thicknesses) into `DPMPrinterAttributes` / print execution.
   - Re-export `W10-78` Page 2 at 1:1 so we have an accurate baseline PDF.
2. **Phase 2 — Hidden Lines & Text Heights:**
   - Enable `DrawHiddenLinesHiddenByPart` in view settings / code so dashed hidden rebar count matches Rev 2 (`~9,400`).
   - Update `MarkFont()` / dimension text height (`1.8` -> `2.38` / `2.4 mm`) and view caption heights (`TagA1` / `TagA2`) + callout box bounds in `PlacingRun3.cs`.
3. **Phase 3 — Remaining Page 2 Geometry & Ordering Rules:**
   - Fix callout nearest-bar-leg snapping (`0` crossings, all leaders `<= 40 mm`).
   - Enforce `END 2` chain ordering and `A - A` cut/mirroring/filtering rules (verified against `W10-26` & `W10-175` as well, no wall-specific mark hardcoding).
   - Populate Title Block UDAs from profile.
4. **Phase 4 — Unify Extraction Pipeline & Multi-Page Wall Support:**
   - Replace/update the old `CleanPlacing` path in `CivilDrawingBatchExtractor.cs` with the `Run1 -> Run2 -> Run3 -> 1:1 Pen-Table PDF` workflow.
   - Support dynamic sheet counts: 3-page (`W10-78`), 4-page (`W10-26`), and 5–6 page (`W10-47`) walls, plus `RS*` alongside `RB*` mark prefixes in legacy helpers.

---

## 6. Operational & Safety Rules
- Always take a model backup before any write run and pass `--backup-done`.
- Run `--placing-run3 --dry` before real write runs; never save a drawing if checks fail.
- Avoid `--clean-mark` and `--only-sheet 3` on combined sheets.
- Keep rules generic (geometry, depth, spacing, openings) — never hardcode piece marks or wall names.
- Never commit changes unless explicitly requested.
