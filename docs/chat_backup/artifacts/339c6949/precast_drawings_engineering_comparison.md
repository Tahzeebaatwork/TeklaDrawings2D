# Master Engineering Comparison & Review: Precast Concrete Wall Panels
**Project:** Paisley Tower (Project Code: PTR / P22-132)  
**Manufacturer / Precast Detailer:** Stubbe's Precast  
**Checking Engineer of Record:** HR | **Approval Status:** Rev 2 — Issued for Fabrication  
**Drawing Set Analyzed (9 Files / 38 Total Sheets):**  
`W10-48`, `W10-69`, `W10-72`, `W10-73`, `W10-78`, `W10-123`, `W10-125`, `W10-132`, `W10-178`

---

## 1. Executive Summary & Scope

This comprehensive technical report provides an exhaustive engineering comparison and review of all **nine precast wall panel drawing packages (38 sheets total)** for the Paisley Tower structure. Every drawing in this set has reached **Revision 2 ("Issued for Fabrication")** and has been signed off by checking engineer **HR**.

### Primary Panel Classifications
1. **Full-Length Typical Exterior Panels (9,366 mm span):**  
   - `W10-48`, `W10-69`, `W10-72`, `W10-73`, `W10-125`, `W10-132`, and `W10-178`.
   - Dimensions: 9,366 mm (L) x 2,975 mm (H) x 254 mm (T) (10 inches).
   - Concrete volume: **6.05 yd³** | Panel dead weight: **~24,820 lbs** (~11.25 metric tons).
2. **Intermediate Reduced-Span Panel (`W10-78`):**  
   - Dimensions: 5,120 mm (L) (max profile 6,000 mm) x 3,000 mm (H) x 254 mm (T).
   - Concrete volume: **4.53 yd³** | Panel dead weight: **18,305 lbs** (~8.30 metric tons).
3. **Corner / End Reduced-Span Panel (`W10-123`):**  
   - Dimensions: 6,260 mm (L) (max profile 6,514 mm) x 2,975 mm (H) x 254 mm (T).
   - Concrete volume: **4.02 yd³** | Panel dead weight: **16,583 lbs** (~7.52 metric tons).

```mermaid
flowchart TD
    ROOT["Paisley Tower Precast Panels (9 Drawing Packages / 38 Sheets)"] --> TYP["Standard 9,366 mm Panels (6.05 yd³ / ~24.8k lbs)"]
    ROOT --> SPEC["Reduced Span Panels"]

    TYP --> G1["Standard Williams Splice Group<br/>(8x SP25 + 2x SP15 + 1x SP30)"]
    TYP --> G2["Special Splice Anomaly: W10-73<br/>(9x SP15 Only - 0x SP25 / 0x SP30) ⚠️"]

    G1 --> P1["Weld Plate P-602 (13mm w/ Stud)<br/>W10-48, W10-69, W10-132, W10-178"]
    G1 --> P2["Weld Plate P-772 (13mm w/ Stud)<br/>W10-72, W10-125"]

    SPEC --> S1["W10-123 (6,260 mm / 16.5k lbs)<br/>4x Lifters | 0x Weld Plates | 1,361 Bars"]
    SPEC --> S2["W10-78 (5,120 mm / 18.3k lbs)<br/>2x Lifters Only ⚠️ | 2x P-616 Plates | GT100 Tubes"]
```

---

## 2. Master Side-by-Side Comparison Matrix (All 9 Panels)

| Engineering Parameter | [W10-48](file:///d:/compareing%20file/Tahseen/P22-132.W10-48.Rev%202.pdf) | [W10-69](file:///d:/compareing%20file/Tahseen/P22-132.W10-69.Rev%202.pdf) | [W10-72](file:///d:/compareing%20file/Tahseen/P22-132.W10-72.Rev%202.pdf) | [W10-73](file:///d:/compareing%20file/Tahseen/P22-132.W10-73.Rev%202.pdf) | [W10-78](file:///d:/compareing%20file/Tahseen/P22-132.W10-78.Rev%202.pdf) | [W10-123](file:///d:/compareing%20file/Tahseen/P22-132.W10-123.Rev%202.pdf) | [W10-125](file:///d:/compareing%20file/Tahseen/P22-132.W10-125.Rev%202.pdf) | [W10-132](file:///d:/compareing%20file/Tahseen/P22-132.W10-132.Rev%202.pdf) | [W10-178](file:///d:/compareing%20file/Tahseen/P22-132.W10-178.Rev%202.pdf) |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Total Sheets** | 5 Pages | 5 Pages | 4 Pages | 5 Pages | 3 Pages | 3 Pages | 4 Pages | 4 Pages | 5 Pages |
| **Units Reqd.** | 1 | 1 | 1 | 1 | 1 | 1 | 1 | 1 | 1 |
| **Span Length (mm)** | 9,366 | 9,366 | 9,366 | 9,366 | 5,120 (max 6,000)| 6,260 (max 6,514)| 9,366 | 9,366 | 9,366 |
| **Height (mm)** | 2,975 | 2,975 | 2,975 | 2,975 | 3,000 | 2,975 | 2,975 | 2,975 | 2,975 |
| **Thickness (mm / in)** | 254 (10") | 254 (10") | 254 (10") | 254 (10") | 254 (10") | 254 (10") | 254 (10") | 254 (10") | 254 (10") |
| **Panel Weight (lbs)** | **24,822** | **24,822** | **24,829** | **24,766** | **18,305** | **16,583** | **24,818** | **24,827** | **24,822** |
| **Concrete Volume (yd³)** | **6.05** | **6.05** | **6.05** | **6.05** | **4.53** | **4.02** | **6.05** | **6.05** | **6.05** |
| **28-Day Strength (PSI)** | 6,000 | 6,000 | 6,000 | 6,000 | 6,000 | 6,000 | 6,000 | 6,000 | 6,000 |
| **Stripping Strength (PSI)**| 3,500 | 3,500 | 3,500 | 3,500 | 3,500 | 3,500 | 3,500 | 3,500 | 3,500 |
| **Min. Concrete Cover** | 25 mm | 25 mm | 25 mm | 25 mm | 25 mm | 25 mm | 25 mm | 25 mm | 25 mm |
| **Exposure Class / Air** | F2 (4%-7%)| F2 (4%-7%)| F2 (4%-7%)| F2 (4%-7%)| F2 (4%-7%) | F2 (4%-7%) | F2 (4%-7%)| F2 (4%-7%)| F2 (4%-7%)|
| **Lifting Anchors (P-205)**| **4** (12k lb)| **4** (12k lb)| **4** (12k lb)| **4** (12k lb)| **2 Only ⚠️** | **4** (12k lb)| **4** (12k lb)| **4** (12k lb)| **4** (12k lb)|
| **Grout Tubes: GT75-686** | 2 | 2 | 2 | 2 | 0 | 1 | 2 | 2 | 2 |
| **Grout Tubes: GT75-1219**| 8 | 8 | 8 | 8 | 0 | 8 | 8 | 8 | 8 |
| **Grout Tubes: GT76-254** | 6 | 6 | 6 | 6 | 3 | 6 | 6 | 6 | 6 |
| **Grout Tubes: GT100-686**| 0 | 0 | 0 | 0 | **1** | 0 | 0 | 0 | 0 |
| **Grout Tubes: GT100-1219**| 1 | 1 | 1 | 1 | **6** | 0 | 1 | 1 | 1 |
| **Williams Splice: SP15** | 2 | 2 | 2 | **9 ⚠️** | 0 | 1 | 2 | 2 | 2 |
| **Williams Splice: SP25** | 8 | 8 | 8 | **0 ⚠️** | 5 | 8 | 8 | 8 | 8 |
| **Williams Splice: SP30** | 1 | 1 | 1 | **0 ⚠️** | 1 | 0 | 1 | 1 | 1 |
| **Bracing Inserts (P-300)**| 5 | 5 | 5 | 5 | 4 | 4 | 5 | 5 | 5 |
| **Embed Plates** | **P-602** (1x)| **P-602** (1x)| **P-772** (1x)| **P-602** (1x)| **P-616** (2x)| **None** | **P-772** (1x)| **P-602** (1x)| **P-602** (1x)|
| **MEP Box & Conduit** | Yes (1+1) | Yes (1+1) | Yes (1+1) | Yes (1+1) | **None ⚠️** | Yes (1+1) | Yes (1+1) | Yes (1+1) | Yes (1+1) |
| **Total Rebar Count** | 279 | 279 | 256 | 698 | 112 | 1,361 | 889 | 1,279 | 695 |
| **Est. Rebar Steel Wt** | ~1,164 lbs | ~1,164 lbs | ~1,172 lbs | ~1,172 lbs | ~589 lbs | ~820 lbs | ~1,154 lbs | ~1,172 lbs | ~1,164 lbs |
| **Drafter & Date** | KJ (23.05.23)| VSB(30.05.23)| KJ (01.05.23)| VSB(12.06.23)| SJN(25.04.23)| SS (01.05.23)| KJ (01.05.23)| KJ (17.05.23)| VSB(26.05.23)|
| **Checking Engineer** | HR (23.05.23)| HR (30.05.23)| HR (02.05.23)| HR (12.06.23)| HR (05.05.23)| HR (01.05.23)| HR (02.05.23)| HR (17.05.23)| HR (26.05.23)|

---

## 3. Individual Sheet-by-Sheet Breakdowns (All 38 Pages)

Every sheet in each drawing set serves a dedicated engineering and shop fabrication function:

### Package 1: [P22-132.W10-48.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-48.Rev%202.pdf) (5 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Forming & Hardware Layout. Exterior elevation, overall dimensions (9,366 x 2,975 mm), 4x P-205 lifters, grout tube spacing, P-602 plate at (x=2290 mm), P-300 inserts, conduit & box coordinates, sill and drip edge profiles.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D Isomeric View & Exterior Reveals. Shows 3D geometry, chamfer specifications (B, T, E), V-reveals (13x13 mm), and 4-tone paint color elevation.
* **Sheet 3 (Page 3 - Scale 1:35):** Rebar Placement Elevation (Side A / Form Side). Primary horizontal/vertical rebar cage, spacing around grout tubes, lap splices, and corner diagonal bars. Concise Bill of Materials table.
* **Sheet 4 (Page 4 - Scale 1:35):** Rebar Placement Elevation (Side B / Trowel Side & Sections). Section A-A, Section B-B, Section C-C through grout tubes, showing rebar cover (25 mm) and tie patterns.
* **Sheet 5 (Page 5):** Reinforcing Bill of Materials. Full bar bending schedule (BBS) listing bent bar shapes (T1, 14, 17, TS5_1, TS67_2), pin diameters, cut lengths, and straight bar counts.

### Package 2: [P22-132.W10-69.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-69.Rev%202.pdf) (5 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Panel Geometry, Hardware & Blockouts. Window openings, 127x127 mm ledge profile, 4x P-205 lifters, GT75/GT76/GT100 tubes, P-602 plate, and Hardware BOM.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D View, Architectural Profiles & Finishes. Isometric view, Section A-A (ledge), Section B-B (drip edge 19x51x203 mm), Section C-C (sill wash), Section D-D (V-reveal).
* **Sheet 3 (Page 3 - Scale 1:35):** Form-Side Rebar Placement & Section Details. Shows rebar layout, perimeter trim bars around window cutout, TS5_1 diagonal bars, and tie spacing.
* **Sheet 4 (Page 4 - Scale 1:35):** Trowel-Side Rebar Placement & Sections. Section cuts through Williams splices, showing hairpins at P-205 anchors and straight bar ties.
* **Sheet 5 (Page 5):** Reinforcing Bill of Materials. Bar schedule: RB10M 0040 to RB25M 0139, total 279 bars.

### Package 3: [P22-132.W10-72.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-72.Rev%202.pdf) (4 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Forming & Embed Layout. 9,366 mm panel profile, hardware BOM featuring **P-772 embed plate**, 4x P-205 anchors, grout tubes, and conduit box.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D View & Profiles. Isometric drawing, sill profile, drip edge, and paint boundaries for Chantilly Lace OC-65, Silhouette AF-655, and Thunder AF-685.
* **Sheet 3 (Page 3 - Scale 1:75):** Combined Reinforcement Placement & Sections. Rebar elevations showing bar layouts for both faces and concise rebar BOM table.
* **Sheet 4 (Page 4):** Reinforcing Bill of Materials. Complete BBS table: 256 total bars (162 bent, 94 straight) | ~1,172 lbs steel.

### Package 4: [P22-132.W10-73.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-73.Rev%202.pdf) (5 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Forming Layout & Hardware. **CRITICAL:** Features **9x SP15-457 couplers** (no SP25/SP30), 4x P-205 lifters, GT tubes, P-602 plate, and hardware table.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D View & Architectural Sections. Isometric view, chamfers, V-reveals, drip edges, and paint layout.
* **Sheet 3 (Page 3 - Scale 1:35):** Rebar Placement Elevation (Side A). 604 bent rebar layout, heavy tie confinement around the 9x SP15 splice tubes.
* **Sheet 4 (Page 4 - Scale 1:35):** Rebar Placement Elevation (Side B) & Sections. Transverse sections detailing cover, anchor ties, and opening diagonal trim bars.
* **Sheet 5 (Page 5):** Reinforcing Bill of Materials. Detailed bending schedule: 698 total bars.

### Package 5: [P22-132.W10-78.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-78.Rev%202.pdf) (3 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Geometry, Profiles, Hardware & 3D View (All-In-One). 5,120 mm panel span, **2x P-205 lifters ONLY ⚠️**, 6x GT100-1219 tubes, **2x P-616 plates**, 4x P-300 inserts, 3D view, and hardware BOM.
* **Sheet 2 (Page 2 - Scale 1:50):** Reinforcing Layout & Concise Rebar BOM. Longitudinal elevation and transverse sections showing Grade 400W rebar layout and Bill of Materials.
* **Sheet 3 (Page 3):** Reinforcing Bill of Materials. Bar schedule: RB10M 0062 to RB25M 0138 (112 total bars | ~589 lbs steel).

### Package 6: [P22-132.W10-123.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-123.Rev%202.pdf) (3 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Geometry, Profiles, Hardware & 3D View. 6,260 mm span, 4x P-205 lifters, GT75/GT76 tubes, 4x P-300 inserts, 1x SP15, 8x SP25, 3D view, and hardware BOM (**NO embed plates**).
* **Sheet 2 (Page 2 - Scale 1:50):** Reinforcing Placement & Sections. High-density rebar cage layout (1,361 bars), tight stirrups and ties, and concise BOM table.
* **Sheet 3 (Page 3):** Reinforcing Bill of Materials. Full bar schedule with 40 unique rebar marks.

### Package 7: [P22-132.W10-125.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-125.Rev%202.pdf) (4 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Panel Forming & Hardware. 9,366 mm span, 4x P-205 lifters, **P-772 embed plate**, GT75/GT76/GT100 tubes, 5x P-300 inserts, and hardware BOM.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D View, Ledges & Sill Profiles. Isometric view, 127x127 mm ledge details, drip edge, and paint boundaries.
* **Sheet 3 (Page 3 - Scale 1:75):** Rebar Layout & View B. Rebar elevations for both faces and concise rebar BOM.
* **Sheet 4 (Page 4):** Reinforcing Bill of Materials. Full BBS: 889 total bars (797 bent, 92 straight).

### Package 8: [P22-132.W10-132.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-132.Rev%202.pdf) (4 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Forming & Embed Layout. 9,366 mm span, 4x P-205 lifters, P-602 plate, GT75/GT76/GT100 tubes, P-300 inserts, conduit & box.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D View & Profiles. Isometric drawing, drip edge, sill profile, and 4-tone paint specifications including Etruscan AF-355.
* **Sheet 3 (Page 3 - Scale 1:75):** Reinforcing Layout & Placement. Rebar elevations showing 1,279 bars and concise rebar BOM.
* **Sheet 4 (Page 4):** Reinforcing Bill of Materials. Full bar bending schedule table.

### Package 9: [P22-132.W10-178.Rev 2.pdf](file:///d:/compareing%20file/Tahseen/P22-132.W10-178.Rev%202.pdf) (5 Pages)
* **Sheet 1 (Page 1 - Scale 1:75):** Forming & Hardware Layout. 9,366 mm span, 4x P-205 lifters, P-602 plate, GT tubes, P-300 inserts, and hardware BOM.
* **Sheet 2 (Page 2 - Scale 1:50):** 3D View & Profiles. Isometric view, sill and drip edge sections, and paint schedule.
* **Sheet 3 (Page 3 - Scale 1:40):** Rebar Placement Elevation (Side A). Bar placement on form face with corner diagonal trim bars.
* **Sheet 4 (Page 4 - Scale 1:35):** Rebar Placement Elevation (View B) & Sections. Trowel face rebar, sections through splice tubes, and concise BOM table.
* **Sheet 5 (Page 5):** Reinforcing Bill of Materials. Full BBS: 695 total bars (601 bent, 94 straight).

---

## 4. Architectural Notches, Ledges, Sills & Profiles

Precast concrete panels incorporate intricate functional recesses, corbels, and architectural details that require precise formwork tolerance:

```mermaid
flowchart TD
    subgraph ArchitecturalProfiles["Panel Architectural Profiles & Cutouts"]
        A["Continuous Bearing Ledge<br/>127 mm Deep x 127 mm High<br/>Supports Precast Planks/Slabs"]
        B["Drip Edge Profile<br/>19 x 51 x 203 mm Notch<br/>Capillary Break at Window Head"]
        C["Window Sill Profile<br/>254 mm Thick w/ 13 mm Wash<br/>Outward Water Shedding"]
        D["Aesthetic V-Reveals<br/>13 x 13 mm (45° Chamfer)<br/>Facade Rhythm Across Joints"]
    end
```

1. **Continuous Structural Bearing Ledge (Notch / Corbel):**
   * **Dimensions:** 127 mm horizontal depth x 127 mm vertical drop (5" x 5" corbel seat) cast into the interior (trowel) face.
   * **Engineering Function:** Provides direct bearing support for precast prestressed hollowcore floor slabs or double-tee floor beams.
   * **Reinforcement:** Reinforced with continuous 15M longitudinal bars and closed TS5_1/TS67_2 stirrups to resist horizontal sliding and vertical bearing shear.
2. **Window Openings & Cutouts:**
   * Spandrel window openings (typical 1,830 mm to 2,125 mm wide) cut through the panel thickness.
   * **Re-entrant Corner Reinforcement:** Every re-entrant opening corner is reinforced with 2x 15M diagonal trim bars ($45^\circ$) extending minimum 600 mm past the corner to arrest shrinkage stress concentrations.
3. **Typical Drip Edge Notch:**
   * **Dimensions:** 19 mm drop x 51 mm recess x 203 mm length at window heads and panel soffits.
   * **Engineering Function:** Acts as an air-gap capillary break to prevent rainwater running back along the horizontal ceiling/soffit into window head flashing.
4. **Window Sill Wash / Sloped Profile:**
   * 254 mm wall thickness sloping down by **13 mm** (1/2" pitch) to the exterior drip edge to shed pooling water outward.
5. **V-Reveals & Chamfers:**
   * **'V' Reveals:** 13 mm x 13 mm (1/2" x 1/2") with clean 45° chamfered profiles cast into the form face.
   * **Perimeter Chamfers:** 19 mm chamfers (Trowel Side, Form Side, End 1, End 2, Side A, Side B) to prevent spalling and edge chipping during stripping, transit, and crane maneuvering.

---

## 5. Splicing, Grout Tubes & Dowel Mechanics

The vertical structural continuity of the Paisley Tower shear walls relies on the composite interaction of **Williams Splice couplers, corrugated grout tubes, high-strength cementitious grout, and projecting foundation dowels**:

```mermaid
sequenceDiagram
    participant F as Lower Floor / Foundation
    participant D as Projecting Dowel (15M / 25M / 30M)
    participant GT as Grout Tube (GT75 / GT100)
    participant C as Williams Splice (SP15 / SP25 / SP30)
    participant G as Non-Shrink Grout (>= 7,000 PSI)

    Note over F,D: Dowel cast into lower structure with specified projection
    Note over GT,C: Precast panel lowered over projecting dowel
    D->>GT: Enters tube and threads into coupler sleeve
    Note over GT,G: Pressure grouting via bottom injection port
    G->>GT: Fills tube completely until steady overflow at top vent
    Note over D,C: Cured grout develops > 125% bar yield strength (Type 2 Splice)
```

### Technical Specifications of Splicing Hardware
1. **Williams Splice Couplers:**
   * **`SP15-457`:** Splice sleeve for 15M deformed rebar. Overall sleeve length = 457 mm (~18 inches).
   * **`SP25-1067`:** Splice sleeve for 25M deformed rebar. Overall sleeve length = 1,067 mm (~42 inches).
   * **`SP30-1219`:** Splice sleeve for 30M deformed rebar. Overall sleeve length = 1,219 mm (~48 inches).
2. **Corrugated Grout Tubes:**
   * **`GT75-686` & `GT75-1219`:** 75 mm (3") diameter semi-rigid corrugated tubes (lengths 686 mm and 1,219 mm).
   * **`GT76-254`:** 76 mm (3") diameter tube x 254 mm length.
   * **`GT100-686` & `GT100-1219`:** 100 mm (4") diameter corrugated tubes (lengths 686 mm and 1,219 mm).

### Splicing Variance Analysis Across Panels
* **Standard Splice Configuration (`W10-48`, `W10-69`, `W10-72`, `W10-125`, `W10-132`, `W10-178`):**
  * Contains **8x SP25-1067** (primary vertical tension/compression splices), **2x SP15-457** (secondary shear dowels), and **1x SP30-1219** (heavy boundary dowel).
* ⚠️ **CRITICAL ANOMALY — Panel `W10-73`:**
  * Uses **9x SP15-457 couplers ONLY**. It contains **ZERO SP25 or SP30 couplers**.
  * **Site Action:** Foundation and lower floor dowels for W10-73 MUST be 15M bars. Standard 25M dowels will NOT fit into SP15 sleeves.
* **Panel `W10-78`:** Uses **5x SP25-1067** + **1x SP30-1219** inside larger **GT100 tubes (100 mm Ø)** to accommodate larger placement tolerances.
* **Panel `W10-123`:** Uses **8x SP25-1067** + **1x SP15-457** (omits SP30).

---

## 6. Hardware Catalog & Structural Specifications

| Hardware Mark | Item Description | Dimensions / Rating | Quantity / Locations | Primary Engineering Function |
| :--- | :--- | :--- | :--- | :--- |
| **`P-205`** | Forged Erection Anchor | **12,000 lbs** Safe Working Load | 4 per panel (2 on `W10-78` ⚠️) | Demolding, bed tilting, transport & crane erection rigging. |
| **`P-300`** | Coil / NC Threaded Insert | 19 mm Ø (3/4" NC thread) | 5 per panel (4 on `W10-78`, `W10-123`) | Connection of temporary diagonal tubular pipe braces. |
| **`P-602`** | Structural Embed Plate | 13 mm thick steel plate w/ studs | 1 unit on `W10-48`, `69`, `73`, `132`, `178` | Field welding to structural floor diaphragm or column embed. |
| **`P-772`** | Structural Embed Plate | 13 mm thick plate w/ altered studs | 1 unit on `W10-72`, `W10-125` | Alternate stud pattern for interface with steel beam seats. |
| **`P-616`** | Square Steel Embed Plate | 13 mm x 203 mm x 203 mm | **2 units** on `W10-78` ONLY | Dual structural connection plates for intermediate shear wall. |
| **`CNDT`** | Electrical Rigid Conduit | 19 mm Ø (3/4") | 1 run per panel (omitted on `W10-78`) | Internal electrical conduit path for building power/data. |
| **`EB-S-PL`**| Single Gang Plastic Box | Standard single gang box | 1 box per panel (omitted on `W10-78`) | Flush-mounted electrical receptacle/switch outlet. |

---

## 7. Bar Bending Schedules (BBS) & Rebar Detailing

All reinforcing steel conforms to **CSA G30.18 Grade 400W** (weldable, yield strength $f_y = 400\text{ MPa}$ / 58,000 PSI).

### Typical Bent Rebar Schedule (Standard Panels: `W10-48`, `W10-69`, `W10-125`, `W10-178`)

| Rebar Mark | Bar Size | Shape Type | Pin Ø (mm) | Cut Length (mm) | Shape Dimensions (mm) | Primary Detailing Location |
| :--- | :---: | :---: | :---: | :---: | :--- | :--- |
| **`RB10M 0040`** | 10M | T1 (Closed Tie) | 60 | 3,790 | A:160, B:1675, C:160, D:1675, E:75, F:75 | Perimeter beam column ties around panel edges. |
| **`RB10M 0046`** | 10M | 17 (U-Stirrup) | 60 | 760 | A:330, B:160, C:330 | Ledge corbel shear reinforcement. |
| **`RB10M 0049`** | 10M | T1 (Small Tie) | 40 | 890 | A:190, B:195, C:190, D:195, E:85, F:85 | Confinement ties around GT75 grout tubes. |
| **`RB10M 0050`** | 10M | Unknown (Horiz.)| — | 4,240 | Straight with hook extensions | Longitudinal face reinforcement. |
| **`RB10M 0051`** | 10M | TS5_1 (Corner) | 60 | 750 | A:255, B:255, C:255 ($45^\circ$ diagonal) | Crack-control trim bars at window opening corners. |
| **`RB10M 0052`** | 10M | TS67_2 (Spiral) | 40 | 1,090 | A:160, B:280, C:160, D:280, E:160, F:100, G:100 | High-confinement burst ties around Williams splices. |
| **`RB10M 0125`** | 10M | 14 (Z-Bar) | 60 | 860 | A:140, B:210, C:140, D:200, E:100, F:100, G:405 | Offset trim bar at door/window jambs. |
| **`RB10M 0135`** | 10M | Straight Hook | — | 1,690 | Straight bar with end hooks | Vertical shear reinforcement between tubes. |
| **`RB15M 0068`** | 15M | Straight Hook | — | 1,140 | Straight 15M bar | Edge trimmer bar along bearing ledge. |
| **`RB25M 0139`** | 25M | 17 (Heavy U) | 150 | 2,380 | A:210, B:2085, C:210 | Heavy lifting anchor load distribution hairpin. |

---

## 8. Heavy Rigging, Demolding & Lifting Engineering Calculations

```mermaid
flowchart TD
    A["Panel Dead Weight (W)"] --> B["Apply Bed Suction Factor (K_s = 1.30)"]
    B --> C["Stripping Force: F_strip = W x 1.30"]
    C --> D["Divide by Number of Anchors (N)"]
    D --> E["Compare to Anchor Working Load (12,000 lbs)"]
    
    E --> F1["Standard Panel (N=4): F_anchor = 8,067 lbs (SAFE, 67% Capacity)"]
    E --> F2["Panel W10-78 (N=2): F_anchor = 11,898 lbs (CRITICAL, 99.1% Capacity) ⚠️"]
```

### 1. Typical 9,366 mm Panels (`W10-48`, `W10-69`, `W10-72`, etc.)
* **Dead Weight ($W$):** $24,822\text{ lbs}$ (11.26 metric tons).
* **Number of Lifters ($N$):** $4\times\text{ P-205 anchors}$ (12,000 lbs SWL each = 48,000 lbs nominal).
* **Static Erection Rigging:**
  $$\text{Load per Anchor} = \frac{24,822\text{ lbs}}{4} = 6,055.5\text{ lbs}$$
  $$\text{Working Factor of Safety (SWL)} = \frac{12,000}{6,055.5} = 1.98$$
* **Bed Demolding / Stripping Calculation:**
  Applying the PCI Design Handbook form suction factor $K_s = 1.30$ and dynamic factor $K_d = 1.20$:
  $$F_{\text{strip}} = 24,822 \times 1.30 = 32,269\text{ lbs}$$
  $$\text{Force per Anchor} = \frac{32,269\text{ lbs}}{4} = 8,067.2\text{ lbs} \quad (< 12,000\text{ lbs SWL, SAFE})$$

---

### 2. Reduced Span Panel `W10-78` (CRITICAL SAFETY ALERT)
* **Dead Weight ($W$):** $18,305\text{ lbs}$ (8.30 metric tons).
* **Number of Lifters ($N$):** **$2\times\text{ P-205 anchors ONLY}$** (24,000 lbs total SWL).
* **Static Erection Rigging:**
  $$\text{Load per Anchor} = \frac{18,305\text{ lbs}}{2} = 9,152.5\text{ lbs}$$
  $$\text{Working Factor of Safety (SWL)} = \frac{12,000}{9,152.5} = 1.31 \quad (\text{Very narrow margin!})$$
* **Bed Demolding / Stripping Calculation:**
  $$F_{\text{strip}} = 18,305 \times 1.30 = 23,796.5\text{ lbs}$$
  $$\text{Force per Anchor} = \frac{23,796.5\text{ lbs}}{2} = \mathbf{11,898.3\text{ lbs}}$$
* > [!CAUTION]
  > **CRITICAL RIGGING WARNING FOR `W10-78`:**  
  > At $11,898\text{ lbs}$, each anchor is operating at **99.15% of its 12,000 lb Working Load Limit** during initial stripping pull! If bed bond-breaker is inadequate or formwork binds, suction demand will exceed the anchor working limit.  
  > **Mandatory Field Rule:** Panel `W10-78` must NOT be lifted flat from the casting table. The casting bed tilt mechanism must tilt the table to **minimum $70^\circ$** before crane hook attachment to eliminate form suction.

---

## 9. Master Engineer's Drawing Review & Field Execution Plan
*(What an Engineer MUST Include in their Quality Assurance & Execution Plan)*

When submitting, reviewing, or executing these precast drawings on site, the engineer must compile the following **7 Master Action Modules**:

```mermaid
flowchart LR
    M1["1. Master Drawing & Revision Register"] --> M2["2. Pre-Pour Fabrication Verification Plan"]
    M2 --> M3["3. Demolding & Stripping Protocol"]
    M3 --> M4["4. Heavy Rigging & Crane Plan"]
    M4 --> M5["5. Temporary Bracing Engineering Plan"]
    M5 --> M6["6. Grouting & Splice Quality Assurance"]
    M6 --> M7["7. Architectural Envelope & NCR Log"]
```

### Module 1: Master Drawing & Revision Register
* Log all 9 drawing packages with current revision (`Rev 2`), issue dates, drafters (`KJ`, `VSB`, `SJN`, `SS`), and approver signature (`HR`).
* Maintain a strict "Voided Drawing" protocol on the factory floor to prevent casting from superseded Rev 0 or Rev 1 sheets.

### Module 2: Pre-Pour Fabrication Verification Plan
* **Formwork Geometry:** Check length ($\pm 3$ mm), thickness ($\pm 3$ mm), and squareness via cross-diagonal measurements ($D_1 = D_2 \pm 5$ mm).
* **Profiles & Blockouts:** Verify 127x127 mm corbel ledge, 13x13 mm V-reveals, and drip edge form liners.
* **Rebar Quality:** Verify 25 mm minimum concrete cover using certified plastic chairs. Confirm TS5_1 corner diagonal bars at window corners.
* **Embed Placement:** Sign off on centerlines of lifters P-205, grout tubes GT75/GT100, embed plates P-602/P-772/P-616, and taped electrical conduit/box.

### Module 3: Demolding & Stripping Protocol
* **Maturity / Compressive Break:** Concrete must test $\ge 3,500\text{ PSI}$ before table tilt or stripping.
* **Tilt Table Verification:** Standard panels tilted to $\ge 60^\circ$; panel `W10-78` tilted to $\ge 70^\circ$ before crane attachment.
* **Lifter Clutch Seat:** 12,000 lb ring clutches inspected for full bearing engagement.

### Module 4: Heavy Rigging & Crane Erection Plan
* **Crane Load Chart:** Calculated for max gross pick ($24,829\text{ lbs} + \text{rigging} = 26,500\text{ lbs}$) at maximum working radius.
* **Spreader Bar:** 4-point equalizing spreader bar with certified wire rope slings at $\ge 60^\circ$ sling angle.
* **Weather Limits:** Erection halted if sustained wind speeds exceed $30\text{ km/h}$ or gusts exceed $40\text{ km/h}$.

### Module 5: Temporary Bracing Engineering Plan
* **Brace Design:** Heavy-duty adjustable tubular pipe braces attached to P-300 inserts prior to crane unhooking.
* **Brace Angle:** $45^\circ \pm 5^\circ$ anchored into concrete floor slab deadman anchors with minimum 19 mm wedge anchors.
* **Safety Rule:** Minimum 2 braces per panel; crane hook cannot be released until both braces are pinned and tightened.

### Module 6: Grouting & Splice Quality Assurance Protocol
* **Pre-Erection Survey:** As-built optical laser survey of foundation projecting dowels. Confirm 15M dowels at `W10-73` and 25M dowels at standard panels.
* **Tubes Preparation:** Blast out debris with dry oil-free compressed air.
* **Grout Testing:** Non-shrink cementitious grout (min 7,250 PSI / 50 MPa). Flow cone efflux time measured (target 20–30 s per ASTM C939). Cast 3 test cubes per 10 panels.
* **Pumping:** Pump continuous grout from bottom port until steady, void-free grout discharges from the top inspection tube.

### Module 7: Architectural Envelope & Non-Conformance Log (NCR)
* **Joint Sealant Preparation:** Standard 19 mm (3/4") joint gap verified for backer rod and two-stage silicone sealant.
* **Paint Boundaries:** Inspect 4-tone Benjamin Moore / Gemite textured coatings (Thunder AF-685, Silhouette AF-655, Simply White OC-117, Etruscan AF-355, Chantilly Lace OC-65).
* **Non-Conformance Tracking:** Formal NCR log documenting any chipped chamfers, misaligned tubes, or honeycombing with approved repair engineering procedures.
