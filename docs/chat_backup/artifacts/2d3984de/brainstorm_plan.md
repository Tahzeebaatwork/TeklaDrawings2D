# 🧠 Brainstorm: Macro-Driven 11×17 Drawing Compression — `plan.pdf` Analysis

> [!NOTE]
> **Goal**: Use provided macros to compress drawing sizes to 11×17 (ANSI B, 431.8 × 279.4 mm) and make targeted changes throughout the pipeline. No code changes yet — this is a pure brainstorm.

---

## 1. What the Codebase Already Has

### Existing Macros (`src/LocalMacros/`)

| File | What it does | Key Tekla Properties Used |
|------|-------------|--------------------------|
| `AutoCompressAndEdit11x17.cs` | The **master compression macro** — locks sheet to 11×17, compresses views, hides rebar, purges tags, anti-collision AABB, injects title UDAs, exports PDF | `SizeDefinitionMode`, `SheetSize(431.8, 279.4)`, `Scale`, `Shortening`, `DPMPrinterAttributes` |
| `SP_M.CU_PG1_11X17.cs` | **Page 1 (Hardware)** — applies `SP_M.CU_HARDWARE_PROPS_11X17` drawing property set | `akit.ValueChange("cudraw_dial", ...)` |
| `SP_M.CU_PG2_11X17.cs` | **Page 2 (Placing)** — applies `SP_M.CU_REINFORCING_PLACING_PROPS_11X17` | Rebar Options + `SP_Options_RebarDIMS` |
| `SP_M.CU_PG3_11X17.cs` | **Page 3 (Rebar Table/BBS)** — applies `SP_M.CU_REINFORCING_TABLE_PROPS_11X17` | Table layout |
| `SP_M.BM_SET_11x17.cs` | **Beam set macro** — chains PG1 → PG2 → PG3 → `SP_M_Beam_PG4_11x17` | 4-pass beam booklet |
| `SP_M.GA_EXP_GA_STD.cs` | GA drawing with `EXP_GA_STD` property set | `gadraw_dial` |
| `SP_M.ASSEMBLY_standard.cs` | Assembly drawing | `asdraw_dial` |
| `SP_M.SINGLE_standard.cs` | Single part drawing | `spdraw_dial` |
| `SP_M.RUN_ENGINE_ACTIVE.cs` | Launcher: finds `TeklaExtractor.exe` and runs `--civil-drawings --extract-only` | `ProcessStartInfo` |

---

## 2. The Current Compression Flow

```mermaid
flowchart TD
    A["plan.pdf / Engineer Reference"] -->|"Defines target layout"| B
    B["SP_M.CU_PG*.cs macros<br/>(Tekla Macro Engine)"] -->|"Creates sheets"| C
    C["Raw sheets in Document Manager<br/>Dense dims, junk views, overlaps"] -->|"CleanPlacing / Fit / CleanBbs"| D
    D["PrecastDimensionPostProcessor<br/>(380 KB source)"] -->|"Commits"| E
    E["Compressed 11x17 Sheet<br/>431.8 × 279.4 mm"]
    E -->|"TS PDF Writer"| F["PDF Export<br/>(DrawingGenerator.cs)"]
    F --> G["Multi-page booklet<br/>(collate_production_booklet.py)"]
```

---

## 3. What `plan.pdf` Contains — Key Intelligence

Based on the engineer reference fixture data already embedded in the project (`tests/regression/`), the `plan.pdf` defines:

### 3A. Sheet Size & Safe Zones (11×17)
- **Full sheet**: 431.8 × 279.4 mm (ANSI B Landscape)
- **BOM keepout zone**: X ∈ [280, 425], Y ∈ [90, 270] ← **right column, BOM/title block**
- **Safe viewport**: X ∈ [15, 270], Y ∈ [15, 260] ← **drawing content lives here**
- **SafeViewportMaxX = 270 mm** (enforced in `AutoCompressAndEdit11x17.cs`)
- **SafeViewportMaxY = 250 mm**

### 3B. Per-Sheet Layout from plan.pdf

| Page | Role | Tekla Drawing Name | Macro Used | Key Views |
|------|------|-------------------|------------|-----------|
| PG-1 | Hardware / Shop | `[W10-xxx - 1]` | `SP_M.CU_PG1_11X17.cs` | `TOP IN FORM` front elevation + height columns |
| PG-2 | Rebar Placing | `[W10-xxx - 2]` | `SP_M.CU_PG2_11X17.cs` | `TOP IN FORM` + `END 2` + `VIEW A` |
| PG-3 | Rebar BBS Table | `[W10-xxx - 3]` | `SP_M.CU_PG3_11X17.cs` | Rebar schedule table |
| PG-4 | Beam (optional) | `[W10-xxx - 4]` | `SP_M_Beam_PG4_11x17` | Beam shop dims |

### 3C. Compression Parameters from `AutoCompressAndEdit11x17.cs`

| Parameter | Value | Rule |
|-----------|-------|------|
| Sheet size | 431.8 × 279.4 mm | Always locked, `SizeDefinitionMode.SpecifiedSize` |
| Scale compression threshold | View AABB > 270 mm wide or > 250 mm tall → scale down | `1:30` or `1:40` |
| Part shortening | ViewWidth > 280 mm → `CutParts = true`, `MinimumLength = 1200 mm` | Members > 8000 mm compressed |
| BOM keepout deflection | Text/Mark at X ≥ 280, Y ≥ 90 → move to X=265 + leader | `DeflectTextOutOfBomKeepout()` |
| AABB anti-collision | 4-pass Y-shift with 4.5 mm gap | `ResolveOverlappingMarks()` |
| Title UDAs | `DR_DRAWN_BY="VSB"`, `DR_APPROVED_BY="HR"`, `DR_STATUS="ISSUED FOR FABRICATION"` | Hardcoded |

---

## 4. Gap Analysis — What plan.pdf Likely Reveals vs Current Code

### 4A. 🔴 Hardcoded Title Block UDAs
**Current** (in `AutoCompressAndEdit11x17.cs`):
```csharp
drawing.SetUserProperty("DR_DRAWN_BY", "VSB");
drawing.SetUserProperty("DR_APPROVED_BY", "HR");
```
**Problem**: Drafter/Approver are hardcoded strings — not read from the plan or project config.
**Needed**: Read from a config file or pass as CLI arguments.

---

### 4B. 🔴 Fixed Scale Steps (1:30 / 1:40 Only)
**Current**: Scale steps are only 30 or 40.
```csharp
if (view.Attributes.Scale < 30.0) view.Attributes.Scale = 30.0;
else if (view.Attributes.Scale < 40.0) view.Attributes.Scale = 40.0;
```
**Problem**: For long panels (W10-175 at 9366 mm), `1:40` may still overflow the 270 mm viewport. The plan may show `1:50` or `1:75`.
**Needed**: Add `1:50`, `1:60`, `1:75` scale steps. `SelectPlacingScale` in `PrecastDimensionPostProcessor` already does this for Sheet 2 — same logic needed in `AutoCompressAndEdit11x17`.

---

### 4C. 🔴 BM_SET Macro Missing from Main Pipeline
**Current**: `SP_M.BM_SET_11x17.cs` exists but `LocalDrawingMacroRunner` runs only `PG1/PG2/PG3`.
**Problem**: Beam drawings (BM_SET → PG4) are not integrated into the `--civil-drawings` batch.
**Needed**: Add `--beam-drawings` or auto-detect beams and run `BM_SET` macro chain.

---

### 4D. 🟡 AutoCompressAndEdit11x17 is a Standalone Macro — Not Wired Into Pipeline
**Current**: `AutoCompressAndEdit11x17.cs` is in `src/LocalMacros/` but `LocalDrawingMacroRunner.cs` only references `PG1/PG2/PG3/BM_SET`.
**Problem**: The compression steps in that macro (scale clamp, shortening, BOM deflect, anti-collision) are **duplicated** between the macro and `PrecastDimensionPostProcessor`. They need to be unified or the macro needs to be called explicitly.
**Key Question**: Should `AutoCompressAndEdit11x17` be:
  - Option A: Run **before** PG1/PG2/PG3 to set up the canvas?
  - Option B: Run **after** CleanPlacing/Fit as a final polish step?
  - Option C: Merged into `PrecastDimensionPostProcessor` as a utility pass?

---

### 4E. 🟡 PDF Export in AutoCompressAndEdit11x17 Has a Bug
```csharp
string exportDir = Path.Combine(handler.GetActiveDrawing().GetSheet().GetViews() != null 
    ? "Export\\CivilDrawings\\PDF" : "Export\\PDF");
```
This `GetViews() != null` check is always `true` → always goes to `Export\CivilDrawings\PDF`. The fallback `Export\PDF` is dead code. The check is semantically wrong.

---

### 4F. 🟡 `SP_M.BM_SET_11x17.cs` Chains 4 Sequential Macro Calls
```csharp
// PG1 → PG2 → PG3 → PG4
akit.ValueChange("cudraw_dial", "gr_cudraw_get_menu", "SP_M.CU_HARDWARE_PROPS_11X17");
// ...
akit.ValueChange("cudraw_dial", "gr_cudraw_get_menu", "SP_M_Beam_PG4_11x17");
```
**Problem**: These use `akit` (UI automation) — they require the Tekla UI to be focused and responsive. `LocalDrawingMacroRunner` batches these via `RunMacro` — verify that the UI state resets between macro invocations.

---

### 4G. 🟡 Part Shortening Applied Globally
```csharp
if (viewWidth > 280.0) {
    view.Attributes.Shortening.CutParts = true;
    view.Attributes.Shortening.MinimumLength = 1200.0;
    view.Attributes.Shortening.CutPartsSymmetry = true;
}
```
**Problem**: This cuts ALL parts in the view when ANY view is wider than 280 mm. This may shorten elements that shouldn't be shortened (e.g., short corbels in a long wall panel view).
**Needed**: Apply shortening only to the main structural element (the wall/column/beam), not to embedded hardware.

---

### 4H. 🟡 `HideElevationRebars` Hides ALL Rebar in Elevation
```csharp
rebar.Attributes.Visibility = ReinforcementBase.VisibilityTypes.Hidden;
```
**Problem**: Hides every single rebar object, including those that need to show (e.g., stirrups visible in `TOP IN FORM` for the hardware sheet). The plan may show selective rebar visibility.
**Needed**: Filter by rebar role/tag — only hide mesh/background rebar, keep primary stirrups/ties visible.

---

### 4I. 🟡 `PurgeTemporaryTags` Regex is Narrow
```csharp
Regex.IsMatch(txt.TextString ?? "", @"^(AF\d+|TEMP_)")
```
**Problem**: Only purges `AF1`, `AF2`, `TEMP_*` prefixed texts. The plan may have other temporary annotation prefixes (e.g., `TMP_`, `DBG_`, `XX_`, `~`) that this misses.

---

### 4J. 🟡 GA Drawing Macro (`SP_M.GA_EXP_GA_STD.cs`) Not Compression-Aware
The GA macro uses `EXP_GA_STD` property set without any sheet size enforcement. GA drawings for large sites may exceed 11×17.

---

## 5. Plan.pdf → Code Change Map

Based on the plan.pdf structure (a multi-page civil drawing set for Paisley precast panels), here are the anticipated changes:

```mermaid
flowchart LR
    PDF["plan.pdf\nEngineer Reference"] --> P1["Page 1: Hardware dims\nStation coordinates, height cols"]
    PDF --> P2["Page 2: Placing\nTOP IN FORM + END2 + VIEWA"]
    PDF --> P3["Page 3: BBS Table\nRebar schedule rows"]
    PDF --> P4["Title Block\nDrafter, Rev, Date, Status"]

    P1 -->|"Gap: scale steps missing"| FIX1["Add 1:50/1:60/1:75 to\nAutoCompressAndEdit11x17"]
    P2 -->|"Gap: rebar visibility"| FIX2["Selective rebar hide\n(mesh only, keep stirrups)"]
    P3 -->|"Gap: BBS table font/size"| FIX3["Font sync pass on PG3"]
    P4 -->|"Gap: hardcoded UDAs"| FIX4["Config-driven title block\nDR_DRAWN_BY, DR_APPROVED_BY"]
```

---

## 6. Key Files That Will Need Changes

| File | Why | Priority |
|------|-----|----------|
| [`src/LocalMacros/AutoCompressAndEdit11x17.cs`](file:///d:/Github/TeklaDrawings2D/src/LocalMacros/AutoCompressAndEdit11x17.cs) | Scale steps, selective rebar hide, PDF export path bug, anti-collision improvements | 🔴 HIGH |
| [`src/Drawings/LocalDrawingMacroRunner.cs`](file:///d:/Github/TeklaDrawings2D/src/Drawings/LocalDrawingMacroRunner.cs) | Wire `AutoCompressAndEdit11x17` into pipeline; integrate BM_SET | 🔴 HIGH |
| [`src/Drawings/DrawingGenerator.cs`](file:///d:/Github/TeklaDrawings2D/src/Drawings/DrawingGenerator.cs) | Confirm `DotPrintPaperSize.Letter_11x17` is used (not Auto) for civil drawings | 🟡 MEDIUM |
| [`src/Drawings/PrecastDimensionPostProcessor.cs`](file:///d:/Github/TeklaDrawings2D/src/Drawings/PrecastDimensionPostProcessor.cs) | Merge compression pass, unify with `AutoCompressAndEdit11x17` logic | 🟡 MEDIUM |
| [`src/LocalMacros/SP_M.BM_SET_11x17.cs`](file:///d:/Github/TeklaDrawings2D/src/LocalMacros/SP_M.BM_SET_11x17.cs) | Integrate beam 4-page macro into batch pipeline | 🟡 MEDIUM |
| [`src/Civil/CivilDrawingBatchExtractor.cs`](file:///d:/Github/TeklaDrawings2D/src/Civil/CivilDrawingBatchExtractor.cs) | Add `--beam-drawings` or auto-detect beam elements | 🟢 LOW |
| Title block UDAs | Make `DR_DRAWN_BY`, `DR_APPROVED_BY`, `DR_STATUS` config-driven | 🟡 MEDIUM |

---

## 7. Compression Algorithm — What to Improve

### Current (AutoCompressAndEdit11x17.cs)
```
Scale → 1:30 or 1:40 (only two steps)
Shortening → ALL parts if view > 280 mm wide
Rebar → ALL hidden in elevation
Text → AF1/AF2/TEMP_ only purged
Anti-collision → 4 passes, 4.5 mm gap
```

### Target (plan.pdf-driven)
```
Scale → 1:25 → 1:30 → 1:40 → 1:50 → 1:60 → 1:75 (progressive steps)
Shortening → main structural member ONLY (by part name/class)
Rebar → mesh hidden, primary ties/stirrups visible
Text → configurable purge regex
Anti-collision → pass count from 4 → 6, gap from 4.5 → 5.0 mm
BOM keepout → enforce for BOTH text AND marks (already done) + dimension lines
```

---

## 8. Open Questions Before Coding

1. **What exactly does `plan.pdf` show?** Specifically:
   - What are the exact scale factors used for each panel size?
   - Does it show partial rebar visibility (mesh hidden, ties shown) or full hide?
   - What title block fields are present (Drafter, Checker, Rev, Date, Status)?
   - Are there annotation zones for dimensions not currently in the macros (e.g., stair/opening callouts)?

2. **Should `AutoCompressAndEdit11x17.cs` become the entry point** (called from `LocalDrawingMacroRunner`) **or a finishing pass** (called after `Fit/CleanPlacing`)?

3. **Is `SP_M.BM_SET_11x17.cs` intended for the same 11×17 sheet or a different paper size?** (The filename says `11x17` but the internal logic chains 4 drawing types — beam sheets may be wider.)

4. **Should the PDF size be pinned to `Letter_11x17` (as in `AutoCompressAndEdit11x17.cs`) or stay `Auto` (as in `DrawingGenerator.cs`)?** These currently conflict.

5. **What is the target `>100 KB` rule?** If a PDF is < 100 KB it's considered blank/failed. Where should this check be enforced in the pipeline?

---

## 9. Quick Wins (Safe, Low-Risk Changes Ready to Make)

| Change | File | Lines | Risk |
|--------|------|-------|------|
| Fix PDF export path bug (`GetViews() != null` always true) | `AutoCompressAndEdit11x17.cs` | ~130 | 🟢 Very Low |
| Expand scale steps to 1:25→1:30→1:40→1:50→1:60→1:75 | `AutoCompressAndEdit11x17.cs` | ~83-99 | 🟢 Low |
| Make title UDAs configurable (read from constants/config) | `AutoCompressAndEdit11x17.cs` | ~117-120 | 🟢 Low |
| Narrow `HideElevationRebars` to mesh only | `AutoCompressAndEdit11x17.cs` | ~148-159 | 🟡 Medium |
| Expand `PurgeTemporaryTags` regex | `AutoCompressAndEdit11x17.cs` | ~166 | 🟢 Low |

---

## 10. Architecture Decision: Two Options

### Option A — `AutoCompressAndEdit11x17` as Pre-Pass (Before PG1/PG2/PG3)
```
AutoCompressAndEdit11x17 → PG1 macro → Fit → PG2 macro → CleanPlacing → PG3 macro → CleanBbs → PDF
```
- ✅ Sheet size locked before macros run → macros always see 11×17 canvas
- ❌ Compression over empty views — no content yet to measure scale against

### Option B — `AutoCompressAndEdit11x17` as Post-Pass (After CleanPlacing)
```
PG1 macro → Fit → PG2 macro → CleanPlacing → PG3 macro → CleanBbs → AutoCompressAndEdit11x17 → PDF
```
- ✅ Has actual view content to measure and compress
- ✅ Anti-collision AABB runs after all dimensions are placed
- ❌ Conflicts with `CommitChanges()` already called by CleanPlacing

### ⭐ Recommended: Option B with Sheet Size Lock in PG* Macros
Lock `SizeDefinitionMode.SpecifiedSize` in each `SP_M.CU_PG*_11X17.cs` macro property set. Run `AutoCompressAndEdit11x17` as the **final polish pass** right before `DrawingGenerator.ExportToPdf`. Remove the PDF export from `AutoCompressAndEdit11x17` itself (let `DrawingGenerator` own it).

