# 🚀 Master Action Plan: Page 2, Page 3 & 4 Resolution (Per Kartik Sir's Review)

Yeh document aapke batae hue teeno major problems ka **comprehensive end-to-end plan** hai:
1. **Sheet Numbering / Role Mismatch**: Humare Tekla mein Page 2 & 3 galti se **Page 4** par stamp ho jaate hain.
2. **Kartik Sir Ka Feedback**: Rebar tags plain text hain, click/snap points galat hain, quantities unlinked/hardcoded hain.
3. **Bisection & View Overlapping**: Views aapas mein overlap ho rahe hain aur section planes misaligned hain.

---

## 🧭 Problem 1: Page Numbering Mismatch (Page 2 & 3 ➔ Page 4 Pe Kyun Aa Rahe Hain?)

### Root Cause Samjhein:
Codebase ke andar do alag-alag sheet numbering maps chal rahe the:

```
📄 Engineer Target Booklet (4-Page Booklet):
   • PAGE - 1: Hardware / Shop Elevation
   • PAGE - 2: Sections & 3D (A-A, B-B, C-C, 3D view)
   • PAGE - 3: Rebar Placing (TOP IN FORM, END 2, VIEW A)
   • PAGE - 4: Rebar BBS Schedule Table

🖥️ Humare Tekla / Macro Pipeline Mein Kya Ho Raha Hai:
   1. PG1 macro banata hai Sheet - 1 (Hardware)
   2. PG2 macro banata hai Sheet - 2 (Rebar Placing)
   3. PG3 macro banata hai Sheet - 3 (Rebar Table)
   4. LocalDrawingMacroRunner Sections sheet ko Sheet - 4 par insert karta hai!
   5. Aur collate_production_booklet.py jab stamp karta hai, toh role mapping mismatch ki wajah se Placing aur Sections sheets aapas mein swap ho kar Title Block mein "PAGE - 4" likh deti hain!
```

---

## 🏗️ Architectural Strategy: 4 Core Pillars

```mermaid
flowchart TD
    subgraph Pillar1 ["Pillar 1: Sheet Role & Numbering Alignment"]
        P1A["Fix LocalDrawingMacroRunner sheet creation order"]
        P1B["Sync SheetRole.cs RoleForSheetNumber (1=Hardware, 2=Sections, 3=Placing, 4=BBS)"]
        P1C["Align collate_production_booklet.py stamping order"]
    end

    subgraph Pillar2 ["Pillar 2: Kill Plain Text (Kartik Sir Point 1 & 3)"]
        P2A["CastUnitBomScanner.cs (Live model manifest)"]
        P2B["Replace new Text with Tekla.Structures.Drawing.Mark"]
        P2C["Dynamic Quantity Binding: Qty automatically updates from model"]
    end

    subgraph Pillar3 ["Pillar 3: Precision Snapping (Kartik Sir Point 2)"]
        P3A["Abandon 25mm tolerance in PlacingModelRebuild.cs"]
        P3B["Bind PointList to exact Solid Vertices and Bar Handles"]
        P3C["Strict Normal Vector checks for extension lines"]
    end

    subgraph Pillar4 ["Pillar 4: Bisection & Zero Overlap Layout"]
        P4A["Dynamic Vertical Budgeting for TOP IN FORM (Y = sheetHeight - padding)"]
        P4B["Anchor END 2 at bottom-left without crashing into border"]
        P4C["Position VIEW A at END 2.MaxX + 35mm (Zero Overlap)"]
    end

    Pillar1 --> Execution
    Pillar2 --> Execution
    Pillar3 --> Execution
    Pillar4 --> Execution
```

---

## 📋 Step-by-Step Execution Plan

### 🔹 Phase 1: Sheet Roles & Numbering Alignment (Page 2 vs Page 3/4 Fix)
- **Goal**: Title block mein exact wahi Page 1, 2, 3, 4 number aaye jo Engineer Reference mein hai.
- **Files to Modify**:
  1. `src/Drawings/SheetRole.cs`:
     - Update `RoleForSheetNumber`:
       - `1` ➔ `SheetRole.Hardware`
       - `2` ➔ `SheetRole.Sections` (CU SECTIONS 3D)
       - `3` ➔ `SheetRole.Placing` (CU REINF. PLACING)
       - `4` ➔ `SheetRole.BbsTable` (REBAR BBS TABLE)
  2. `src/Drawings/LocalDrawingMacroRunner.cs`:
     - Sections sheet creation order ko PG1 ke turant baad run karna taaki Sections Sheet `-2` par insert ho, aur PG2 (Placing) Sheet `-3` par jaye.
  3. `Scripts/collate_production_booklet.py`:
     - Page collation sequence lock karna: `[p1 (Hardware), p2 (Sections), p3 (Placing), p4 (BBS)]`.

---

### 🔹 Phase 2: Kill Plain Text ➔ Native Tekla Marks & BOM Link (Kartik Sir's Core Point)
- **Goal**: Hardcoded dummy `new Text()` khatam karna, dynamic Tekla `Mark` aur live BOM connection lagana.
- **Files to Modify / Create**:
  1. **CREATE `src/Services/CastUnitBomScanner.cs` (plan.pdf File 6)**:
     - 3D Model assembly se `GetSecondaries()` scan karke manifest banayega.
     - Live `{ Mark ➔ Quantity, Centers, Family }` provide karega.
  2. **MODIFY `src/Drawings/AntiCollisionEngine.cs`**:
     - `InsertText(view, at, text)` method ko replace karna:
       - Tekla Drawing API ka native `Tekla.Structures.Drawing.Mark` use karna jo underlying `ReinforcementBase` se associative ho.
       - Agar view mein direct rebar mark na ho, toh `CastUnitBomScanner` se calculated reactive quantity inject karna (`"15M - 2880 (11x)"`).
  3. **MODIFY `src/Drawings/PrecastDimensionPostProcessor.cs` (plan.pdf File 7)**:
     - `TradeHit.Quantity` aur dynamic row scaling lagana.
     - Model mein rebar badlegi ➔ quantity apne aap update hogi!

---

### 🔹 Phase 3: Exact Snap Points (Precision Rebar Clicks)
- **Goal**: Clicks hawa mein ya approximate bounding box center par na hon, exact rebar profile points par hon.
- **Files to Modify**:
  1. `src/Drawings/PlacingModelRebuild.cs`:
     - Approximate `25mm` tolerance hatana.
     - Bar ke `StartPoint`, `EndPoint`, aur polygon vertices ko direct `PointList` mein pass karna.
     - Unlinked macro dimension sets ko purge karke clean associative sets create karna.

---

### 🔹 Phase 4: Dynamic Layout Packing (Zero View Overlap)
- **Goal**: `TOP IN FORM`, `END 2`, aur `VIEW A` ka collision 100% khatam karna.
- **Files to Modify**:
  1. `src/Drawings/PrecastDimensionPostProcessor.cs`:
     - Line 8504-8505 par hardcoded `sheetHeight * 0.72` aur `rowY = 58.0` ko dynamic banana:
       ```csharp
       // Dynamic Top Elevation placement based on view height & dimensions
       double elevCenterY = sheetHeight - topMargin - (frontBounds.Height / 2.0) - 25.0;
       
       // Bottom-left anchor for END 2
       double endCenterY = bottomMargin + (bottomBounds.Height / 2.0) + 15.0;
       double endCenterX = leftMargin + (bottomBounds.Width / 2.0) + 10.0;
       
       // Clear right anchor for VIEW A (Guaranteed Zero Overlap)
       double viewACenterX = endCenterX + (bottomBounds.Width / 2.0) + (sectionBounds.Width / 2.0) + 35.0;
       ```

---

## 🎯 Final Outcome After Execution

| Problem | Before (Current Buggy State) | After (Target State) |
|---|---|---|
| **Sheet Numbering** | Placing/Sections confused, Page 4 stamped on wrong sheet | **1=Hardware, 2=Sections, 3=Placing, 4=BBS** exactly matching Engineer reference |
| **Rebar Tags** | Plain text string (`new Text`), unlinked | **Native Associative Marks / Model BOM linked**, changes reactively |
| **Dimension Clicks** | Hawa mein clicks, approximate midpoints | **Exact rebar vertices / handles**, precision snaps |
| **Views & Spacing** | Overlapping views, colliding dimensions | **Dynamic layout budget**, clean bisection, zero overlap |

---

## ⏱️ Execution Recommendation
Hum is plan ko **Phase 1 (Numbering & Role Fix)** se start karke step-by-step execute kar sakte hain taaki sabse pehle sheet ordering sahi ho jaye, aur phir **Phase 2 (BOM & Native Marks)** implement karein.
