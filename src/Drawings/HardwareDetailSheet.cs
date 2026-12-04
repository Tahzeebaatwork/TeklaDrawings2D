using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;

namespace TeklaExtractor.Services;

/// <summary>
/// Hardware 3D / section / detail / plan views. They sit beside the hardware elevation on page 1
/// (W10-78, W10-26) or on their own hardware details page after it (W10-47 page 2).
/// </summary>
public partial class PrecastDimensionPostProcessor
{
	/// <summary>Width the page-1 detail column wants left of the BOM (engineer W10-26: ~105 mm).</summary>
	private const double HardwareDetailColumnMm = 105.0;
	private const double HardwareDetailMinColumnMm = 70.0;

	private sealed class HardwareDetailViews
	{
		public View View3D;
		public View Plan;
		public readonly List<View> Sections = new List<View>();
		public readonly List<View> Details = new List<View>();
		public int Count => (View3D != null ? 1 : 0) + (Plan != null ? 1 : 0) + Sections.Count + Details.Count;
	}

	/// <summary>Hardware details sheet: front parked; 3D upper left, sections middle, details right, plan along the bottom.</summary>
	public void CleanHardwareDetails(Drawing drawing)
	{
		if (drawing == null) return;
		try
		{
			ContainerView sheet = drawing.GetSheet();
			if (sheet == null) return;
			try { _activePiece = SheetRoleMap.PieceMark(drawing.Mark ?? ""); } catch { }
			Tekla.Structures.Model.Part part = ResolveMainPart(drawing);
			FindSheetViews(sheet, out var front, out var view3D, out var section, out var bottom, out var otherViews, part);
			double sw = sheet.Width > 1.0 ? sheet.Width : 431.8;
			double sh = sheet.Height > 1.0 ? sheet.Height : 279.4;
			double bomLeft = ScanBomLeft(sheet, sw);
			if (bomLeft <= 1.0) bomLeft = BomFallbackLeft;
			LogQuestionMarkObjects(sheet, "hardware details '" + (drawing.Mark ?? "") + "'");
			if (!EnsureDimFont())
			{
				SheetBoundsFailed = true;
				return;
			}
			if (!KeepNativeMarks)
				PurgeLiteralQuestionMarks(sheet);
			HideSheet1Rebar(sheet);
			PurgeTemporaryTags(sheet);
			// The hardware elevation is page 1; this page carries only what did not fit beside it.
			ParkViewOffSheet(front);

			HardwareDetailViews views = SortHardwareDetailViews(view3D, section, bottom, otherViews);
			const double margin = 18.0;
			double x0 = margin, x1 = bomLeft - BomGap;
			double y0 = margin, y1 = sh - margin;
			double w = x1 - x0, h = y1 - y0;

			// Plan strip along the bottom, full width.
			double planTop = views.Plan != null ? y0 + h * 0.28 : y0;
			if (views.Plan != null)
				PlaceInCell(views.Plan, part, 50, x0, y0, x1, planTop, false);

			// Upper band: 3D | sections | details.
			double split3d = views.View3D != null ? x0 + w * 0.5 : x0;
			double splitDetails = views.Details.Count > 0 ? x0 + w * 0.74 : x1;
			if (views.View3D != null)
				PlaceInCell(views.View3D, part, 50, x0, planTop, split3d, y1, false);
			StackInColumn(views.Sections, part, 75, split3d, splitDetails, planTop, y1, false);
			StackInColumn(views.Details, part, 0, splitDetails, x1, planTop, y1, true);

			foreach (View v in views.Sections) ApplyFontToStraightSets(v);
			ApplyFontToStraightSets(views.Plan);
			AssertSheetBounds(sheet, sw, sh, bomLeft, null, 0, part);
			using (StageTimer.Start("CommitChanges+Save", StageTimer.Sheet))
			{
				drawing.CommitChanges();
				_handler.SaveActiveDrawing();
			}
			RefreshDrawingUi(drawing);
			Console.WriteLine("[HardwareDetails] arranged 3D=" + (views.View3D != null ? 1 : 0)
				+ " sections=" + views.Sections.Count.ToString(CultureInfo.InvariantCulture)
				+ " details=" + views.Details.Count.ToString(CultureInfo.InvariantCulture)
				+ " plan=" + (views.Plan != null ? 1 : 0) + " (front parked)");
		}
		catch (Exception ex)
		{
			Console.WriteLine("[HardwareDetails] failed: " + ex.Message);
		}
	}

	/// <summary>
	/// Single hardware page: 3D, sections, details and plan stacked in a column between the
	/// elevation's dimensions and the BOM. Runs after the elevation dims exist so their box is known.
	/// </summary>
	private void ArrangeHardwareDetailColumn(ContainerView sheet, View front, View view3D, View section, View bottom,
		List<View> otherViews, Tekla.Structures.Model.Part part, double bomLeft, double sheetHeight)
	{
		try
		{
			HardwareDetailViews views = SortHardwareDetailViews(view3D, section, bottom, otherViews);
			if (views.Count == 0)
			{
				Console.WriteLine("[ViewArrange] no hardware detail views to keep on page 1");
				return;
			}
			double bom = bomLeft > 1.0 ? bomLeft : BomFallbackLeft;
			double x1 = bom - BomGap;
			double x0 = x1 - HardwareDetailColumnMm;
			AABB fb = ViewBox(front);
			if (fb != null && fb.MaxPoint != null && fb.MaxPoint.X + 5.0 > x0)
				x0 = fb.MaxPoint.X + 5.0;
			if (x1 - x0 < HardwareDetailMinColumnMm)
			{
				Console.WriteLine("[ViewArrange] WARNING hardware detail column only " + (x1 - x0).ToString("0.#", CultureInfo.InvariantCulture)
					+ " mm wide (elevation box right=" + (fb?.MaxPoint != null ? fb.MaxPoint.X.ToString("0.#", CultureInfo.InvariantCulture) : "?")
					+ "). This piece wants a hardware details page: rerun with --booklet-hardware split.");
				x0 = x1 - HardwareDetailMinColumnMm;
			}
			double sh = sheetHeight > 1.0 ? sheetHeight : 279.4;
			double y0 = 15.0, y1 = sh - 15.0;
			var stack = new List<(View v, int start, bool detail, double weight)>();
			if (views.View3D != null) stack.Add((views.View3D, 75, false, 0.32));
			foreach (View s in views.Sections) stack.Add((s, 75, false, 0.30 / views.Sections.Count));
			foreach (View d in views.Details) stack.Add((d, 0, true, 0.22 / views.Details.Count));
			if (views.Plan != null) stack.Add((views.Plan, 75, false, 0.16));
			double total = stack.Sum(t => t.weight);
			double top = y1;
			foreach (var item in stack)
			{
				double cellH = (y1 - y0) * item.weight / total;
				PlaceInCell(item.v, part, item.start, x0, top - cellH, x1, top, item.detail);
				top -= cellH;
			}
			Console.WriteLine("[ViewArrange] page 1 hardware detail column x=" + x0.ToString("0.#", CultureInfo.InvariantCulture)
				+ ".." + x1.ToString("0.#", CultureInfo.InvariantCulture) + " views=" + stack.Count.ToString(CultureInfo.InvariantCulture));
		}
		catch (Exception ex)
		{
			Console.WriteLine("[ViewArrange] hardware detail column: " + ex.Message);
		}
	}

	private HardwareDetailViews SortHardwareDetailViews(View view3D, View section, View bottom, List<View> otherViews)
	{
		var r = new HardwareDetailViews { View3D = view3D, Plan = bottom };
		if (section != null) r.Sections.Add(section);
		if (otherViews == null) return r;
		foreach (View v in otherViews)
		{
			if (v == null) continue;
			if (r.Sections.Any(x => SameDrawingId(x, v)) || r.Details.Any(x => SameDrawingId(x, v))) continue;
			string nm = "";
			try { nm = v.Name ?? ""; } catch { }
			View.ViewTypes t = View.ViewTypes.UnknownViewType;
			try { t = v.ViewType; } catch { }
			if (t == View.ViewTypes._3DView)
			{
				if (r.View3D == null) r.View3D = v;
				continue;
			}
			if (t == View.ViewTypes.DetailView || IsDetailViewName(nm))
				r.Details.Add(v);
			else
				r.Sections.Add(v);
		}
		return r;
	}

	private void StackInColumn(List<View> views, Tekla.Structures.Model.Part part, int startScale,
		double x0, double x1, double y0, double y1, bool detail)
	{
		if (views == null || views.Count == 0 || x1 - x0 < 5.0) return;
		double cellH = (y1 - y0) / views.Count;
		for (int i = 0; i < views.Count; i++)
		{
			double top = y1 - i * cellH;
			PlaceInCell(views[i], part, startScale, x0, top - cellH, x1, top, detail);
		}
	}

	/// <summary>Coarsest-needed scale so the solid fits 80% x 70% of the cell (room for dims), centered in it.</summary>
	private void PlaceInCell(View v, Tekla.Structures.Model.Part part, int startScale,
		double x0, double y0, double x1, double y1, bool detail)
	{
		if (v == null) return;
		try
		{
			int start = startScale;
			if (detail || start < 1) start = DetailScale(v, part);
			int sc = ScaleToCell(v, part, start, (x1 - x0) * 0.8, (y1 - y0) * 0.7);
			ApplyPlacingViewLayout(v, part, sc, (x0 + x1) / 2.0, (y0 + y1) / 2.0);
			if (detail)
				PlaceDetailExtents(v, part, sc);
			string nm = "";
			try { nm = v.Name ?? ""; } catch { }
			Console.WriteLine("[HardwareDetails] view='" + nm + "' 1:" + sc.ToString(CultureInfo.InvariantCulture)
				+ " cell=(" + x0.ToString("0.#", CultureInfo.InvariantCulture) + "," + y0.ToString("0.#", CultureInfo.InvariantCulture)
				+ ".." + x1.ToString("0.#", CultureInfo.InvariantCulture) + "," + y1.ToString("0.#", CultureInfo.InvariantCulture) + ")");
		}
		catch (Exception ex)
		{
			Console.WriteLine("[HardwareDetails] place: " + ex.Message);
		}
	}
}
