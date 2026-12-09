# 📋 Master Execution Plan: Page 2 & Page 3 Detailing & Structural Architecture

---

## 🎯 1. Executive Summary & Objectives

Is plan ka uddeshya **Page 2 (`CU REINF. PLACING`)** aur **Page 3 (`CU SECTIONS 3D`)** ko Engineer Ground Truth (`P22-132.W10-26.Rev_2.pdf`) ke exact standard par lana hai. 

Aapke aur aapke friend ke feedback ke anusaar, drawing mein ye **3 bade structural goals** achieve karne hain:

1. **Native Dimension Tags (Box & Qty Integrated):**
   * Har rebar ke alag floating text box aur `1x, 2x` ko dimension line ke andar **Native Tag (`RightUpperTag` aur `RightLowerTag`)** banana.
   * Jab engineer ya welder box par click kare, toh Tekla UI mein wahi dimension line aur usse judi parallel rebar **glow/highlight** ho.
2. **Pink/Magenta Snap Marks at Exact Hardware Center:**
   * Wall centerline (`anchor`) ko hata kar har rebar ka **actual 2D view point `(X, Y)`** dimension points list mein pass karna, jisse Tekla ke magenta asterisks/crosses seedha rebar ke center par snap hon.
3. **Zero Clutter & Clean Bisections:**
   * Left side ki 15+ parallel vertical lines ko **max 2 clean tiers** mein condense karna.
   * Page 3 par Section A-A, Section B-B, Section C-C aur Longitudinal Plan views ko 11"×17" ANSI B boundary ke andar neat grid mein arrange karna.

---

## 🏗️ 2. Architectural Flow: Before vs After

```mermaid
flowchart TD
    subgraph Before ["Old Architecture (Cluttered & Disconnected)"]
        B1["Model Rebars (15M-4720, etc.)"] --> B2["BuildModelChain (Only 1D Coord saved, 2nd coord = wall centerline anchor)"]
        B2 --> B3["StraightDimensionSet (Points landing on centerline anchor -> Magenta marks in wrong place)"]
        B2 --> B4["Separate Text / Callout (Floating box and '1x, 2x' created separately)"]
        B4 --> B5["Result: 15+ lines, floating boxes overlap, clicking box does NOT highlight line!"]
    end

    subgraph After ["New Native Architecture (Unified & Clean)"]
        A1["Model Rebars (15M-4720, etc.)"] --> A2["BuildModelChain (Exact 2D View Points saved in chain.Points)"]
        A2 --> A3["StraightDimensionSet with Native Tags"]
        A3 --> A3a["PointList pts = chain.Points (Magenta snap marks land exactly at rebar centers)"]
        A3 --> A3b["RightUpperTag = Rectangular Box with SizeText (e.g. 15M-4720)"]
        A3 --> A3c["RightLowerTag = Unboxed QtyText (e.g. 2x)"]
        A3 --> A4["Result: Single unified Tekla object, click-to-highlight works, 0 floating text clutter!"]
    end
```

---

## 🛠️ 3. Step-by-Step Technical Execution Procedure

### Step 1: Data Model Expansion in `PlacingModelRebuild.cs`
* **File:** `src/Drawings/PlacingModelRebuild.cs`
* **Change:** `ModelPlacingChain` class mein actual 2D coordinates list add karna:
  ```csharp
  private sealed class ModelPlacingChain
  {
      // ... existing fields ...
      public List<Point> Points = new List<Point>(); // Actual 2D rebar view coordinates
  }
  ```
* **Impact:** Dimension engine ko rebar ke exact `(X, Y)` view coordinates available honge.

---

### Step 2: Actual 2D Rebar Centers Capture in `BuildModelChain`
* **File:** `src/Drawings/PlacingModelRebuild.cs` (`BuildModelChain`)
* **Change:**
  ```csharp
  var stations = new List<double>();
  var points = new List<Point>();
  foreach (Point center in bar.Centers)
  {
      Point viewPoint = PanelAxis.ToView(center, bar.Host);
      if (viewPoint == null) continue;
      stations.Add(bar.EndView ? viewPoint.X : viewPoint.Y);
      points.Add(new Point(viewPoint.X, viewPoint.Y, 0.0));
  }
  ```
* **Impact:** Wall centerline (`anchor`) par projection band ho jayegi. Real rebar view coordinates capture honge.

---

### Step 3: Native Tag Creation & Snap Point Injection in `CreateModelFace`
* **File:** `src/Drawings/PlacingModelRebuild.cs` (`CreateModelFace`)
* **Changes:**
  1. **Points Assembly:**
     * `pts.Add(new Point(station, anchor, 0.0))` ko replace karke `chain.Points` se actual 2D coordinates inject honge.
  2. **Dimension Attributes & Tags:**
     * `attrs.DimensionType = DimensionSetBaseAttributes.DimensionTypes.Relative;`
     * **RightUpperTag (Boxed):**
       ```csharp
       var ceUpper = new ContainerElement();
       ceUpper.Frame.Type = FrameTypes.Rectangular;
       ceUpper.Frame.Color = DrawingColors.Red;
       var teSize = new TextElement(chain.SizeText);
       teSize.Font.Name = "Arial Narrow";
       teSize.Font.Height = 1.8;
       teSize.Font.Color = DrawingColors.Red;
       ceUpper.Add(teSize);
       attrs.RightUpperTag = ceUpper;
       ```
     * **RightLowerTag (Unboxed Quantity):**
       ```csharp
       if (!string.IsNullOrEmpty(chain.QtyText))
       {
           var ceLower = new ContainerElement();
           ceLower.Frame.Type = FrameTypes.None;
           var teQty = new TextElement(chain.QtyText);
           teQty.Font.Name = "Arial Narrow";
           teQty.Font.Height = 1.8;
           teQty.Font.Color = DrawingColors.Red;
           ceLower.Add(teQty);
           attrs.RightLowerTag = ceLower;
       }
       ```
  3. **Purge Disconnected Callout Call:**
     * `InsertPlacingCallout` / separate text call ko remove karna taaki floating duplicate labels na banein.

---

### Step 4: Page 2 `TOP IN FORM` View Alignment & Bisection
* **File:** `src/Drawings/PrecastDimensionPostProcessor.cs` (`CleanPlacingCore`)
* **Changes:**
  * Elevation view scale ko **1:30 fixed** rakhna.
  * Right-bottom keepout zone ($X \ge 355\text{ mm}$, $Y \ge 85\text{ mm}$) ko clear rakhna taaki title block aur BOM se zero collision ho.
  * Transverse stirrup spacing ko 2-tier spacing chain format mein rakhna: `8@203=1 624`.

---

### Step 5: Page 3 (`CU SECTIONS 3D`) Grid Placement & Detailing
* **File:** `src/Drawings/PrecastDimensionPostProcessor.cs` (`CleanSections`)
* **Changes:**
  * Front elevation view ko Page 3 se permanently off-sheet park karna (kyunki elevation Page 2 par hai).
  * Section A-A (Master Section) ko left half (40% width) par neatly position karna.
  * Baaki Section views (Section B-B, Section C-C, 3D view, Longitudinal Plan cut) ko right half par 2-column grid mein scale 1:30 / 1:50 par arrange karna.
  * Har cut bar ke cross-section dots aur leg callouts ko visible rakhna.

---

### Step 6: Build, Smoke Test & Verification
* Run `dotnet build -c Release -p:Platform=x64` (Verify 0 Warnings, 0 Errors).
* Execute test run on Tekla for `W10-26`.
* Verify Document Manager and open sheet in Tekla.

---

## 📊 4. Drawings Mein Visibly Kya Badlav Dikhega?

| Item | Pehle (Before) | Ab Naya Structure (After) |
| :--- | :--- | :--- |
| **Top Left Vertical Lines** | 15+ parallel lines khadi ho rahi theen | Sirf 1–2 clean dimension lines with staggered tags |
| **Labels & Boxes** | Floating text boxes jo lines se alag the | Dimension line ke saath jude native boxed tags |
| **Click / Tap Behavior** | Box click karne par line highlight nahi hoti thi | Box click karne par dimension line aur rebar glow/highlight |
| **Magenta Snap Points** | Centerline par aate the (rebar se door) | Har rebar / hardware ke exact center par |
| **Page 2 Elevation View** | BOM table ke upar takra rahi thi | Centered 1:30 scale with safe BOM margins |
| **Page 3 Sections** | Scattered views ya overlapping | Clean structured grid (Master Section Left, Details Right) |
| **BBS Table** | Hamesha last page par | Stamped `PAGE - 4` (ya `PAGE - N`) without fail |

---

## 🚀 5. Action Required

Agar aap is plan se sehmat hain, toh hum **Step 1 se Step 5** ko codebase mein implement karke test run karenge.
