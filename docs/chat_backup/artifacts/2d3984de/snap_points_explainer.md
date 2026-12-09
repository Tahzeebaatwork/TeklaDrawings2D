# 📐 Snap Points — Poora Technical Deep Dive

> **Short answer:** Haan, snap points ka kaam **fully automated** hai — but traditional "manual snap" se bilkul alag tarike se. Code 3D model ke **solid geometry** se directly points compute karta hai, Tekla UI ke snap tool ko kabhi touch nahi karta.

---

## 🤔 Snap Point Hota Kya Hai? (Tekla Context Mein)

Jab **engineer manually** Tekla mein kaam karta hai:

```
Engineer kya karta hai:
  1. Dimension tool uthao
  2. Mouse se ek point pe "snap" karo (corner, center, edge)
  3. Dusra point pe snap karo  
  4. Tekla dimension draw karta hai
```

Yeh **mouse-driven snap** — UI pe depend karta hai.

**Humara code kya karta hai:**
```
Code kya karta hai:
  1. 3D Solid ka MinimumPoint / MaximumPoint lo
  2. Mathematically compute karo kahan dimension points chahiye
  3. Seedha Tekla Drawing API mein PointList inject karo
  4. StraightDimensionSet create karo — koi mouse, koi UI nahi
```

---

## 🔬 Code Mein Snap Points Kahan Se Aate Hain?

### Layer 1 — 3D Solid Bounds (Wall/Panel ka bounding box)

```csharp
// ShopModelRebuild.cs — Hardware Sheet (Page 1)
Solid panelSolid = part.GetSolid();  // 3D model se exact solid geometry

// 8 corners of the bounding box extract karo
double[] xs = { panelSolid.MinimumPoint.X, panelSolid.MaximumPoint.X };
double[] ys = { panelSolid.MinimumPoint.Y, panelSolid.MaximumPoint.Y };
double[] zs = { panelSolid.MinimumPoint.Z, panelSolid.MaximumPoint.Z };

// In 3D global points ko 2D panel space mein project karo
Point pv = toVcs.Transform(pt);  // View Coordinate System transform
```

Yeh hai **asli "snap"** — 3D solid ke corners automatically extract hote hain.

---

### Layer 2 — Hardware Embed Positions (GT76, SP25, P-300 etc.)

```csharp
// ShopModelRebuild.cs — Har hardware item ka center compute hota hai
Solid ls = lifterPart.GetSolid();
Point centerGlob = new Point(
    (ls.MinimumPoint.X + ls.MaximumPoint.X) / 2.0,  // X center
    (ls.MinimumPoint.Y + ls.MaximumPoint.Y) / 2.0,  // Y center  
    (ls.MinimumPoint.Z + ls.MaximumPoint.Z) / 2.0   // Z center
);

// Global → Panel Local Station (mm along panel length)
double locStation = (lo[0] + hi[0]) / 2.0;
```

Har hardware item (lifter, brace, insert) ka **exact center** automatically compute hota hai. Yahi dimension ka tick point ban jaata hai.

---

### Layer 3 — Rebar Bar Positions (Page 2 — Placing Sheet)

```csharp
// PlacingModelRebuild.cs — Rebar bars ki geometry
double endScore = ParallelScore(bar.Axis, endNormal);  // END 2 view ke parallel?
double secScore = ParallelScore(bar.Axis, secNormal);  // VIEW A ke parallel?

// Section cut plane se intersection check
Point v0 = PanelAxis.ToView(bar.Start, sectionView);
Point v1 = PanelAxis.ToView(bar.End, sectionView);
bool intersectsSection = 
    Math.Min(v0.Z, v1.Z) <= 25.0 && 
    Math.Max(v0.Z, v1.Z) >= -25.0;  // 25mm tolerance
```

Har rebar bar ki **axis vector** check hoti hai. Agar bar END 2 view ke parallel hai → END 2 mein jaata hai. VIEW A ke parallel → VIEW A mein. `25mm tolerance` section cut plane ke liye.

---

### Layer 4 — PointList → Tekla Drawing API

Yahan actual "snap" hota hai — programmatically:

```csharp
// PrecastDimensionPostProcessor.cs — Line 5282
PointList pointList = new PointList();

// Har station point add karo (ye woh points hain jo dimension ticks banenge)
foreach (double station in computedStations)
{
    pointList.Add(new Point(station, 0.0, 0.0));
}

// Tekla ko bolo: "Yahan StraightDimensionSet banao"
StraightDimensionSet set = _dims.CreateDimensionSet(
    view,         // Konse view mein
    pointList,    // Snap points (ticks)
    upDirection,  // Direction (horizontal/vertical)
    paper,        // Paper-space Y position (kitna upar/neeche)
    attrs         // Font, arrow style etc.
);
```

**Yeh line `_dims.CreateDimensionSet(...)` woh hai jo Tekla mein dimension draw karta hai** — exactly same result jaise engineer manually snap karke dimension draw karta.

---

## 🏗️ Full Snap Chain — 3D Se PDF Tak

```mermaid
flowchart TD
    A["🧱 3D Tekla Model\nW10-175 Wall\n9366mm × 2975mm × 254mm"] 
    
    A --> B["part.GetSolid()\nSolid bounding box\nMinimumPoint, MaximumPoint"]
    
    B --> C["PanelAxis.LocalBox()\n3D Global → 2D Panel Space\n(X=along length, Z=height)"]
    
    C --> D1["Hardware Features\nP-205 center at X=977mm\nGT76 center at X=1971mm\nSP25 at 1580, 1868, 2156mm"]
    C --> D2["Boolean Cuts\nOpening at X=[373..1348]mm\nLedge at top edge\nReveal depth < 25mm"]
    C --> D3["Rebar Bars\nParallelScore → END2/VIEWA\nSection intersection check\n25mm tolerance"]
    
    D1 & D2 --> E["BuildShopTopTierRows()\nBuildShopBottomTierRows()\nStation list per hardware family"]
    D3 --> F["RebuildFromModel()\nendChains + secChains\nModelPlacingChain per bar group"]
    
    E --> G["CompressEqualIntervals()\n3@288=864 format\nSum assertion ± 1.5mm"]
    F --> H["ApplyModelView()\nStation → PointList"]
    
    G --> I["PointList pointList = new PointList()\npointList.Add(new Point(station, 0, 0))"]
    H --> I
    
    I --> J["_dims.CreateDimensionSet(\n  view, pointList,\n  upDirection, paper, attrs\n)"]
    
    J --> K["✅ StraightDimensionSet\nTekla Drawing mein\nEngineer drawing jaisi"]
    
    K --> L["AssertSheetBounds()\nbboxAssert failures=0"]
    L --> M["drawing.CommitChanges()\nhandler.SaveActiveDrawing()"]
    M --> N["📄 PDF Export\nW10-175_-_1.pdf"]

    style A fill:#3b82f6,color:#fff
    style J fill:#22c55e,color:#fff
    style N fill:#f59e0b,color:#fff
```

---

## 📊 Snap Point Types — Poora Inventory

| Type | Source | File | Method |
|------|--------|------|--------|
| **Panel corners** | `part.GetSolid().MinimumPoint/MaximumPoint` | `ShopModelRebuild.cs` | `ExtractShopFeatures()` |
| **Hardware centers** | Secondary assembly parts → Solid center | `ShopModelRebuild.cs` | `ExtractHardwareEmbeds()` |
| **Boolean cut edges** | `part.GetBooleans()` → Solid left/right | `ShopModelRebuild.cs` | `ExtractBooleanCuts()` |
| **Rebar positions** | `ReinforcementBase` → Start/End/Centers | `PlacingModelRebuild.cs` | `ReadModelPlacingBars()` |
| **Section intersections** | Bar axis vs. section plane at Z=±25mm | `PlacingModelRebuild.cs` | `ReadOneModelBar()` |
| **Height columns** | Feature ZMin/ZMax | `PrecastHeightColumns.cs` | `PlaceShopHeightColumns()` |
| **Opening edges** | Boolean cut X bounds | `PrecastElevationRows.cs` | `CollectStations()` |
| **View origin** | Solid center / `targetX - cx` | `PlacingModelRebuild.cs` | `ReseatPlacingFront()` |

---

## 🔄 "Snap" Ka Comparison — Manual vs Automated

```
MANUAL (Engineer Tekla mein karta):          AUTOMATED (Our Code):
━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━
1. Dimension tool uthao                       1. PointList banao
2. Mouse se GT76 ke center pe snap karo       2. GT76.GetSolid() → center auto compute
3. Mouse se panel ke end pe snap karo         3. axis.Min + axis.Span → panel end
4. Tekla dimension draw karta                 4. CreateDimensionSet(pointList) call
5. Manually check karo overlap nahi           5. AssertSheetBounds() auto check
6. Manually adjust karo agar overlap           6. AABB anti-collision engine
7. Save karo                                  7. CommitChanges() auto

Time: 20-30 min per wall                     Time: 8-15 min per wall (auto)
Errors: Human mistake possible               Errors: Math-based, sum assertion
```

---

## ⚠️ Kahan Limitations Hain?

### 1. `GetSolid()` Slow Hai
```
PlacingModelRebuild.cs — Step 9 timing:
"~105,000 – 139,000 ms (~1.5 – 2.3 min; enumerates 700+ drawing objects and model solids)"
```
Har object ka solid read karna slow hai. Yeh Tekla API ki limitation hai.

---

### 2. Rebar "Identity Loss" — Snap Point Orphan Ho Jaata Hai
```csharp
// PlacingModelRebuild.cs — Comment in code:
// "IDENTITY LOSS POINT"
// Dimensions and marks generated by the Tekla macro are UNLINKED native drawing objects:
// StraightDimensionSet has no pointer to model rebar.
```
Jab macro dimension banata hai, uska model rebar se **koi link nahi hota**. Isliye post-processor `ParallelScore()` aur section intersection se **deduce** karta hai kahan kya snap hona chahiye — directly identify nahi kar sakta.

---

### 3. `25mm` Section Tolerance — Approximate Hai
```csharp
bool intersectsSection = 
    Math.Min(v0.Z, v1.Z) <= 25.0 &&   // 25mm approximate!
    Math.Max(v0.Z, v1.Z) >= -25.0;
```
Section cut ke liye 25mm tolerance use hoti hai. Agar rebar exactly section plane pe hai aur Z thoda shift hai → wrong view mein ja sakta hai. Yeh ek **known limitation** hai.

---

### 4. P-300 Bracing vs Hardware — 3D Vector Check
```csharp
// P-300 companion along X on Face T → Bracing
// P-300 companion along Y on Face B → Hardware
double endScore = ParallelScore(bar.Axis, endNormal);
```
Companion part ka vector check hota hai. Agar model mein P-300 ka orientation galat set hai → misclassification ho sakti hai.

---

## 🎯 Yani Ultimately — Kya Possible Hai?

```
✅ Panel corners snap    → 100% automated (GetSolid)
✅ Hardware positions    → 100% automated (assembly secondaries + Solid)
✅ Opening/cut edges     → 100% automated (GetBooleans + Solid)
✅ Height column points  → 100% automated (ZMin/ZMax from features)
✅ View positioning      → 100% automated (ReseatPlacingFront)
✅ Dimension line height → 100% automated (paper-space Y offset)
✅ Equal spacing compress→ 100% automated (CompressEqualIntervals)
✅ Sum assertion         → 100% automated (± 1.5mm check)

🟡 Rebar positions       → 95% automated (25mm tolerance edge case)
🟡 Section intersection  → 90% automated (bar axis classification)
🟡 P-300 classification  → 90% automated (companion vector check)

❌ Engineer merge rows   → 0% automated (GT76+SP25 combined row)
❌ Manual snap override  → Engineer kabhi kabhi manually adjust karta
```

---

## 🔮 Improvements Jo Possible Hain

### A. `GetSolid()` → `GetEdges()` for Exact Snap Points
Abhi code solid ka **bounding box** use karta hai. Upgrade:
```csharp
// Future: Exact edge intersection instead of bounding box center
Solid.GetEdges() → edge midpoints → exact snap geometry
```
Accuracy: 100mm bounding center → 1mm edge exact.

### B. Section Tolerance 25mm → Dynamic
```csharp
// Current: hardcoded 25mm
bool intersectsSection = Math.Min(v0.Z, v1.Z) <= 25.0 ...

// Better: half the rebar diameter
double tol = rebarDiameter / 2.0 + 5.0;  // e.g. 10M → 10/2 + 5 = 10mm
```

### C. Direct Model ID Tracking (Kill Identity Loss)
```csharp
// Current: Macro creates orphan dims (no model link)
// Future: Track ModelIdentifier at creation time
dict[dimensionSet.Identifier] = rebar.ModelIdentifier;
```
Yeh sabse bada improvement hoga — post-processor ko "guess" nahi karna padega.
