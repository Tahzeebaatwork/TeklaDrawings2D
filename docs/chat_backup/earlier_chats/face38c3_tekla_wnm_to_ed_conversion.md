# Tekla WNM To ED Conversion

- **Conversation ID:** `face38c3-d473-4bfd-b4d5-a44e1bd89321`
- **Time Span:** 2026-10-01 15:58:06 IST -> 2026-10-01 16:10:06 IST
- **Raw Backup:** [`face38c3_transcript_full.jsonl`](../raw/face38c3_transcript_full.jsonl)

---

## Turn 1 — User (`step 0`, 2026-10-01 15:58:06 IST)

compare both the pdf and brain strom it how we can do it ed is main edited file of the engineer and the wnm file is extracted form tekla structures  i want to make wnm to ed level how it is possible and brain strom it

### Assistant (`step 85`, 2026-10-01 16:10:06 IST)

<details>
<summary>Tools used (17)</summary>

- `list_dir`: `d:\TEKLA NEW DRAWING PROJECT\2d_tekla`
- `view_file`
- `find_by_name`: `*175*`
- `find_by_name`: `d:\TEKLA NEW DRAWING PROJECT\2d_tekla`
- `find_by_name`: `*`
- `list_dir`: `d:\TEKLA NEW DRAWING PROJECT\2d_tekla\drawings`
- `list_dir`: `d:\TEKLA NEW DRAWING PROJECT\2d_tekla\Services`
- `list_dir`: `d:\TEKLA NEW DRAWING PROJECT\2d_tekla\Tools`
- `grep_search`: `WithoutMacros`
- `list_dir`: `d:\TEKLA NEW DRAWING PROJECT\2d_tekla\LocalMacros`
- `find_by_name`: `*W10-175*`
- `grep_search`: `skip-macros`
- `grep_search`: `RunOpenApi`
- `run_command` (Read head of without_macros_run.log)
- `run_command` (Read tail of without_macros_run2.log)
- `grep_search`: `FixOverlaps`
- `grep_search`: `CatC`

</details>

## Executive Summary

We are comparing two drawing sets for piece mark **W10-175**:
1. **`ED` (Engineer's Edited File)**: The production-ready, 4-page fabrication drawing package signed off for fabrication.
2. **`WNM` (Extracted from Tekla Structures / Without New Macros)**: The raw, single-page drawing generated directly from Tekla Structures via default/Open API extraction.

The gap between **WNM** and **ED** is not just cosmetic; it is an architectural and detailing gap. Transforming WNM into ED requires moving from a **single cluttered sheet** to a **coordinated 4-sheet multi-page drawing package** with view auto-scaling, hierarchical dimension stacking, leader line corridor routing, and automated rebar/BBS scheduling.

---

## 1. Forensic Comparison: ED vs. WNM

```mermaid
flowchart TD
    subgraph ED["Engineer's Edited Package (ED) — 4 Pages"]
        ED1["Page 1: Hardware & Geometry (1:75)"]
        ED2["Page 2: 3D View (1:50) + Sections A-A, B-B, C-C, D-D"]
        ED3["Page 3: Rebar Placing Drawing (1:75) + Spacings"]
        ED4["Page 4: Reinforcing BOM & BBS Bent-Bar Shapes"]
    end

    subgraph WNM["Raw Tekla Extraction (WNM) — 1 Page"]
        WNM1["Page 1 Only: Squeezed TOP (1:50), END 2 (1:60), VIEW A (1:60), 3D (1:75)"]
        WNM_Fail1["View & Dimension Collisions"]
        WNM_Fail2["Missing Pages 2, 3, and 4"]
        WNM_Fail3["0 MPa Notes & Blank Title Block"]
        WNM_Fail4["Educational Watermark"]
    end
```

### Detailed Deficiency Breakdown

| Detailing Dimension | Engineer's File (`ED`) | Tekla Extracted (`WNM`) | Technical Root Cause |
| :--- | :--- | :--- | :--- |
| **Sheet Count & Architecture** | **4 distinct sheets** (Page 1: Hardware/Geometry, Page 2: Sections & 3D, Page 3: Rebar Placing, Page 4: Rebar BBS Schedule). | **1 single sheet**. Pages 2, 3, and 4 are completely missing. | Default Open API creation (`CastUnitDrawing.Insert`) was run with a single generic template instead of creating the 4-drawing precast set. |
| **View Scaling & Sheet Fit** | Main elevation ("TOP IN FORM") is set to **1:75**. Panel ($9,366\text{ mm}$) occupies $125\text{ mm}$ width on paper, leaving $\sim 135\text{ mm}$ for dimensions and callouts. | Main elevation is set to **1:50** ($187\text{ mm}$ model width). Total width with dimensions exceeds $330\text{ mm}$, **crashing into the BOM table** ($X \ge 285\text{ mm}$). | Tekla's auto-scale defaults to 1:50 for panels without checking canvas boundary limits on 11x17 (ANSI B). |
| **View Separation** | 3D View and cross sections are isolated on **Page 2**. | `TOP IN FORM (1:50)`, `VIEW END 2 (1:60)`, `VIEW A (1:60)`, and `3D VIEW (1:75)` are all forced onto Page 1, **physically overlapping and intersecting**. | No zonal canvas assignment; Tekla view arrangement places all requested views on a single sheet. |
| **Dimension Hierarchy** | Clean **6-tier stacked dimension hierarchy** (Tier 1: Hardware $\to$ Tier 2: Openings $\to$ Tier 3: Inserts/Lifters $\to$ Tier 4: Ledge $\to$ Tier 5: Cumulative running $\to$ Tier 6: Overall $9366\text{ mm}$). Zero collisions. | **Duplicate dimension strings** (e.g. `2381` and `6985` repeated on top of each other), witness lines crossing text, and un-tiered dimension lines running through geometry. | Tekla generates separate dimension sets for cuts, parts, and embeds without de-duplicating points or coordinating vertical offsets between sets. |
| **Annotations & Part Marks** | Clean horizontal tags with neat leader lines routed to outside margins (`HARDWARE SP15-457`, `BRACING INSERTS P-300`, `LIFTERS P-205`). Paint finish callouts grouped on right. | Cluttered spiderweb of labels (`RECESS PROFILE`, `HARDWARE SP15-457`, `CNDT`, `BCMBD-1-K EB-S-PL`) pointing in all directions, overlapping text and lines. | Default Tekla mark placement searches nearest open space locally, causing dense clusters around embeds. |
| **Architectural Precast Details** | Dedicated details on Page 2: **Detail B-B** (Drip Edge: $19\times 51$, $203$, $254$), **Detail C-C** (Sill wash: $254$, $13$), **Detail D-D** (Typ. V-Reveal: $13\times 13\times 13$). | Completely absent. | Standard precast company details are not automatically created by Tekla unless triggered as custom detail views or symbol blocks. |
| **Rebar Detailing & BBS** | **Page 3**: Complete rebar placement with spacings (`4@203=812`, `8@203=1624`), Top & Bottom designations.<br>**Page 4**: BBS table with 10 bent bar graphic shape diagrams and variables (A through O). | Missing completely (or rendered as raw black wireframe clutter over hardware). | Rebar visibility is not separated from the hardware drawing. Rebar BBS drawing macro was not executed. |
| **Title Block & General Notes** | Fully populated: Concrete strength $6000\text{ PSI}$, Stripping $3500\text{ PSI}$, Weight $24,822\text{ LBS}$, Volume $6.05\text{ yd}^3$, Drawn By: SJN, Engineer: HR, Rev 2. | Placeholder zeros: `1) 28 DAY (MPa) 0`, `2) STRIPPING (MPa) 0`. Drawn By and Engineer are blank. | Drawing template reads specific UDAs (`STRENGTH_28DAY`, `STRIPPING_STRENGTH`) that were empty on the model part. |
| **Watermark** | Clean commercial drawing. | Diagonal watermark: `Tekla Structures Educational`. | Educational license environment. |

---

## 2. Brainstorming: How to Make WNM Reach ED Level

To achieve **ED quality** programmatically from **WNM**, we need a 6-pillar pipeline:

```mermaid
flowchart LR
    A["1. Multi-Sheet Engine<br>(Open API 4-Page Set)"] --> B["2. Zonal Layout &<br>Scale Optimizer"]
    B --> C["3. Dimension De-duplication<br>& Tiering Engine"]
    C --> D["4. Leader Routing &<br>Clutter Sanitizer"]
    D --> E["5. Precast Detail &<br>BBS Generator"]
    E --> F["6. UDA Sync &<br>PDF Finalizer"]
```

---

### Pillar 1: Multi-Sheet Architecture (Open API Sheet Creation)
*The fundamental reason WNM is crammed is that Tekla Open API was asked to insert a single sheet instead of the 4-sheet precast package.*

In `LocalDrawingMacroRunner.cs`, the Open API insert previously reported `Insert created=0` because `CastUnitDrawing.Insert` was invoked without the correct model attributes.

#### The Solution:
1. **Enforce 4 Dedicated Sheets Per Piece**:
   - **Sheet 1**: `new CastUnitDrawing(assemblyId, 1, "SP_M.CU_HARDWARE_PROPS_11X17")`
   - **Sheet 2**: `new CastUnitDrawing(assemblyId, 2, "SP_M.CU_SECTIONS_PROPS_11X17")` (or create via `View.CreateDetailView`)
   - **Sheet 3**: `new CastUnitDrawing(assemblyId, 3, "SP_M.CU_REINFORCING_PLACING_PROPS_11X17")`
   - **Sheet 4**: `new CastUnitDrawing(assemblyId, 4, "SP_M.CU_REINFORCING_TABLE_PROPS_11X17")`
2. **Fix `CastUnitDrawing.Insert()` Failure**:
   - Ensure the `.cud` drawing property files (`SP_M.CU_HARDWARE_PROPS_11X17.cud`, etc.) are placed in the active model's `attributes\` folder before calling `Insert()`.
   - Ensure `XS_DRAWING_CLONING_IGNORE_CHECK = TRUE` so Tekla does not reject creating sheets 1, 2, 3, and 4 for the same assembly.

---

### Pillar 2: Scale Enforcement & Zonal Canvas Layout

On an ANSI B / 11x17 sheet ($431.8\text{ mm} \times 279.4\text{ mm}$):
- The right-hand column ($X \ge 285.0\text{ mm}$) is the **Protected BOM Zone** (BOM tables, General Notes, Title Block).
- The **Usable Canvas** is $X \in [18.0, 280.0]\text{ mm}$ (width $262.0\text{ mm}$) and $Y \in [20.0, 265.0]\text{ mm}$.

#### The Solution:
1. **Dynamic Scale Calculator**:
   For any wall or column, calculate the required scale so geometry + dimensions fit comfortably within $260\text{ mm}$:
   $$\text{Scale} = \max\left(75, \; \left\lceil \frac{\text{PartLength} + 2 \times \text{DimensionMargin}}{240\text{ mm}} \right\rceil\right)$$
   For a $9,366\text{ mm}$ panel:
   - At 1:50: $\text{Width} = 187.3\text{ mm} + 140\text{ mm (dims)} = 327.3\text{ mm} \implies \text{\textbf{OVERFLOWS CANVAS!}}$
   - At 1:75: $\text{Width} = 124.9\text{ mm} + 100\text{ mm (dims)} = 224.9\text{ mm} \implies \text{\textbf{PERFECT FIT!}}$
2. **View Relocation**:
   - Sheet 1: Keep **only** the `TOP IN FORM` elevation view. Center at $(X=145, Y=160)$.
   - Move `3D VIEW` and `VIEW END 2` to **Sheet 2**. Delete any extraneous views from Sheet 1.

---

### Pillar 3: Dimension De-Duplication & 6-Tier Hierarchical Stacking

WNM has overlapping numbers (`2381` and `6985` printed twice) and witness lines cutting through text.

#### The Solution:
1. **Geometric De-duplication**:
   - Iterate through all `StraightDimensionSet` objects in the active view.
   - Project witness points onto the dimension line axis.
   - If two dimension sets share identical direction and point coordinates within a tolerance $\epsilon = 5.0\text{ mm}$, delete the duplicate set.
   - Merge collinear overlapping segments into a single continuous chain.
2. **Strict 6-Tier Offset Allocation**:
   Group dimension sets by category and assign strict orthogonal offsets from the element face:
   - **Tier 1 ($+12\text{ mm}$)**: Hardware, inserts, grout tubes, conduits.
   - **Tier 2 ($+22\text{ mm}$)**: Openings, reveals, cutouts.
   - **Tier 3 ($+32\text{ mm}$)**: Bracing inserts, lifters.
   - **Tier 4 ($+42\text{ mm}$)**: Ledges, steps, notches.
   - **Tier 5 ($+52\text{ mm}$)**: Cumulative running dimensions ($0 \to 9366$).
   - **Tier 6 ($+62\text{ mm}$)**: Overall element dimension ($9366\text{ mm}$).
3. **Short Dimension Outside**:
   Set `dimSet.Attributes.ShortDimension = DimensionSetBaseAttributes.ShortDimensionTypes.Outside` so numbers in narrow gaps (e.g. $288\text{ mm}$, $220\text{ mm}$) flip outside the witness lines instead of colliding.

---

### Pillar 4: Leader Line Routing & Annotation Corridors

WNM has labels overlapping each other and crossing dimensions.

#### The Solution:
1. **Establish Exterior Annotation Corridors**:
   - **Top Corridor**: $Y \in [215, 260]\text{ mm}$
   - **Bottom Corridor**: $Y \in [25, 70]\text{ mm}$
2. **Consolidate Redundant Tags**:
   - Suppress redundant tags like repetitive `RECESS PROFILE` on every single reveal segment.
   - Consolidate multiple identical items (e.g., $6\times$ `GT76-254`) into single callouts or grouped tags.
3. **Monotonic X-Sorting & Orthogonal Leaders**:
   - Sort callouts by their X-coordinate.
   - Pull leader lines vertically out of the part into the corridor before bending with a horizontal shoulder.
   - Maintain a minimum clearance of $\Delta X \ge 25\text{ mm}$ between adjacent labels to prevent text-over-text collision.

---

### Pillar 5: Standard Precast Detail & BBS Generator

ED has Section A-A and three standard details: **Detail B-B** (Drip edge), **Detail C-C** (Sill), **Detail D-D** (V-reveal), plus the Page 4 Rebar BBS.

#### The Solution:
1. **Detail Views (Page 2)**:
   - Detect reveal profiles, drip grooves, and sill slopes on the model part.
   - Create section cuts via `View.CreateSectionView` or inject standard 2D precast detail DWG/DXF blocks into Sheet 2 at standard detail scales (1:5 or 1:10).
2. **Rebar BBS Generation (Page 4)**:
   - Extract rebar geometry using Tekla's `RebarGeometry` / `RebarBbsExtractor.cs`.
   - Calculate exact bend shapes (Type 14, 17, T1, TS5_1, TS67_2) and leg lengths ($A, B, C, D, E, F, G, H$).
   - Render the Reinforcing Bill of Materials table and bent bar graphics on Page 4.

---

### Pillar 6: Model-to-Drawing UDA Sync & PDF Finalization

In WNM, the General Notes show `28 DAY (MPa) 0` and the title block is missing `Drawn By`, `Engineer`, and dates.

#### The Solution:
1. **UDA Auto-Population**:
   - Query the part's material (e.g., "6000 psi"). Parse $6000\text{ PSI}$ ($41.4\text{ MPa}$) and stripping strength $3500\text{ PSI}$ ($24.1\text{ MPa}$).
   - Query solid volume $\to 6.05\text{ yd}^3$, solid weight $\to 24,822\text{ LBS}$.
   - Set these values into the model UDAs (`STRENGTH_28DAY`, `STRIPPING_STRENGTH`, `WEIGHT`, `VOLUME`) so Tekla's drawing template populates them automatically.
   - Inject Title Block values: `DRAWN_BY = "SJN"`, `CHECKED_BY = "HR"`, `PROJECT_NO = "P22-132"`.
2. **Multi-Page PDF Collation**:
   - Export Sheet 1, Sheet 2, Sheet 3, and Sheet 4.
   - Merge them into a single 4-page PDF (`W10-175.pdf`) using a PDF utility.
   - (Optional) If running on an educational license, strip the watermark layer during PDF post-processing.

---

## 3. Implementation Roadmap in the Existing Repository (`2d_tekla`)

Here is how we can implement this directly in our current codebase:

| Phase | Target File | Actionable Code Enhancements |
| :--- | :--- | :--- |
| **Phase 1** | `LocalDrawingMacroRunner.cs` | 1. Ensure `SP_M.CU_HARDWARE_PROPS_11X17.cud`, `SP_M.CU_REINFORCING_PLACING_PROPS_11X17.cud`, etc. exist in the model's `attributes\` folder.<br>2. Fix `InsertCastUnitOpenApi` so it reliably creates sheets 1, 2, 3, 4 without failing. |
| **Phase 2** | `DrawingLayoutOptimizer.cs` | 1. Enforce strict **1:75 scale** on Sheet 1 for panels $>6\text{ m}$.<br>2. Filter views per sheet: Sheet 1 keeps `TOP IN FORM` only; Sheet 2 gets `3D VIEW` + `END VIEW`.<br>3. Relocate `TOP IN FORM` to center $(X=145, Y=160)$ safely clear of the BOM zone ($X \ge 285$). |
| **Phase 3** | `DrawingPostProcessor.cs` | 1. **Dimension De-duplication**: Compare all dimension sets; remove duplicates with identical coordinates.<br>2. **Tiered Offset Stacking**: Assign 6 distinct offset bands ($+12\text{ mm}$ to $+62\text{ mm}$).<br>3. Set `ShortDimension = Outside`. |
| **Phase 4** | `DrawingPostProcessor.cs` | 1. Suppress redundant `RECESS PROFILE` text.<br>2. Implement orthogonal leader routing into top ($Y \in [215, 260]$) and bottom ($Y \in [25, 70]$) corridors.<br>3. Sort marks by X-coordinate to prevent leader line crossing. |
| **Phase 5** | `CivilDrawingBatchExtractor.cs` | 1. Pre-populate model UDAs (`STRENGTH_28DAY`, `STRIPPING_STRENGTH`, `DRAWN_BY`, `CHECKED_BY`) before generating drawings.<br>2. Collate exported sheets 1–4 into a single 4-page PDF. |

---

## Next Steps

Would you like to:
1. **Focus on Phase 1 & 2 first**: Fix the Open API multi-sheet creation so it generates all 4 sheets with correct scales (1:75) and no view collisions?
2. **Focus on the Post-Processor (Phase 3 & 4)**: Enhance `DrawingPostProcessor.cs` to eliminate dimension collisions and sort leader lines into neat corridors?
3. **Inspect the attribute files**: Verify the exact `.cud` files available in the Paisley model's `attributes` folder to ensure clean Open API creation?

---
