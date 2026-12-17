using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;

namespace TeklaExtractor.Services;

public partial class PrecastDimensionPostProcessor
{
	private sealed class ModelPlacingChain
	{
		public int Id;
		/// <summary>Dimension points on real objects (rebar shape / part corners), view coords, sorted along the chain. Null = old station+anchor points.</summary>
		public List<Point> RealPoints;
		/// <summary>Bar points (view coords) before the part corners are added.</summary>
		public List<Point> BarPoints;
		public bool EndView;
		public bool TopFace;
		public string Key = "";
		public string SizeText = "";
		public string QtyText = "";
		public bool QtyFallback;
		public int GroupCount;
		public List<double> Stations = new List<double>();
		public double Extent;
		public string FaceName = "";
	}

	private sealed class ModelPlacingBar
	{
		public int Id;
		public string Key = "";
		public string Mark = "";
		public string SizeText = "";
		public int GroupCount;
		public Vector Axis;
		public Point Center;
		public List<Point> Centers = new List<Point>();
		/// <summary>Polygon points of every bar in the group (model coords), for points that lie on the rebar itself.</summary>
		public List<List<Point>> Shapes = new List<List<Point>>();
		public Point Start;
		public Point End;
		public int PointsCount;
		public bool IsCollinear;
		public double MaxDeviation;
		public double Length;
		public double MidThicknessCoord;
		public bool TopFace;
		public View Host;
		public bool EndView;
		public bool PlanOnly;
		public string Reason = "";
	}

	private void ReseatPlacingFront(View front, Tekla.Structures.Model.Part part, int scale, double targetX, double targetY, double sheetW, double sheetH)
	{
		if (front == null) return;
		double ox = 0, oy = 0;
		try { if (front.Origin != null) { ox = front.Origin.X; oy = front.Origin.Y; } } catch { }
		int sc = scale < 1 ? 1 : scale;
		bool onSheet = false;
		if (GetSolidBoundsInView(front, part, out double minX, out double maxX, out double minY, out double maxY))
		{
			double x0 = ox + Math.Min(minX, maxX) / sc;
			double x1 = ox + Math.Max(minX, maxX) / sc;
			double y0 = oy + Math.Min(minY, maxY) / sc;
			double y1 = oy + Math.Max(minY, maxY) / sc;
			onSheet = x1 > 0.0 && x0 < sheetW && y1 > 0.0 && y0 < sheetH;
			Console.WriteLine("[place-b] TOP IN FORM origin=("
				+ ox.ToString("0.#", CultureInfo.InvariantCulture) + ","
				+ oy.ToString("0.#", CultureInfo.InvariantCulture) + ") paper="
				+ x0.ToString("0.#", CultureInfo.InvariantCulture) + ","
				+ y0.ToString("0.#", CultureInfo.InvariantCulture) + ".."
				+ x1.ToString("0.#", CultureInfo.InvariantCulture) + ","
				+ y1.ToString("0.#", CultureInfo.InvariantCulture)
				+ (onSheet ? " inside" : " outside"));
			if (!onSheet)
			{
				double cx = (minX + maxX) / (2.0 * sc);
				double cy = (minY + maxY) / (2.0 * sc);
				try
				{
					front.Origin = new Point(targetX - cx, targetY - cy, 0.0);
					front.Modify();
					Console.WriteLine("[place-b] TOP IN FORM reseat origin=("
						+ front.Origin.X.ToString("0.#", CultureInfo.InvariantCulture) + ","
						+ front.Origin.Y.ToString("0.#", CultureInfo.InvariantCulture) + ")");
				}
				catch (Exception ex)
				{
					Console.WriteLine("[place-b] TOP IN FORM reseat: " + ex.Message);
				}
			}
		}
		else
			Console.WriteLine("[place-b] TOP IN FORM origin=("
				+ ox.ToString("0.#", CultureInfo.InvariantCulture) + ","
				+ oy.ToString("0.#", CultureInfo.InvariantCulture) + ") no solid");
	}

	private void RebuildFromModel(View endView, View sectionView, View front, ContainerView sheet, Tekla.Structures.Model.Part part, int scale, string scaleReason, bool apply)
	{
		int sc = scale < 1 ? 1 : scale;
		var bars = ReadModelPlacingBars(endView, sectionView, front, part);
		_allPlacingBars = bars; // every bar drawn in TOP IN FORM, for mark clearance (not only the plan-only bars)
		var labels = ReadPlacingQtyLabels(sheet, front);
		var endChains = new List<ModelPlacingChain>();
		var secChains = new List<ModelPlacingChain>();
		var planOnly = new List<ModelPlacingBar>();
		foreach (ModelPlacingBar bar in bars)
		{
			if (bar.PlanOnly)
			{
				planOnly.Add(bar);
				continue;
			}
			ModelPlacingChain chain = BuildModelChain(bar, part, labels);
			if (chain == null) continue;
			if (chain.EndView) endChains.Add(chain);
			else secChains.Add(chain);
		}
		string endResult = apply ? ApplyModelView(endView, part, endChains, true, sc) : "dry-run";
		string secResult = apply ? ApplyModelView(sectionView, part, secChains, false, sc) : "dry-run";
		if (apply && front != null && part != null)
		{
			RebuildPlacingElevation(front, part, sc, planOnly);
		}
		WritePlacingReport(endView, sectionView, part, scale, scaleReason, endChains, secChains, planOnly, bars, endResult, secResult, apply);
	}

	/// <summary>
	/// TOP IN FORM perimeter rebar chains, generic for every wall (engineer page 3 rules):
	/// each bent-bar group whose bars sit at their own positions (spread along the length or the height)
	/// gets one chain (panel edge - every bar - panel edge) on the nearest side, wherever the group sits: top/bottom = horizontal chain with the
	/// tag at the right end (RT_Tag), left/right = vertical chain with the tag on top (LFT_Tag).
	/// Bars that pair up on both faces (T. &amp; B.) or sit inside the panel are not chained (marks only).
	/// No overall / opening dims here: those belong to page 1.
	/// </summary>
	private void RebuildPlacingElevation(View front, Tekla.Structures.Model.Part part, int scale, List<ModelPlacingBar> planOnly)
	{
		if (front == null || part == null) return;
		if (!GetSolidBoundsInView(front, part, out double minX, out double maxX, out double minY, out double maxY)) return;
		double realMinX = Math.Min(minX, maxX);
		double realMaxX = Math.Max(minX, maxX);
		double realMinY = Math.Min(minY, maxY);
		double realMaxY = Math.Max(minY, maxY);
		double width = realMaxX - realMinX;
		double height = realMaxY - realMinY;
		int sc = scale < 1 ? 50 : scale;
		var made = new List<DrawingObject>();

		int purged = PurgeFrontDimensionSets(front);
		Console.WriteLine("[place-c] TOP IN FORM purged dimension sets=" + purged.ToString(CultureInfo.InvariantCulture));

		var top = new List<KeyValuePair<double, ModelPlacingChain>>();
		var bottom = new List<KeyValuePair<double, ModelPlacingChain>>();
		var left = new List<KeyValuePair<double, ModelPlacingChain>>();
		var right = new List<KeyValuePair<double, ModelPlacingChain>>();
		var chained = new HashSet<int>();

		foreach (ModelPlacingBar bar in planOnly)
		{
			if (bar.Centers == null || bar.Centers.Count < 2) continue;
			if (bar.IsCollinear)
			{
				// straight (RS) bars are dimensioned in the sections / end view, not on TOP IN FORM
				Console.WriteLine("[place-c] no chain " + bar.Mark + " (" + bar.Key + ") reason=straight-bar");
				continue;
			}
			var xs = new List<double>();
			var ys = new List<double>();
			foreach (Point c in bar.Centers)
			{
				Point vp = PanelAxis.ToView(c, front);
				if (vp == null) continue;
				xs.Add(vp.X);
				ys.Add(vp.Y);
			}
			if (xs.Count < 2) continue;
			double spanX = Spread(xs), spanY = Spread(ys);
			bool horizontal = spanX >= spanY;
			List<double> along = DedupeStations(new List<double>(horizontal ? xs : ys));
			double span = horizontal ? spanX : spanY;
			int count = Math.Max(bar.GroupCount, xs.Count);
			int needDistinct = Math.Max(2, (int)Math.Ceiling(0.75 * count));
			string reason = null;
			if (span < PerimeterMinSpanMm) reason = "short-span";
			else if (along.Count < needDistinct) reason = "paired-T&B(distinct=" + along.Count.ToString(CultureInfo.InvariantCulture) + "/" + count.ToString(CultureInfo.InvariantCulture) + ")";
			double perp = Average(horizontal ? ys : xs);
			double lo = horizontal ? realMinY : realMinX;
			double hi = horizontal ? realMaxY : realMaxX;
			double dLo = perp - lo, dHi = hi - perp;
			double near = Math.Min(dLo, dHi);
			if (reason != null)
			{
				Console.WriteLine("[place-c] no chain " + bar.Mark + " (" + bar.Key + ") reason=" + reason);
				continue;
			}
			var stations = new List<double>(along);
			stations.Add(horizontal ? realMinX : realMinY);
			stations.Add(horizontal ? realMaxX : realMaxY);
			stations = DedupeStations(stations);
			bool lowSide = dLo <= dHi; // bottom (horizontal) or left (vertical)
			string face = horizontal ? (lowSide ? "bottom" : "top") : (lowSide ? "left" : "right");
			List<Point> barPts = ShapePointsTowardSide(bar, front, horizontal, lowSide);
			Point cornerA = horizontal ? new Point(realMinX, lowSide ? realMinY : realMaxY, 0.0) : new Point(lowSide ? realMinX : realMaxX, realMinY, 0.0);
			Point cornerB = horizontal ? new Point(realMaxX, lowSide ? realMinY : realMaxY, 0.0) : new Point(lowSide ? realMinX : realMaxX, realMaxY, 0.0);
			List<Point> realPts = MergeRealPoints(barPts, cornerA, cornerB, horizontal);
			var chain = new ModelPlacingChain
			{
				Id = bar.Id,
				EndView = horizontal,
				TopFace = horizontal ? !lowSide : lowSide,
				Key = bar.Key,
				SizeText = bar.IsCollinear ? bar.SizeText : bar.Mark,
				QtyText = count.ToString(CultureInfo.InvariantCulture) + "x",
				GroupCount = count,
				Stations = UseRealDimensionPoints ? StationsOf(realPts, horizontal) : stations,
				RealPoints = realPts,
				FaceName = face
			};
			chain.Extent = chain.Stations.Count >= 2 ? chain.Stations[chain.Stations.Count - 1] - chain.Stations[0] : 0;
			var item = new KeyValuePair<double, ModelPlacingChain>(near, chain);
			if (face == "top") top.Add(item);
			else if (face == "bottom") bottom.Add(item);
			else if (face == "left") left.Add(item);
			else right.Add(item);
			chained.Add(bar.Id);
			Console.WriteLine("[place-c] chain " + face + " " + bar.Mark + " (" + bar.Key + ") bars=" + count.ToString(CultureInfo.InvariantCulture)
				+ " stations=" + stations.Count.ToString(CultureInfo.InvariantCulture) + " edgeDist=" + near.ToString("0", CultureInfo.InvariantCulture));
		}

		int expected = 0;
		int created = 0;
		if (RebarDimMacroTopInForm)
		{
			// firm way: Tekla rebar dimension marks on the chain rebars (associative, centre points)
			var horizItems = new List<KeyValuePair<double, ModelPlacingChain>>(top); horizItems.AddRange(bottom);
			var horiz = OrderByEdge(horizItems);
			var vertItems = new List<KeyValuePair<double, ModelPlacingChain>>(left); vertItems.AddRange(right);
			var vert = OrderByEdge(vertItems);
			// Engineer page 3 (W10-48): every tag at the chain END (RT): top/bottom chain tags at the right,
			// left/right chain tags on top. The top chain runs ABOVE the vertical chains' tags, so the tags sit
			// in the band between panel top and top chain (with the upper bar marks) and nothing piles up.
			// step24: Tekla makes NO rebar dimension mark when only one rebar group is selected (top/bottom
			// alone gave new=0), so top+bottom and left+right go in one macro run each.
			created += AddRebarDimMarksByMacro(front, horiz, PlacingTopTagAttr, "top/bottom");
			created += AddRebarDimMarksByMacro(front, vert, PlacingLeftTagAttr, "left/right");
			_topStartPaperUsed = TopStartAboveVerticalTags(vert, realMaxY, sc);
			expected += horiz.Count + vert.Count;
			// Tekla places the marks itself (some inside the panel): move each set to the station-layout line
			var faces = new List<RebarDimFace>
			{
				new RebarDimFace { Name = "top", Horizontal = true, Anchor = realMaxY, Sign = 1.0, Pitch = 9.0, Start = _topStartPaperUsed, Chains = OrderByEdge(top) },
				new RebarDimFace { Name = "bottom", Horizontal = true, Anchor = realMinY, Sign = -1.0, Pitch = 9.0, Start = FrontHorizontalStartPaper, Chains = OrderByEdge(bottom) },
				new RebarDimFace { Name = "left", Horizontal = false, Anchor = realMinX, Sign = -1.0, Pitch = 9.5, Start = FrontVerticalStartPaper, Chains = OrderByEdge(left) },
				new RebarDimFace { Name = "right", Horizontal = false, Anchor = realMaxX, Sign = 1.0, Pitch = 9.5, Start = FrontVerticalStartPaper, Chains = OrderByEdge(right) },
			};
			PlaceRebarDimSets(front, faces, sc);
		}
		else
		{
		_realPointsNow = RealPointsTopInForm;
		try
		{
			created += CreateModelFace(front, OrderByEdge(top), true, true, realMaxY, realMaxX, sc, made, ref expected, FrontHorizontalStartPaper);
			created += CreateModelFace(front, OrderByEdge(bottom), true, false, realMinY, realMaxX, sc, made, ref expected, FrontHorizontalStartPaper);
			created += CreateModelFace(front, OrderByEdge(left), false, true, realMinX, realMaxY, sc, made, ref expected);
			created += CreateModelFace(front, OrderByEdge(right), false, false, realMaxX, realMaxY, sc, made, ref expected);
		}
		finally { _realPointsNow = false; }
		}
		Console.WriteLine("[place-c] TOP IN FORM chains top=" + top.Count.ToString(CultureInfo.InvariantCulture)
			+ " bottom=" + bottom.Count.ToString(CultureInfo.InvariantCulture)
			+ " left=" + left.Count.ToString(CultureInfo.InvariantCulture)
			+ " right=" + right.Count.ToString(CultureInfo.InvariantCulture)
			+ " objects=" + created.ToString(CultureInfo.InvariantCulture) + "/" + expected.ToString(CultureInfo.InvariantCulture)
			+ " notChained=" + (planOnly.Count - chained.Count).ToString(CultureInfo.InvariantCulture));

		// Face labels (engineer: plain text at each edge)
		InsertPlacingText(front, (realMinX + realMaxX) * 0.5, realMaxY - 4.0 * sc, "END 1", false, 0.0, made);
		InsertPlacingText(front, (realMinX + realMaxX) * 0.5, realMinY + 4.0 * sc, "END 2", false, 0.0, made);
		InsertPlacingText(front, realMinX + 4.0 * sc, (realMinY + realMaxY) * 0.5, "SIDE A", false, 90.0, made);
		InsertPlacingText(front, realMaxX - 4.0 * sc, (realMinY + realMaxY) * 0.5, "SIDE B", false, 90.0, made);
		// Bars that are not chained get a rebar mark with a leader (engineer page 3).
		PlaceFrontRebarMarks(front, sc, planOnly, chained, realMinX, realMaxX, realMinY, realMaxY);
	}

	/// <summary>Company rebar mark templates (model attributes): framed POSITION / SIZE-LENGTH, second line "x n".</summary>
	private const string RebarMarkBent = "SP_RebarMark_Basic";
	private const string RebarMarkStraight = "SP_RebarMark_Straight";
	/// <summary>TOP IN FORM: rebar marks are placed only where they cover no bar line.</summary>
	private static readonly bool MarksAvoidBars = true;
	/// <summary>All model bars of the current panel (set in RebuildFromModel).</summary>
	private List<ModelPlacingBar> _allPlacingBars;
	/// <summary>Mark size estimate (paper mm): text 1.8 high, framed first line + second line.</summary>
	private const double MarkCharWidthPaper = 1.25;
	private const double MarkLineHeightPaper = 2.6;
	private const double MarkPadPaper = 1.0;
	/// <summary>Clearance kept between a mark and any bar line (paper mm).</summary>
	private const double MarkBarClearPaper = 0.8;
	/// <summary>Farthest a mark may move from its bar (paper mm); farther = long leader, not allowed.</summary>
	private const double MarkMaxReachPaper = 45.0;
	/// <summary>Extra cost (paper mm) of a spot inside the panel, so the bands above/below win (engineer).</summary>
	private const double MarkInsidePenaltyPaper = 25.0;
	/// <summary>Half size (paper mm) of a section mark symbol (letter + arrow) around its end point.</summary>
	private const double SectionSymbolHalfWPaper = 4.0;
	private const double SectionSymbolHalfHPaper = 9.0;

	/// <summary>Bar lines of TOP IN FORM in view coords: {x1,y1,x2,y2} per polygon segment of every bar.</summary>
	private static List<double[]> CollectBarSegments(List<ModelPlacingBar> bars, View view)
	{
		var segs = new List<double[]>();
		foreach (ModelPlacingBar bar in bars)
		{
			if (bar.Shapes == null) continue;
			foreach (List<Point> shape in bar.Shapes)
			{
				Point prev = null;
				foreach (Point mp in shape)
				{
					Point vp = PanelAxis.ToView(mp, view);
					if (vp == null) continue;
					if (prev != null) segs.Add(new[] { prev.X, prev.Y, vp.X, vp.Y });
					else if (shape.Count == 1) segs.Add(new[] { vp.X, vp.Y, vp.X, vp.Y });
					prev = vp;
				}
			}
		}
		return segs;
	}

	/// <summary>
	/// Nearest spot to the bar where a w x h mark box covers no bar line and no other mark.
	/// Allowed: inside the panel outline (e.g. openings) or the band between panel top and the top chain.
	/// Left/right/bottom outside are taken by dimension chains, so not allowed.
	/// </summary>
	private static Point FindBarFreeSpot(Point anchor, double w, double h, int sc, List<double[]> segs, List<double[]> placed,
		double minX, double maxX, double minY, double maxY)
	{
		double clear = MarkBarClearPaper * sc;
		double step = 1.0 * sc;
		double reach = MarkMaxReachPaper * sc;
		// band up to just under the top chain line (Start + one pitch), see TopStartAboveVerticalTags
		double bandLo = maxY + 1.0 * sc, bandHi = maxY + (_topStartPaperUsed + 9.0 - 2.0) * sc;
		// engineer: marks of bottom bars sit in the band between panel bottom and the bottom chain
		double botLo = minY - (FrontHorizontalStartPaper + 9.0 - 2.0) * sc, botHi = minY - 1.0 * sc;
		Point best = null;
		double bestD = double.MaxValue;
		for (double y = botLo + h * 0.5; y <= bandHi - h * 0.5 + 1e-6; y += step)
		{
			bool inBand = y - h * 0.5 >= bandLo;
			bool inBottom = y + h * 0.5 <= botHi;
			bool inPanel = y - h * 0.5 >= minY && y + h * 0.5 <= maxY;
			if (!inBand && !inBottom && !inPanel) continue;
			for (double x = minX + w * 0.5; x <= maxX - w * 0.5 + 1e-6; x += step)
			{
				double dx = x - anchor.X, dy = y - anchor.Y;
				double dist = Math.Sqrt(dx * dx + dy * dy);
				if (dist > reach) continue;
				// engineer page 3: 12 of 13 marks outside the panel, inside (opening) only when outside is far
				double d = dist + ((inBand || inBottom) ? 0.0 : MarkInsidePenaltyPaper * sc);
				if (d >= bestD) continue;
				double x0 = x - w * 0.5, y0 = y - h * 0.5, x1 = x + w * 0.5, y1 = y + h * 0.5;
				bool hit = false;
				foreach (double[] b in placed)
					if (x0 < b[2] + clear && x1 > b[0] - clear && y0 < b[3] + clear && y1 > b[1] - clear) { hit = true; break; }
				if (hit) continue;
				foreach (double[] s in segs)
					if (SegHitsBox(s, x0 - clear, y0 - clear, x1 + clear, y1 + clear)) { hit = true; break; }
				if (hit) continue;
				best = new Point(x, y, 0.0);
				bestD = d;
			}
		}
		return best;
	}

	/// <summary>True when segment s {x1,y1,x2,y2} touches the box (Liang-Barsky clip).</summary>
	private static bool SegHitsBox(double[] s, double bx0, double by0, double bx1, double by1)
	{
		double x1 = s[0], y1 = s[1], x2 = s[2], y2 = s[3];
		if (Math.Max(x1, x2) < bx0 || Math.Min(x1, x2) > bx1 || Math.Max(y1, y2) < by0 || Math.Min(y1, y2) > by1) return false;
		double t0 = 0.0, t1 = 1.0, dx = x2 - x1, dy = y2 - y1;
		double[] pp = { -dx, dx, -dy, dy };
		double[] qq = { x1 - bx0, bx1 - x1, y1 - by0, by1 - y1 };
		for (int i = 0; i < 4; i++)
		{
			if (Math.Abs(pp[i]) < 1e-9) { if (qq[i] < 0) return false; continue; }
			double t = qq[i] / pp[i];
			if (pp[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
			else { if (t < t0) return false; if (t < t1) t1 = t; }
		}
		return true;
	}

	/// <summary>Section mark symbols and texts already in the view, as {x0,y0,x1,y1} boxes marks must avoid.</summary>
	private static List<double[]> CollectMarkObstacles(View view, int sc)
	{
		var boxes = new List<double[]>();
		int sections = 0, texts = 0;
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				object o = en.Current;
				if (o is SectionMark sm)
				{
					// symbol = letter + arrow at each end point; Tekla gives no box, so a fixed paper size
					foreach (Point q in new[] { sm.LeftPoint, sm.RightPoint })
					{
						if (q == null) continue;
						boxes.Add(new[] { q.X - SectionSymbolHalfWPaper * sc, q.Y - SectionSymbolHalfHPaper * sc,
							q.X + SectionSymbolHalfWPaper * sc, q.Y + SectionSymbolHalfHPaper * sc });
						sections++;
					}
				}
				else if (o is Text)
				{
					AABB bb = BoxOfObject(o);
					if (bb != null) { boxes.Add(new[] { bb.MinPoint.X, bb.MinPoint.Y, bb.MaxPoint.X, bb.MaxPoint.Y }); texts++; }
				}
			}
		}
		catch (Exception ex) { Console.WriteLine("[place-m] WARN obstacles " + ex.Message); }
		Console.WriteLine("[place-m] mark obstacles: section symbols=" + sections.ToString(CultureInfo.InvariantCulture)
			+ " texts=" + texts.ToString(CultureInfo.InvariantCulture));
		return boxes;
	}

	/// <summary>Axis-aligned box of a drawing object (null when Tekla does not offer one).</summary>
	private static AABB BoxOfObject(object o)
	{
		try
		{
			if (o is IAxisAlignedBoundingBox a)
			{
				AABB bb = a.GetAxisAlignedBoundingBox();
				if (bb != null && bb.MinPoint != null && bb.MaxPoint != null) return bb;
			}
		}
		catch { }
		return null;
	}

	/// <summary>Log check: how many bar lines the real mark box still covers.</summary>
	private static string HiddenBarsReport(Mark m, List<double[]> segs)
	{
		try
		{
			if (segs == null || segs.Count == 0) return "";
			AABB bb = BoxOfObject(m);
			if (bb == null) return " bars=?";
			int n = 0;
			foreach (double[] s in segs)
				if (SegHitsBox(s, bb.MinPoint.X, bb.MinPoint.Y, bb.MaxPoint.X, bb.MaxPoint.Y)) n++;
			return n == 0 ? " bars=CLEAN" : " bars=HIDES " + n.ToString(CultureInfo.InvariantCulture);
		}
		catch { return ""; }
	}

	/// <summary>
	/// TOP IN FORM marks, engineer page 3 rules:
	///  - bars with a perimeter chain: no mark (the chain tag names them);
	///  - straight bars parallel to the panel axes: no mark (dimensioned in sections / end view);
	///  - bent bars and inclined (diagonal) straight bars: Tekla rebar mark with a leader to the bar,
	///    second line "T. &amp; B." when the group has bars on both faces at the same place, else "x n".
	/// </summary>
	private void PlaceFrontRebarMarks(View front, int scale, List<ModelPlacingBar> planOnly, HashSet<int> chained,
		double minX, double maxX, double minY, double maxY)
	{
		int sc = scale < 1 ? 1 : scale;
		double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
		int made = 0, skipped = 0, failed = 0;
		var pending = new List<PendingRebarMark>();
		// every bar line drawn in TOP IN FORM (view coords): marks must not sit on them (mark text masks lines)
		// step25: only plan-only bars were checked, so a mark sat on the long straight bars (they are
		// dimensioned in END 2 / sections but still drawn here). Check every bar of the panel.
		List<double[]> barSegs = MarksAvoidBars ? CollectBarSegments(_allPlacingBars ?? planOnly, front) : new List<double[]>();
		// step26: a 10M - 600 mark sat on the section mark "A". Existing symbols/texts are obstacles too.
		var placedBoxes = MarksAvoidBars ? CollectMarkObstacles(front, sc) : new List<double[]>();
		Console.WriteLine("[place-m] bar segments for mark clearance=" + barSegs.Count.ToString(CultureInfo.InvariantCulture));
		foreach (ModelPlacingBar bar in planOnly)
		{
			if (chained.Contains(bar.Id)) { skipped++; continue; }
			Point a = bar.Start != null ? PanelAxis.ToView(bar.Start, front) : null;
			Point b = bar.End != null ? PanelAxis.ToView(bar.End, front) : null;
			if (bar.IsCollinear)
			{
				bool inclined = false;
				if (a != null && b != null)
				{
					double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y), len = Math.Sqrt(dx * dx + dy * dy);
					inclined = len > 1.0 && dx > 0.1 * len && dy > 0.1 * len;
				}
				if (!inclined)
				{
					Console.WriteLine("[place-m] no mark " + bar.Mark + " (" + bar.Key + ") reason=straight-axis-aligned");
					skipped++;
					continue;
				}
			}
			ReinforcementBase rb = FindDrawingRebarInView(front, bar.Id);
			if (rb == null)
			{
				Console.WriteLine("[place-m] WARN no drawing rebar in TOP IN FORM for " + bar.Mark);
				failed++;
				continue;
			}
			// T. & B.: bars of the group overlap in this view (one on each face)
			var seen = new List<Point>();
			foreach (Point c in bar.Centers)
			{
				Point vp = PanelAxis.ToView(c, front);
				if (vp == null) continue;
				bool dup = false;
				foreach (Point s in seen) if (Math.Abs(s.X - vp.X) < 10.0 && Math.Abs(s.Y - vp.Y) < 10.0) { dup = true; break; }
				if (!dup) seen.Add(vp);
			}
			bool topAndBottom = bar.GroupCount >= 2 && seen.Count < bar.GroupCount;
			// leader start on the bar: middle of the bar's longest segment in this view
			Point anchor = MidOfLongestSegment(bar, front) ?? (a != null && b != null ? new Point((a.X + b.X) * 0.5, (a.Y + b.Y) * 0.5, 0.0) : null);
			if (anchor == null) { failed++; continue; }
			// mark outward from the panel centre, then nudged off other objects
			var dir = new Vector(anchor.X - cx, anchor.Y - cy, 0.0);
			double dl = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
			dir = dl < 1e-6 ? new Vector(0, -1, 0) : new Vector(dir.X / dl, dir.Y / dl, 0.0);
			var desired = new Point(anchor.X + dir.X * 12.0 * sc, anchor.Y + dir.Y * 12.0 * sc, 0.0);
			string line1 = bar.IsCollinear ? bar.SizeText : bar.Mark;
			string line2 = topAndBottom ? "T. & B." : "x " + bar.GroupCount.ToString(CultureInfo.InvariantCulture);
			string label = line1 + " " + line2;
			Point at = null;
			if (MarksAvoidBars)
			{
				// Engineer page 3: no mark covers a bar. Free spots = band above the panel (under the top chain)
				// or empty areas inside the panel (openings). Nearest free spot to the bar wins; leader goes to the bar.
				double w = (Math.Max(line1.Length, line2.Length) * MarkCharWidthPaper + MarkPadPaper) * sc;
				double h = (2.0 * MarkLineHeightPaper + MarkPadPaper) * sc;
				at = FindBarFreeSpot(anchor, w, h, sc, barSegs, placedBoxes, minX, maxX, minY, maxY);
				if (at != null) placedBoxes.Add(new[] { at.X - w * 0.5, at.Y - h * 0.5, at.X + w * 0.5, at.Y + h * 0.5 });
				else Console.WriteLine("[place-m] WARN no bar-free spot for " + label + " (falls back to old placement)");
			}
			if (at == null) at = AntiCollisionEngine.Place(front, desired, label, sc, dir, allowLeader: false).At;
			pending.Add(new PendingRebarMark { Rebar = rb, Bar = bar, TopAndBottom = topAndBottom, Anchor = anchor, At = at, Label = label });
		}
		// Linked marks: Tekla's own "Add marks for selected" (recorded macro REC_RebarMark) creates them,
		// because the Open API Mark(rebar).Insert fails with "Unsupported type". Then placement/second line are modified.
		var linked = AddLinkedRebarMarksByMacro(front, pending);
		foreach (PendingRebarMark p in pending)
		{
			Mark m;
			if (linked.TryGetValue(p.Bar.Id, out m) && FinishLinkedMark(m, p))
			{
				made++;
				Console.WriteLine("[place-m] mark " + p.Label + " mode=macro-linked" + HiddenBarsReport(m, barSegs));
				continue;
			}
			string mode;
			if (TryInsertRebarMark(p.Rebar, p.Bar, p.TopAndBottom, p.Anchor, p.At, true, out mode)
				|| TryInsertRebarMark(p.Rebar, p.Bar, p.TopAndBottom, p.Anchor, p.At, false, out mode))
			{
				made++;
				Console.WriteLine("[place-m] mark " + p.Label + " mode=" + mode);
			}
			else
			{
				failed++;
				Console.WriteLine("[place-m] WARN mark " + p.Label + " failed: " + mode);
			}
		}
		Console.WriteLine("[place-m] TOP IN FORM rebar marks made=" + made.ToString(CultureInfo.InvariantCulture)
			+ " skipped=" + skipped.ToString(CultureInfo.InvariantCulture) + " failed=" + failed.ToString(CultureInfo.InvariantCulture));
	}

	private sealed class PendingRebarMark
	{
		public ReinforcementBase Rebar;
		public ModelPlacingBar Bar;
		public bool TopAndBottom;
		public Point Anchor;
		public Point At;
		public string Label = "";
	}

	/// <summary>Turn the linked-mark macro path off to go back to the (failing) API insert only.</summary>
	private static readonly bool UseMacroLinkedMarks = true;

	/// <summary>
	/// Selects the rebars in the drawing and runs a generated drawing macro with the commands recorded in
	/// REC_RebarMark.cs (Reinforcement mark properties → load template → Add marks for selected).
	/// Bent bars use SP_RebarMark_Basic, straight (inclined) bars SP_RebarMark_Straight.
	/// Returns model rebar id → the new linked mark.
	/// </summary>
	private Dictionary<int, Mark> AddLinkedRebarMarksByMacro(View front, List<PendingRebarMark> pending)
	{
		var result = new Dictionary<int, Mark>();
		if (!UseMacroLinkedMarks || front == null || pending == null || pending.Count == 0) return result;
		// The placing cleanup runs with the drawing opened hidden (showDrawing:false); Tekla does not report a
		// hidden drawing as active, and UI commands (selection, Add mark) need the drawing shown in the editor.
		Drawing drawing = null;
		try { drawing = front.GetDrawing(); } catch { }
		if (drawing == null) { Console.WriteLine("[place-m] macro marks: view has no drawing"); return result; }
		try { drawing.CommitChanges(); } catch { }
		Drawing active = null;
		try { active = _handler.GetActiveDrawing(); } catch { }
		if (active == null)
		{
			bool shown = false;
			try { shown = _handler.SetActiveDrawing(drawing, showDrawing: true); } catch { }
			if (!shown)
			{
				try { shown = _handler.SetActiveDrawing(drawing, showDrawing: true, forceOpen: true); } catch { }
			}
			Console.WriteLine("[place-m] macro marks: drawing shown in editor ok=" + shown);
			if (!shown) return result;
		}

		// Tekla does not change the content of a mark that already exists, so old marks
		// (e.g. view-level cyan marks) on the target bars are removed first.
		var targetIds = new HashSet<int>();
		foreach (PendingRebarMark p in pending) targetIds.Add(p.Bar.Id);
		int removed = 0;
		foreach (Mark m in MarksInView(front))
		{
			int rid = RelatedRebarId(m);
			if (rid != 0 && targetIds.Contains(rid))
			{
				try { if (m.Delete()) removed++; } catch { }
			}
		}
		if (removed > 0)
		{
			Console.WriteLine("[place-m] macro marks: removed " + removed + " old mark(s) on target bars");
			try { drawing.CommitChanges(); } catch { }
		}

		// The rebar is one model object, so "Add mark" also marks it in every other view where it shows
		// (VIEW A merged them into one long mark column). Note those views' marks now, remove new ones after.
		var otherBefore = SnapshotOtherViewMarks(front);
		var otherAnn = SnapshotOtherAnnotations(front);

		var batches = new[]
		{
			new { Template = RebarMarkBent, Items = pending.FindAll(p => !p.Bar.IsCollinear) },
			new { Template = RebarMarkStraight, Items = pending.FindAll(p => p.Bar.IsCollinear) },
		};
		foreach (var batch in batches)
		{
			if (batch.Items.Count == 0) continue;
			var sel = new ArrayList();
			foreach (PendingRebarMark p in batch.Items) sel.Add(p.Rebar);
			bool selected = false;
			try
			{
				Tekla.Structures.Drawing.UI.DrawingObjectSelector selector = _handler.GetDrawingObjectSelector();
				selector.UnselectAllObjects();
				selected = selector.SelectObjects(sel, false);
			}
			catch (Exception ex) { Console.WriteLine("[place-m] macro marks: select failed " + ex.Message); }
			bool ran = selected && RunLinkedMarkMacro(batch.Template);
			Console.WriteLine("[place-m] macro marks template=" + batch.Template + " bars=" + batch.Items.Count
				+ " selected=" + selected + " ran=" + ran);
			try { _handler.GetDrawingObjectSelector().UnselectAllObjects(); } catch { }
		}

		RemoveNewMarksInOtherViews(front, otherBefore);
		RemoveNewAnnotationsInOtherViews(otherAnn, "[place-m]");

		foreach (Mark m in MarksInView(front))
		{
			// old marks on the target bars were deleted above, so any mark on a target bar is new
			int id = RelatedRebarId(m);
			if (id != 0 && targetIds.Contains(id) && !result.ContainsKey(id)) result[id] = m;
		}
		Console.WriteLine("[place-m] macro marks new linked=" + result.Count + " of " + pending.Count);
		return result;
	}

	private static List<View> OtherViews(View front)
	{
		var list = new List<View>();
		try
		{
			ContainerView sheet = front.GetDrawing().GetSheet();
			DrawingObjectEnumerator en = sheet.GetAllViews();
			while (en != null && en.MoveNext())
				if (en.Current is View v && !(v.Name == front.Name && SameOrigin(v, front))) list.Add(v);
		}
		catch { }
		return list;
	}

	private static bool SameOrigin(View a, View b)
	{
		try { return Math.Abs(a.Origin.X - b.Origin.X) < 0.01 && Math.Abs(a.Origin.Y - b.Origin.Y) < 0.01; }
		catch { return false; }
	}

	private static string MarkKey(string viewKey, MarkBase m)
	{
		Point p = m.InsertionPoint;
		return viewKey + "|" + m.GetType().Name + "|" + (p == null ? "-" :
			Math.Round(p.X, 1).ToString(CultureInfo.InvariantCulture) + "," + Math.Round(p.Y, 1).ToString(CultureInfo.InvariantCulture));
	}

	private static string ViewKey(View v)
	{
		try { return (v.Name ?? "") + "@" + Math.Round(v.Origin.X, 1).ToString(CultureInfo.InvariantCulture) + "," + Math.Round(v.Origin.Y, 1).ToString(CultureInfo.InvariantCulture); }
		catch { return v.Name ?? ""; }
	}

	private static HashSet<string> SnapshotOtherViewMarks(View front)
	{
		var keys = new HashSet<string>();
		foreach (View v in OtherViews(front))
		{
			string vk = ViewKey(v);
			try
			{
				DrawingObjectEnumerator en = v.GetAllObjects();
				while (en != null && en.MoveNext())
					if (en.Current is MarkBase mb) keys.Add(MarkKey(vk, mb));
			}
			catch { }
		}
		return keys;
	}

	private static void RemoveNewMarksInOtherViews(View front, HashSet<string> before)
	{
		foreach (View v in OtherViews(front))
		{
			string vk = ViewKey(v);
			var fresh = new List<MarkBase>();
			try
			{
				DrawingObjectEnumerator en = v.GetAllObjects();
				while (en != null && en.MoveNext())
					if (en.Current is MarkBase mb && !before.Contains(MarkKey(vk, mb))) fresh.Add(mb);
			}
			catch { }
			int removed = 0;
			foreach (MarkBase mb in fresh)
			{
				try { if (mb.Delete()) removed++; } catch { }
			}
			if (fresh.Count > 0)
				Console.WriteLine("[place-m] removed " + removed + "/" + fresh.Count + " mark(s) Tekla added in view '" + v.Name + "'");
		}
	}

	/// <summary>Model id of the rebar the mark is attached to, or 0.</summary>
	private static int RelatedRebarId(Mark m)
	{
		try
		{
			DrawingObjectEnumerator rel = m.GetRelatedObjects();
			while (rel != null && rel.MoveNext())
				if (rel.Current is ReinforcementBase rb && rb.ModelIdentifier != null) return rb.ModelIdentifier.ID;
		}
		catch { }
		return 0;
	}

	private static List<Mark> MarksInView(View view)
	{
		var list = new List<Mark>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects(typeof(Mark));
			while (en != null && en.MoveNext())
				if (en.Current is Mark m) list.Add(m);
		}
		catch { }
		return list;
	}

	/// <summary>Writes the drawing macro next to the model's macros and runs it, waiting until it ends.</summary>
	private bool RunLinkedMarkMacro(string template)
	{
		return RunDrawingMacro("SP_PG2_LinkedRebarMarks.cs", new List<string>
		{
			"wpf.InvokeCommand(\"CommandRepository\", \"Annotations.ReinforcementMarkProperties\");",
			"akit.ValueChange(\"rebar_mark_dial\", \"gr_rebar_mark_get_menu\", \"" + template + "\");",
			"akit.PushButton(\"gr_rebar_get\", \"rebar_mark_dial\");",
			"akit.PushButton(\"rebar_apply\", \"rebar_mark_dial\");",
			"akit.PushButton(\"rebar_ok\", \"rebar_mark_dial\");",
			// Right-click > Add mark > Using applied mark properties (recorded in REC_RebarMarkApplied.cs).
			// "Part mark > For selected parts" would use the view-level properties instead.
			"akit.Callback(\"acmdCreateAppliedMarksSelected\", \"\", \"View_10 window_1\");",
			"akit.Callback(\"acmd_interrupt\", \"\", \"View_10 window_1\");",
		});
	}

	/// <summary>
	/// Rebar dimension marks the firm way (METRIC_FIRM2021 macros/drawings/SP_REBAR_GroupDIMS.cs): load the
	/// company .rdim template, then Dimensions.AddRebarDimensionMark on the pre-selected rebars. With several
	/// rebars selected Tekla places one dimension mark per rebar by itself (no picks), with its points on the
	/// rebar centres, so the dimensions are associative (pins), unlike API CreateDimensionSet points.
	/// </summary>
	private bool RunRebarDimMarkMacro(string template)
	{
		return RunDrawingMacro("SP_PG2_RebarDimMarks.cs", new List<string>
		{
			"wpf.InvokeCommand(\"CommandRepository\", \"Dimensions.RebarDimensionMarkProperties\");",
			"akit.ValueChange(\"rebar_dim_dial\", \"gr_dim_get_menu\", \"" + template + "\");",
			"akit.PushButton(\"gr_dim_get\", \"rebar_dim_dial\");",
			"akit.PushButton(\"dim_apply\", \"rebar_dim_dial\");",
			"akit.PushButton(\"dim_ok\", \"rebar_dim_dial\");",
			"wpf.InvokeCommand(\"CommandRepository\", \"Dimensions.AddRebarDimensionMark\");",
			"akit.Callback(\"acmd_interrupt\", \"\", \"View_10 window_1\");",
		});
	}

	/// <summary>Writes a drawing macro (body lines use the akit / wpf hosts) next to the model and runs it, waiting until it ends.</summary>
	private bool RunDrawingMacro(string name, List<string> body)
	{
		string modelDir = "";
		try { modelDir = _model.GetInfo()?.ModelPath ?? ""; } catch { }
		if (string.IsNullOrWhiteSpace(modelDir)) return false;
		string dir = Path.Combine(modelDir, "macros", "drawings");
		string path = Path.Combine(dir, name);
		var sb = new StringBuilder();
		sb.AppendLine("#pragma warning disable 1633 // Unrecognized #pragma directive");
		sb.AppendLine("#pragma reference \"Tekla.Macros.Wpf.Runtime\"");
		sb.AppendLine("#pragma reference \"Tekla.Macros.Akit\"");
		sb.AppendLine("#pragma reference \"Tekla.Macros.Runtime\"");
		sb.AppendLine("#pragma warning restore 1633 // Unrecognized #pragma directive");
		sb.AppendLine("namespace UserMacros {");
		sb.AppendLine("    public sealed class Macro {");
		sb.AppendLine("        [Tekla.Macros.Runtime.MacroEntryPointAttribute()]");
		sb.AppendLine("        public static void Run(Tekla.Macros.Runtime.IMacroRuntime runtime) {");
		sb.AppendLine("            Tekla.Macros.Akit.IAkitScriptHost akit = runtime.Get<Tekla.Macros.Akit.IAkitScriptHost>();");
		sb.AppendLine("            Tekla.Macros.Wpf.Runtime.IWpfMacroHost wpf = runtime.Get<Tekla.Macros.Wpf.Runtime.IWpfMacroHost>();");
		foreach (string line in body) sb.AppendLine("            " + line);
		sb.AppendLine("        }");
		sb.AppendLine("    }");
		sb.AppendLine("}");
		try
		{
			Directory.CreateDirectory(dir);
			File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
		}
		catch (Exception ex) { Console.WriteLine("[macro] write " + name + " failed " + ex.Message); return false; }

		foreach (string candidate in new[] { path, @"..\drawings\" + name })
		{
			bool ok = false;
			try { ok = Tekla.Structures.Model.Operations.Operation.RunMacro(candidate); }
			catch (Exception ex) { Console.WriteLine("[macro] RunMacro " + candidate + " " + ex.Message); }
			Console.WriteLine("[macro] RunMacro " + candidate + " ok=" + ok);
			if (!ok) continue;
			var sw = System.Diagnostics.Stopwatch.StartNew();
			while (sw.ElapsedMilliseconds < 60000)
			{
				bool running = false;
				try { running = Tekla.Structures.Model.Operations.Operation.IsMacroRunning(); } catch { }
				if (!running) break;
				System.Threading.Thread.Sleep(200);
			}
			return true;
		}
		return false;
	}

	/// <summary>Shows the drawing in the editor when it is open hidden (UI commands need it). False when it cannot.</summary>
	private bool EnsureDrawingShown(View view, string tag)
	{
		Drawing drawing = null;
		try { drawing = view.GetDrawing(); } catch { }
		if (drawing == null) { Console.WriteLine(tag + " view has no drawing"); return false; }
		try { drawing.CommitChanges(); } catch { }
		Drawing active = null;
		try { active = _handler.GetActiveDrawing(); } catch { }
		if (active != null) return true;
		bool shown = false;
		try { shown = _handler.SetActiveDrawing(drawing, showDrawing: true); } catch { }
		if (!shown) { try { shown = _handler.SetActiveDrawing(drawing, showDrawing: true, forceOpen: true); } catch { } }
		Console.WriteLine(tag + " drawing shown in editor ok=" + shown);
		return shown;
	}

	/// <summary>Annotation objects (marks, dimension sets) of every view except <paramref name="active"/>.</summary>
	private static List<KeyValuePair<View, List<DrawingObject>>> SnapshotOtherAnnotations(View active)
	{
		var result = new List<KeyValuePair<View, List<DrawingObject>>>();
		foreach (View v in OtherViews(active))
		{
			var list = new List<DrawingObject>();
			try
			{
				DrawingObjectEnumerator en = v.GetAllObjects();
				while (en != null && en.MoveNext())
					if (en.Current is MarkBase || en.Current is StraightDimensionSet) list.Add(en.Current);
			}
			catch { }
			result.Add(new KeyValuePair<View, List<DrawingObject>>(v, list));
		}
		return result;
	}

	/// <summary>
	/// A Tekla command on selected rebars (Add mark, Add rebar dimension mark) also annotates the same rebars in every
	/// other view where they show (09-Dec step19: a column of TOP IN FORM / END 2 tags under VIEW A). Delete what
	/// is new in the other views, matched with IsSameDatabaseObject against the snapshot taken before the command.
	/// </summary>
	private static void RemoveNewAnnotationsInOtherViews(List<KeyValuePair<View, List<DrawingObject>>> before, string tag)
	{
		foreach (var kv in before)
		{
			var fresh = new List<DrawingObject>();
			try
			{
				DrawingObjectEnumerator en = kv.Key.GetAllObjects();
				while (en != null && en.MoveNext())
				{
					DrawingObject o = en.Current;
					if (!(o is MarkBase || o is StraightDimensionSet)) continue;
					bool old = false;
					foreach (DrawingObject b in kv.Value)
					{
						try { if (b.GetType() == o.GetType() && b.IsSameDatabaseObject(o)) { old = true; break; } } catch { }
					}
					if (!old) fresh.Add(o);
				}
			}
			catch { }
			int removed = 0;
			foreach (DrawingObject o in fresh) { try { if (o.Delete()) removed++; } catch { } }
			if (fresh.Count > 0)
				Console.WriteLine(tag + " removed " + removed.ToString(CultureInfo.InvariantCulture) + "/" + fresh.Count.ToString(CultureInfo.InvariantCulture)
					+ " annotation(s) Tekla added in view '" + (kv.Key.Name ?? "") + "'");
		}
	}

	private static Dictionary<string, int> TypeCounts(View view)
	{
		var counts = new Dictionary<string, int>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (en.Current == null) continue;
				string k = en.Current.GetType().Name;
				counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1;
			}
		}
		catch { }
		return counts;
	}

	private sealed class RebarDimFace
	{
		public string Name = "";
		public bool Horizontal;
		public double Anchor;
		public double Sign;
		public double Pitch;
		public double Start;
		public List<ModelPlacingChain> Chains = new List<ModelPlacingChain>();
	}

	private static bool _dimPropsDumped;

	/// <summary>Logs every readable property of a drawing object (and of its first child dimension) once, to learn the API.</summary>
	private static void DumpProps(object o, string label)
	{
		try
		{
			var parts = new List<string>();
			foreach (var pi in o.GetType().GetProperties())
			{
				if (pi.GetIndexParameters().Length > 0) continue;
				object v = null;
				try { v = pi.GetValue(o, null); } catch { v = "!"; }
				parts.Add(pi.Name + "=" + (v == null ? "null" : v.ToString()));
			}
			Console.WriteLine("[api-props] " + label + " (" + o.GetType().FullName + "): " + string.Join("; ", parts));
			if (o is StraightDimensionSet set)
			{
				DrawingObjectEnumerator kids = set.GetObjects();
				if (kids != null && kids.MoveNext() && kids.Current != null) DumpProps(kids.Current, "child");
			}
		}
		catch (Exception ex) { Console.WriteLine("[api-props] " + label + ": " + ex.Message); }
	}

	/// <summary>Empties the tag containers (LeftUpperTag, RightLowerTag, ...) of a dimension set's attributes.</summary>
	private static void ClearTemplateTags(StraightDimensionSet set, string key)
	{
		try
		{
			object attrs = set.Attributes;
			int cleared = 0;
			foreach (var pi in attrs.GetType().GetProperties())
			{
				if (pi.Name.IndexOf("Tag", StringComparison.OrdinalIgnoreCase) < 0) continue;
				if (!(pi.GetValue(attrs, null) is ContainerElement ce)) continue;
				ce.Clear();
				cleared++;
			}
			bool ok = cleared > 0 && set.Modify();
			Console.WriteLine("[place-b] template tags cleared chain=" + key + " containers=" + cleared.ToString(CultureInfo.InvariantCulture) + " ok=" + ok);
		}
		catch (Exception ex) { Console.WriteLine("[place-b] WARN clear tags " + key + ": " + ex.Message); }
	}

	private static object GetProp(object o, string name)
	{
		try { return o?.GetType().GetProperty(name)?.GetValue(o, null); } catch { return null; }
	}

	/// <summary>
	/// Moves the rebar dimension mark sets Tekla made in TOP IN FORM to the station layout: each set is matched to
	/// its chain by the bar positions it measures, then its Distance (measured from the first dimension point
	/// along the set's up vector) is set so the line lands at anchor + sign * (start + (i+1) * pitch) paper mm,
	/// outside the panel, stacked like the engineer drawing. Points stay on the rebar.
	/// </summary>
	private static List<StraightDimensionSet> SetsInView(View view)
	{
		var sets = new List<StraightDimensionSet>();
		try
		{
			DrawingObjectEnumerator en = view.GetObjects(new Type[] { typeof(StraightDimensionSet) });
			while (en != null && en.MoveNext())
				if (en.Current is StraightDimensionSet st) sets.Add(st);
		}
		catch { }
		return sets;
	}

	private HashSet<ModelPlacingChain> PlaceRebarDimSets(View front, List<RebarDimFace> faces, int sc, List<StraightDimensionSet> existing = null)
	{
		var sets = new List<StraightDimensionSet>();
		foreach (StraightDimensionSet st in SetsInView(front))
		{
			bool old = false;
			if (existing != null)
				foreach (StraightDimensionSet e in existing)
				{
					try { if (e.IsSameDatabaseObject(st)) { old = true; break; } } catch { }
				}
			if (!old) sets.Add(st);
		}
		var used = new HashSet<ModelPlacingChain>();
		int moved = 0;
		foreach (StraightDimensionSet set in sets)
		{
			var pts = new List<Point>();
			Vector up = null;
			try
			{
				DrawingObjectEnumerator kids = set.GetObjects();
				while (kids != null && kids.MoveNext())
				{
					if (!(kids.Current is StraightDimension sd)) continue;
					if (sd.StartPoint != null) pts.Add(sd.StartPoint);
					if (sd.EndPoint != null) pts.Add(sd.EndPoint);
					if (up == null) up = (GetProp(sd, "UpDirection") ?? GetProp(sd, "UpVector")) as Vector;
				}
			}
			catch { }
			if (up == null) up = (GetProp(set, "UpDirection") ?? GetProp(set, "UpVector")) as Vector;
			if (pts.Count < 2) continue;
			double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
			foreach (Point q in pts) { minX = Math.Min(minX, q.X); maxX = Math.Max(maxX, q.X); minY = Math.Min(minY, q.Y); maxY = Math.Max(maxY, q.Y); }
			// best chain over both orientations: most of its stations measured by this set (bar reference
			// points sit anywhere along the bars, so the point spread does not tell the chain direction)
			if (!_dimPropsDumped) { DumpProps(set, "StraightDimensionSet"); _dimPropsDumped = true; }
			RebarDimFace bestFace = null; ModelPlacingChain bestChain = null; int bestIndex = -1, bestScore = 0;
			foreach (RebarDimFace f in faces)
			{
				for (int i = 0; i < f.Chains.Count; i++)
				{
					ModelPlacingChain ch = f.Chains[i];
					if (used.Contains(ch)) continue;
					int score = 0;
					foreach (double st in ch.Stations)
						foreach (Point q in pts)
							if (Math.Abs((f.Horizontal ? q.X : q.Y) - st) < 3.0) { score++; break; }
					if (score > bestScore) { bestScore = score; bestFace = f; bestChain = ch; bestIndex = i; }
				}
			}
			bool horizontal = bestFace != null ? bestFace.Horizontal : (maxX - minX) >= (maxY - minY);
			if (bestChain == null)
			{
				Console.WriteLine("[place-r] WARN set not matched to a chain (" + (horizontal ? "horizontal" : "vertical") + ", points=" + pts.Count.ToString(CultureInfo.InvariantCulture) + ")");
				continue;
			}
			used.Add(bestChain);
			double paper = bestFace.Start + (bestIndex + 1) * bestFace.Pitch;
			double line = bestFace.Anchor + bestFace.Sign * paper * sc;
			// Tekla measures the set Distance along the dimensions' UpDirection from the outermost point in that
			// direction (step14: right edge 9366 + 1963 = the line). The up direction is Tekla's own choice and can
			// point into the panel (bottom chain up = +Y), then the distance is negative (Tekla uses that too).
			double upPerp = up == null ? bestFace.Sign : (horizontal ? up.Y : up.X);
			double upSign = upPerp >= 0 ? 1.0 : -1.0;
			double firstPerp = double.MinValue;
			foreach (Point q in pts)
			{
				double v = (horizontal ? q.Y : q.X) * upSign;
				if (v > firstPerp) firstPerp = v;
			}
			firstPerp *= upSign; // outermost point along up, back in view coords
			double dist = (line - firstPerp) * upSign; // model mm along the set's up direction (may be negative)
			double before = 0.0;
			try { before = set.Distance; } catch { }
			bool ok = false;
			// engineer combines from 2 equal spaces (2@240=480); the company .rdim says 3
			try { set.Attributes.CombinedDimension.MinimumNumberToCombine = PlacingMinCombine; } catch { }
			try { set.Distance = dist; ok = set.Modify(); } catch (Exception ex) { Console.WriteLine("[place-r] WARN modify " + bestChain.Key + ": " + ex.Message); }
			if (ok) moved++;
			Console.WriteLine("[place-r] set " + bestChain.Key + " face=" + bestFace.Name + " idx=" + bestIndex.ToString(CultureInfo.InvariantCulture)
				+ " match=" + bestScore.ToString(CultureInfo.InvariantCulture) + "/" + bestChain.Stations.Count.ToString(CultureInfo.InvariantCulture)
				+ " up=" + (up == null ? "?" : up.X.ToString("0.##", CultureInfo.InvariantCulture) + "," + up.Y.ToString("0.##", CultureInfo.InvariantCulture))
				+ " firstPerp=" + firstPerp.ToString("0", CultureInfo.InvariantCulture) + " line=" + line.ToString("0", CultureInfo.InvariantCulture)
				+ " distance " + before.ToString("0", CultureInfo.InvariantCulture) + " -> " + dist.ToString("0", CultureInfo.InvariantCulture) + " ok=" + ok);
		}
		Console.WriteLine("[place-r] rebar dim sets moved=" + moved.ToString(CultureInfo.InvariantCulture) + "/" + sets.Count.ToString(CultureInfo.InvariantCulture));
		return used;
	}

	/// <summary>
	/// TOP IN FORM chains as Tekla rebar dimension marks (firm macro way). Selects the chain's drawing rebars,
	/// runs the macro with the side template, and logs which object types Tekla added (test: are they
	/// associative, and can the API move them). Returns the number of new objects.
	/// </summary>
	private int AddRebarDimMarksByMacro(View front, List<ModelPlacingChain> chains, string template, string label)
	{
		if (chains == null || chains.Count == 0) return 0;
		var sel = new ArrayList();
		foreach (ModelPlacingChain ch in chains)
		{
			ReinforcementBase rb = FindDrawingRebarInView(front, ch.Id);
			if (rb != null) sel.Add(rb);
			else Console.WriteLine("[place-r] WARN no drawing rebar for chain " + ch.Key + " (" + label + ")");
		}
		if (sel.Count == 0) return 0;
		if (!EnsureDrawingShown(front, "[place-r]")) return 0;
		Dictionary<string, int> before = TypeCounts(front);
		var otherBefore = SnapshotOtherAnnotations(front);
		bool selected = false;
		try
		{
			Tekla.Structures.Drawing.UI.DrawingObjectSelector selector = _handler.GetDrawingObjectSelector();
			selector.UnselectAllObjects();
			selected = selector.SelectObjects(sel, false);
		}
		catch (Exception ex) { Console.WriteLine("[place-r] select failed " + ex.Message); }
		bool ran = selected && RunRebarDimMarkMacro(template);
		try { _handler.GetDrawingObjectSelector().UnselectAllObjects(); } catch { }
		RemoveNewAnnotationsInOtherViews(otherBefore, "[place-r]");
		Dictionary<string, int> after = TypeCounts(front);
		int added = 0;
		var diff = new List<string>();
		foreach (var kv in after)
		{
			int b = before.TryGetValue(kv.Key, out int x) ? x : 0;
			if (kv.Value != b) { diff.Add(kv.Key + " " + b.ToString(CultureInfo.InvariantCulture) + "->" + kv.Value.ToString(CultureInfo.InvariantCulture)); added += Math.Max(0, kv.Value - b); }
		}
		Console.WriteLine("[place-r] rebar dim marks " + label + " template=" + template + " bars=" + sel.Count.ToString(CultureInfo.InvariantCulture)
			+ " selected=" + selected + " ran=" + ran + " new=" + added.ToString(CultureInfo.InvariantCulture)
			+ " changed: " + (diff.Count == 0 ? "none" : string.Join(", ", diff)));
		return added;
	}

	/// <summary>Leader start on the bar, text at the collision-free spot; "T. &amp; B." replaces "x N" when the group shows twice.</summary>
	private static bool FinishLinkedMark(Mark m, PendingRebarMark p)
	{
		try
		{
			if (!m.Select()) return false;
			if (p.TopAndBottom) SetMarkSecondLine(m.Attributes.Content, "T. & B.");
			m.Placing = new LeaderLinePlacing(new Point(p.Anchor.X, p.Anchor.Y, 0.0));
			m.InsertionPoint = new Point(p.At.X, p.At.Y, 0.0);
			bool ok = m.Modify();
			if (!ok) Console.WriteLine("[place-m] WARN linked mark modify false " + p.Label);
			return true; // the linked mark exists even if repositioning failed
		}
		catch (Exception ex)
		{
			Console.WriteLine("[place-m] WARN linked mark " + p.Label + " " + ex.Message);
			return true;
		}
	}

	/// <summary>
	/// Rebar mark from supported elements. framedFirstLine: only line 1 boxed (engineer style);
	/// otherwise the whole mark gets the frame. Line 1: REBAR_POS (bent) or "SIZE - LENGTH" (straight);
	/// line 2: "T. &amp; B." or "x" + number of bars. Text red 1.8 Arial, frame green (company template colours).
	/// </summary>
	private static bool TryInsertRebarMark(ReinforcementBase rb, ModelPlacingBar bar, bool topAndBottom, Point anchor, Point at, bool framedFirstLine, out string mode)
	{
		mode = framedFirstLine ? "line1-frame" : "mark-frame";
		try
		{
			var font = new FontAttributes(DrawingColors.Red, 1.8, "Arial", false, false);
			ElementBase line1;
			if (bar.IsCollinear)
				line1 = new TextElement(bar.SizeText, font);
			else
			{
				var pe = new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Position());
				SetProp(pe, "Font", font);
				line1 = pe;
			}
			var mark = new Mark(rb);
			ContainerElement content = mark.Attributes.Content;
			content.Clear();
			if (framedFirstLine)
			{
				ContainerElement boxed = "";
				boxed.Clear();
				boxed.Add(line1);
				if (!SetProp(boxed, "Frame", new Frame(FrameTypes.Rectangular, DrawingColors.Green))) throw new InvalidOperationException("container frame not settable");
				content.Add((ElementBase)(object)boxed);
				SetProp(mark.Attributes, "Frame", new Frame(FrameTypes.None, DrawingColors.Green));
			}
			else
			{
				content.Add(line1);
				SetProp(mark.Attributes, "Frame", new Frame(FrameTypes.Rectangular, DrawingColors.Green));
			}
			content.Add(new NewLineElement());
			if (topAndBottom)
				content.Add(new TextElement("T. & B.", font));
			else
			{
				content.Add(new TextElement("x ", font));
				var num = new PropertyElement(PropertyElement.PropertyElementType.ReinforcementMarkPropertyElementTypes.Number());
				SetProp(num, "Font", font);
				content.Add(num);
			}
			mark.Placing = new LeaderLinePlacing(new Point(anchor.X, anchor.Y, 0.0));
			mark.InsertionPoint = new Point(at.X, at.Y, 0.0);
			if (mark.Insert()) return true;
			mode += ":insert-false";
			return false;
		}
		catch (Exception ex)
		{
			mode += ":" + ex.Message;
			return false;
		}
	}

	/// <summary>Set a property by name when it exists and is writable (API differences between versions).</summary>
	private static bool SetProp(object target, string name, object value)
	{
		try
		{
			var pi = target?.GetType().GetProperty(name);
			if (pi == null || !pi.CanWrite) return false;
			pi.SetValue(target, value, null);
			return true;
		}
		catch { return false; }
	}

	/// <summary>Keep the first line of the template content (framed POSITION / SIZE-LENGTH) and put <paramref name="text"/> on the second line.</summary>
	private static void SetMarkSecondLine(ContainerElement content, string text)
	{
		if (content == null) return;
		var keep = new List<ElementBase>();
		FontAttributes font = null;
		bool newLine = false;
		foreach (object o in content)
		{
			if (o is TextElement te && font == null) font = te.Font;
			if (newLine) continue;
			if (o is ElementBase eb) keep.Add(eb);
			if (o is NewLineElement) newLine = true;
		}
		content.Clear();
		foreach (ElementBase eb in keep) content.Add(eb);
		if (!newLine) content.Add(new NewLineElement());
		content.Add(font != null ? new TextElement(text, font) : new TextElement(text));
	}

	/// <summary>Middle of the longest polygon segment of the first bar, in view coords (a point on the rebar).</summary>
	private static Point MidOfLongestSegment(ModelPlacingBar bar, View view)
	{
		if (bar.Shapes == null || bar.Shapes.Count == 0) return null;
		Point best = null;
		double bestLen = -1;
		Point prev = null;
		foreach (Point mp in bar.Shapes[0])
		{
			Point vp = PanelAxis.ToView(mp, view);
			if (vp == null) continue;
			if (prev != null)
			{
				double len = Math.Sqrt((vp.X - prev.X) * (vp.X - prev.X) + (vp.Y - prev.Y) * (vp.Y - prev.Y));
				if (len > bestLen) { bestLen = len; best = new Point((vp.X + prev.X) * 0.5, (vp.Y + prev.Y) * 0.5, 0.0); }
			}
			prev = vp;
		}
		return best;
	}

	/// <summary>Extra paper offset (mm) for TOP IN FORM top/bottom chains, so column tags and bar marks fit between panel and chain.</summary>
	private const double FrontHorizontalStartPaper = 2.0; // line at 2+9=11 mm: band for bottom bar marks (step25: 12 gave 21 mm)
	/// <summary>A chained group must spread at least this far along its edge (mm, model).</summary>
	private const double PerimeterMinSpanMm = 150.0;

	/// <summary>
	/// Off: dimension points stay on the chain line (stations), which keeps the layout inside the sheet.
	/// On (experimental, 07-Dec run_step4): points on the rebar shape / part corners for associativity, but the
	/// set distance is then taken from scattered points and the chains were thrown outside the views.
	/// </summary>
	private static readonly bool UseRealDimensionPoints = false;

	/// <summary>Real (on-bar) dimension points for TOP IN FORM only (test on 08-Dec): set around its CreateModelFace calls.</summary>
	private static readonly bool RealPointsTopInForm = true;

	/// <summary>TOP IN FORM chains via the firm rebar dimension macro (Dimensions.AddRebarDimensionMark), test on 08-Dec.</summary>
	private static readonly bool RebarDimMacroTopInForm = true;

	/// <summary>END 2 and VIEW A chains via the same firm rebar dimension macro (ghost "?" points otherwise), test on 09-Dec.</summary>
	private static readonly bool RebarDimMacroSections = true;

	/// <summary>END 2: groups as Tekla rebar dimension marks (associative), single bars as API chains (09-Dec step18: ok).</summary>
	private static readonly bool RebarDimMacroEnd2 = true;

	/// <summary>
	/// VIEW A off (09-Dec step18): in the section many bars pass the same point, so Tekla tied points/tags to
	/// neighbouring bars (10M-8790 chain tagged 10M-170). VIEW A stays on the station chains until it is split
	/// into the engineer's A-A and B-B sections.
	/// </summary>
	private static readonly bool RebarDimMacroViewA = false;
	/// <summary>VIEW A API chains: dimension points on the bars (associative to the rebar) instead of stations.</summary>
	private static readonly bool RealPointsViewA = true;

	/// <summary>TOP IN FORM left/right chains: extra paper mm before the first chain, so its values (written on the
	/// panel side of the line) clear the panel edge, the SIDE labels and the marks (09-Dec: RB10M 0046 on SIDE B).</summary>
	private const double FrontVerticalStartPaper = 4.0;

	/// <summary>TOP IN FORM top chain: above the left/right chain tags (they stand ~20 mm over the panel since the
	/// tags moved to the top), as on the engineer sheet; the bottom chain keeps FrontHorizontalStartPaper.</summary>
	private const double FrontTopStartPaper = 12.0;
	/// <summary>Gap (paper mm) between the vertical chains' top tags and the top chain line.</summary>
	private const double TopChainOverTagsPaper = 3.0;
	/// <summary>Frame + gap of a vertical chain tag along the chain (paper mm).</summary>
	private const double VerticalTagPadPaper = 4.5; // step25: real tag ~17 mm for "RB10M 0046"
	/// <summary>Top chain start actually used (FrontTopStartPaper, raised above the vertical tags).</summary>
	private static double _topStartPaperUsed = FrontTopStartPaper;

	/// <summary>
	/// Engineer page 3: the top chain line is above the tags of the left/right chains. Measures the new
	/// vertical sets (tags included in their box) and returns the top-chain start (paper mm) that clears them.
	/// </summary>
	private static double TopStartAboveVerticalTags(List<ModelPlacingChain> vert, double panelTopY, int sc)
	{
		// Tekla gives no box for dimension sets (step24: vertical sets=0), so the tag is estimated:
		// RT tag = rotated text of the chain mark ("RB10M 0046") above the chain's top point.
		double start = FrontTopStartPaper;
		double needMax = double.MinValue;
		foreach (ModelPlacingChain ch in vert)
		{
			if (ch.Stations == null || ch.Stations.Count == 0) continue;
			double topPt = ch.Stations[ch.Stations.Count - 1];
			foreach (double st in ch.Stations) topPt = Math.Max(topPt, st);
			string mark = ch.SizeText ?? "";
			double tagLen = mark.Length * MarkCharWidthPaper + VerticalTagPadPaper;
			double need = (topPt - panelTopY) / sc + tagLen + TopChainOverTagsPaper;
			needMax = Math.Max(needMax, need);
		}
		// the first chain line sits at Start + one pitch (9 mm): step25 start=18 gave the line at 27 mm
		if (needMax - 9.0 > start) start = needMax - 9.0;
		Console.WriteLine("[place-r] vertical tags: need " + (needMax == double.MinValue ? "?" : needMax.ToString("0.0", CultureInfo.InvariantCulture))
			+ " mm above panel -> top chain start=" + start.ToString("0.0", CultureInfo.InvariantCulture) + " mm");
		return start;
	}

	/// <summary>VIEW A chain pitch (7 chains per side, the widest view on the sheet).</summary>
	private const double SectionChainPitch = 8.0;
	private bool _realPointsNow;

	/// <summary>Draw own text tags (and clear the template tags) even when the points sit on the bar.</summary>
	private bool _forceOwnTags;

	/// <summary>Engineer drawings combine equal spaces from 2 (2@240=480).</summary>
	private const int PlacingMinCombine = 2;

	/// <summary>
	/// For each bar of the group, the polygon point that lies furthest towards the chain side
	/// (top/bottom for a horizontal chain, left/right for a vertical one), in view coords.
	/// The point is on the rebar, so the dimension point associates to it. Falls back to the centres.
	/// </summary>
	private static List<Point> ShapePointsTowardSide(ModelPlacingBar bar, View view, bool horizontal, bool lowSide)
	{
		var result = new List<Point>();
		if (bar.Shapes != null)
		{
			foreach (List<Point> shape in bar.Shapes)
			{
				// Bar CENTRE line (Tekla dimensions rebar groups to the centre; detailing is centre to centre):
				// take the longest straight leg that runs across the chain (the bar's main leg) and use its end
				// on the chain side. For a bent bar this avoids a hook/leg vertex with a different centre.
				var vps = new List<Point>();
				foreach (Point mp in shape)
				{
					Point vp = PanelAxis.ToView(mp, view);
					if (vp != null) vps.Add(vp);
				}
				Point best = null;
				double bestLen = 0.0;
				for (int k = 1; k < vps.Count; k++)
				{
					Point a0 = vps[k - 1], a1 = vps[k];
					double along = horizontal ? Math.Abs(a1.X - a0.X) : Math.Abs(a1.Y - a0.Y);
					double across = horizontal ? Math.Abs(a1.Y - a0.Y) : Math.Abs(a1.X - a0.X);
					double len = Math.Sqrt(along * along + across * across);
					if (len < 1.0 || along > 0.2 * len) continue; // not a leg across the chain
					if (len <= bestLen) continue;
					bestLen = len;
					double k0 = horizontal ? a0.Y : a0.X, k1 = horizontal ? a1.Y : a1.X;
					best = (lowSide ? k0 <= k1 : k0 >= k1) ? a0 : a1;
				}
				if (best == null)
				{
					// no leg across the chain (bar seen end-on or along the chain): old rule, extreme vertex
					foreach (Point vp in vps)
					{
						double key = horizontal ? vp.Y : vp.X;
						double bestKey = best == null ? 0 : (horizontal ? best.Y : best.X);
						if (best == null || (lowSide ? key < bestKey : key > bestKey)) best = vp;
					}
				}
				if (best != null) result.Add(new Point(best.X, best.Y, 0.0));
			}
		}
		if (result.Count == 0 && bar.Centers != null)
		{
			foreach (Point c in bar.Centers)
			{
				Point vp = PanelAxis.ToView(c, view);
				if (vp != null) result.Add(new Point(vp.X, vp.Y, 0.0));
			}
		}
		return result;
	}

	/// <summary>Part corners first (they win a tie), then bar points; sorted along the chain, 1 mm de-dupe.</summary>
	private static List<Point> MergeRealPoints(List<Point> barPts, Point cornerA, Point cornerB, bool horizontal)
	{
		var all = new List<Point> { cornerA, cornerB };
		all.AddRange(barPts);
		var idx = new List<int>();
		for (int i = 0; i < all.Count; i++) idx.Add(i);
		idx.Sort((a, b) =>
		{
			double ka = horizontal ? all[a].X : all[a].Y;
			double kb = horizontal ? all[b].X : all[b].Y;
			int c = ka.CompareTo(kb);
			return c != 0 ? c : a.CompareTo(b);
		});
		var result = new List<Point>();
		double last = double.MinValue;
		foreach (int i in idx)
		{
			double k = horizontal ? all[i].X : all[i].Y;
			if (result.Count == 0 || k - last > 1.0)
			{
				result.Add(all[i]);
				last = k;
			}
		}
		return result;
	}

	private static List<double> StationsOf(List<Point> pts, bool horizontal)
	{
		var s = new List<double>();
		foreach (Point p in pts) s.Add(horizontal ? p.X : p.Y);
		return s;
	}

	private static List<ModelPlacingChain> OrderByEdge(List<KeyValuePair<double, ModelPlacingChain>> items)
	{
		// closest to the edge = innermost line, further groups stack outward
		items.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : string.CompareOrdinal(a.Value.Key, b.Value.Key));
		var list = new List<ModelPlacingChain>();
		foreach (var kv in items) list.Add(kv.Value);
		return list;
	}

	private static double Spread(List<double> values)
	{
		double lo = double.MaxValue, hi = double.MinValue;
		foreach (double v in values) { if (v < lo) lo = v; if (v > hi) hi = v; }
		return values.Count == 0 ? 0 : hi - lo;
	}

	private static double Average(List<double> values)
	{
		double sum = 0;
		foreach (double v in values) sum += v;
		return values.Count == 0 ? 0 : sum / values.Count;
	}

	/// <summary>Remove every dimension set in the view (macro, 2-tier and stale chains) before the rebar chains are drawn.</summary>
	private static int PurgeFrontDimensionSets(View front)
	{
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = front.GetObjects(new Type[] { typeof(StraightDimensionSet) });
			while (en != null && en.MoveNext())
				if (en.Current is StraightDimensionSet set) doomed.Add(set);
		}
		catch { }
		int n = 0;
		foreach (DrawingObject o in doomed)
		{
			try { if (o.Delete()) n++; } catch { }
		}
		return n;
	}

	private void CreateElevationChain(View front, List<double> stations, bool top, double anchorY, double paperDistance, int scale, string markText, string qtyText, double maxX, List<DrawingObject> made)
	{
		var pts = new PointList();
		foreach (double st in stations) pts.Add(new Point(st, anchorY, 0.0));
		Vector up = top ? new Vector(0.0, 1.0, 0.0) : new Vector(0.0, -1.0, 0.0);
		StraightDimensionSet set = null;
		try
		{
			var attrs = NewDimensionSetAttributes();
			try { attrs.LoadAttributes("standard"); } catch { }
			attrs.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
			attrs.Color = DrawingColors.Green;
			attrs.CombinedDimension.MinimumNumberToCombine = 2;
			attrs.CombinedDimension.Format = DimensionSetBaseAttributes.CombineFormats.NumberOfItemsTimesLengthEqualsResult;
			attrs.ShortDimension = DimensionSetBaseAttributes.ShortDimensionTypes.Outside;
			try { ApplyDimFont(attrs.Text.Font); } catch { }
			set = _dims.CreateDimensionSet(front, pts, up, paperDistance, attrs);
			if (set == null) set = _dims.CreateDimensionSet(front, pts, up, paperDistance);
			if (set != null) { try { set.Distance = paperDistance * scale; set.Modify(); } catch { } }
		}
		catch { }
		if (set != null) made.Add(set);
		double boxX = maxX + 8.0 * scale;
		double boxY = anchorY + (top ? paperDistance : -paperDistance) * scale;
		InsertPlacingText(front, boxX, boxY, markText, true, 0.0, made);
		InsertPlacingText(front, boxX, boxY - 3.5 * scale, qtyText, false, 0.0, made);
	}

	private void CreateElevationVerticalChain(View front, List<double> stations, double anchorX, double paperDistance, int scale, string markText, string qtyText, double maxY, List<DrawingObject> made)
	{
		var pts = new PointList();
		foreach (double st in stations) pts.Add(new Point(anchorX, st, 0.0));
		Vector up = paperDistance < 0 ? new Vector(-1.0, 0.0, 0.0) : new Vector(1.0, 0.0, 0.0);
		StraightDimensionSet set = null;
		try
		{
			var attrs = NewDimensionSetAttributes();
			try { attrs.LoadAttributes("standard"); } catch { }
			attrs.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
			attrs.Color = DrawingColors.Green;
			attrs.CombinedDimension.MinimumNumberToCombine = 2;
			attrs.CombinedDimension.Format = DimensionSetBaseAttributes.CombineFormats.NumberOfItemsTimesLengthEqualsResult;
			attrs.ShortDimension = DimensionSetBaseAttributes.ShortDimensionTypes.Outside;
			try { ApplyDimFont(attrs.Text.Font); } catch { }
			double absPaper = Math.Abs(paperDistance);
			set = _dims.CreateDimensionSet(front, pts, up, absPaper, attrs);
			if (set == null) set = _dims.CreateDimensionSet(front, pts, up, absPaper);
			if (set != null) { try { set.Distance = absPaper * scale; set.Modify(); } catch { } }
		}
		catch { }
		if (set != null) made.Add(set);
		double boxX = anchorX + paperDistance * scale + (paperDistance < 0 ? -8.0 * scale : 8.0 * scale);
		double boxY = maxY - 10.0 * scale;
		InsertPlacingText(front, boxX, boxY, markText, true, 90.0, made);
		InsertPlacingText(front, boxX + 3.5 * scale, boxY, qtyText, false, 90.0, made);
	}

	private static void PurgeInternalFrontDimensions(View front, double minX, double maxX, double minY, double maxY)
	{
		if (front == null) return;
		double realMinY = Math.Min(minY, maxY);
		double realMaxY = Math.Max(minY, maxY);
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = front.GetObjects(new Type[] { typeof(StraightDimensionSet) });
			while (en != null && en.MoveNext())
			{
				if (!(en.Current is StraightDimensionSet set)) continue;
				bool inside = false;
				try
				{
					DrawingObjectEnumerator kids = set.GetObjects();
					bool allInsideY = true;
					int count = 0;
					while (kids != null && kids.MoveNext())
					{
						if (kids.Current is StraightDimension sd && sd.StartPoint != null && sd.EndPoint != null)
						{
							count++;
							if (sd.StartPoint.Y < realMinY + 20.0 || sd.StartPoint.Y > realMaxY - 20.0
								|| sd.EndPoint.Y < realMinY + 20.0 || sd.EndPoint.Y > realMaxY - 20.0)
							{
								allInsideY = false;
							}
						}
					}
					if (count > 0 && allInsideY) inside = true;
				}
				catch { }
				if (inside) doomed.Add(set);
			}
		}
		catch { }
		foreach (DrawingObject o in doomed)
		{
			try { o.Delete(); } catch { }
		}
	}

	private List<ModelPlacingBar> ReadModelPlacingBars(View endView, View sectionView, View front, Tekla.Structures.Model.Part part)
	{
		var found = new List<ReinforcementBase>();
		var seen = new HashSet<int>();
		CollectDrawingRebar(endView, found, seen);
		CollectDrawingRebar(sectionView, found, seen);
		CollectDrawingRebar(front, found, seen);
		Console.WriteLine("[place-b] model rebar objects=" + found.Count.ToString(CultureInfo.InvariantCulture));
		Vector thick = ThicknessAxis(part, out double thickMid);
		Vector endNormal = ViewNormal(endView);
		Vector secNormal = ViewNormal(sectionView);
		var bars = new List<ModelPlacingBar>();
		foreach (ReinforcementBase drawingBar in found)
		{
			ModelPlacingBar bar = ReadOneModelBar(drawingBar);
			if (bar == null) continue;
			bar.MidThicknessCoord = thick != null && bar.Center != null ? Component(bar.Center, thick) : 0;
			bar.TopFace = thick != null && bar.Center != null && bar.MidThicknessCoord >= thickMid;

			// Zero hardcoded marks: pure 3D geometry and section plane intersection

			if (bar.PlanOnly)
			{
				bars.Add(bar);
				continue;
			}
			double endScore = ParallelScore(bar.Axis, endNormal);
			double secScore = ParallelScore(bar.Axis, secNormal);
			if (endScore < 0.75 && secScore < 0.75)
			{
				bar.PlanOnly = true;
				bar.Reason = "parallel-to-neither";
			}
			else if (Math.Abs(endScore - secScore) < 0.1 && endScore >= 0.75 && secScore >= 0.75)
			{
				bar.PlanOnly = true;
				bar.Reason = "parallel-to-both";
			}
			else if (endScore >= secScore)
			{
				bar.EndView = true;
				bar.Host = endView;
				bar.Reason = "straight-parallel-end";
			}
			else
			{
				// Model geometry: verify the bar penetrates the section cut plane
				bool intersectsSection = true;
				if (sectionView != null && bar.Start != null && bar.End != null)
				{
					Point v0 = PanelAxis.ToView(bar.Start, sectionView);
					Point v1 = PanelAxis.ToView(bar.End, sectionView);
					if (v0 != null && v1 != null)
					{
						intersectsSection = Math.Min(v0.Z, v1.Z) <= 25.0 && Math.Max(v0.Z, v1.Z) >= -25.0;
					}
				}
				if (intersectsSection)
				{
					bar.EndView = false;
					bar.Host = sectionView;
					bar.Reason = "straight-parallel-sec";
				}
				else
				{
					bar.PlanOnly = true;
					bar.Reason = "outside-section-cut";
				}
			}
			bars.Add(bar);
		}
		return bars;
	}

	private static void CollectDrawingRebar(View view, List<ReinforcementBase> found, HashSet<int> seen)
	{
		if (view == null) return;
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (!(en.Current is ReinforcementBase bar)) continue;
				int id = 0;
				try { if (bar.ModelIdentifier != null) id = bar.ModelIdentifier.ID; } catch { }
				if (id != 0 && !seen.Add(id)) continue;
				found.Add(bar);
			}
		}
		catch { }
	}

	private static bool CheckRebarCollinear(ArrayList points, out Point startPt, out Point endPt, out Vector barAxis, out double barLength, out double maxDeviation, out int pointCount)
	{
		startPt = null;
		endPt = null;
		barAxis = null;
		barLength = 0;
		maxDeviation = 0;
		pointCount = 0;
		if (points == null || points.Count < 2) return false;

		var pts = new List<Point>();
		foreach (object o in points)
		{
			if (o is Point p) pts.Add(p);
		}
		pointCount = pts.Count;
		if (pts.Count < 2) return false;

		startPt = pts[0];
		endPt = pts[pts.Count - 1];
		barLength = Distance.PointToPoint(startPt, endPt);
		if (barLength < 1.0) return false;

		barAxis = new Vector(endPt.X - startPt.X, endPt.Y - startPt.Y, endPt.Z - startPt.Z);
		barAxis.Normalize();

		if (pts.Count == 2)
		{
			maxDeviation = 0.0;
			return true;
		}

		const double tolMm = 1.5;
		for (int i = 1; i < pts.Count - 1; i++)
		{
			Point pi = pts[i];
			Vector w = new Vector(pi.X - startPt.X, pi.Y - startPt.Y, pi.Z - startPt.Z);
			double proj = w.Dot(barAxis);
			if (proj < -tolMm || proj > barLength + tolMm)
			{
				double devOut = Math.Max(-proj, proj - barLength);
				if (devOut > maxDeviation) maxDeviation = devOut;
				return false;
			}
			Vector perp = new Vector(w.X - proj * barAxis.X, w.Y - proj * barAxis.Y, w.Z - proj * barAxis.Z);
			double dev = Math.Sqrt(perp.X * perp.X + perp.Y * perp.Y + perp.Z * perp.Z);
			if (dev > maxDeviation) maxDeviation = dev;
			if (dev > tolMm)
			{
				return false;
			}
		}
		return true;
	}

	private ModelPlacingBar ReadOneModelBar(ReinforcementBase drawingBar)
	{
		if (drawingBar == null || _model == null) return null;
		Tekla.Structures.Model.ModelObject modelObject = null;
		try { modelObject = _model.SelectModelObject(drawingBar.ModelIdentifier); } catch { }
		var reinf = modelObject as Reinforcement;
		if (reinf == null) return null;
		ArrayList geoms = null;
		try { geoms = reinf.GetRebarGeometries(false); } catch { }
		if (geoms == null || geoms.Count == 0) return null;
		var geom0 = geoms[0] as RebarGeometry;
		if (geom0?.Shape?.Points == null) return null;

		bool isCollinear = CheckRebarCollinear(geom0.Shape.Points, out Point startPt, out Point endPt, out Vector axis, out double barLen, out double maxDev, out int ptsCount);

		var centers = new List<Point>();
		var shapes = new List<List<Point>>();
		double longest = barLen;
		foreach (object item in geoms)
		{
			var geom = item as RebarGeometry;
			if (geom?.Shape?.Points == null) continue;
			double sx = 0, sy = 0, sz = 0;
			int n = 0;
			Point prev = null;
			var shape = new List<Point>();
			foreach (object po in geom.Shape.Points)
			{
				if (po is Point p)
				{
					shape.Add(new Point(p.X, p.Y, p.Z));
					sx += p.X; sy += p.Y; sz += p.Z; n++;
					if (!isCollinear && prev != null)
					{
						double len = Distance.PointToPoint(prev, p);
						if (len > longest)
						{
							longest = len;
							axis = new Vector(p.X - prev.X, p.Y - prev.Y, p.Z - prev.Z);
						}
					}
					prev = p;
				}
			}
			if (n > 0) centers.Add(new Point(sx / n, sy / n, sz / n));
			if (shape.Count > 0) shapes.Add(shape);
		}
		if (centers.Count == 0 || axis == null || longest < 1.0) return null;
		axis.Normalize();
		int count = centers.Count;
		try { int reported = reinf.GetNumberOfRebars(); if (reported > 0) count = reported; } catch { }
		string size = "";
		if (reinf is RebarGroup group) size = group.Size ?? "";
		else if (reinf is SingleRebar single) size = single.Size ?? "";
		int lengthMm = (int)(Math.Round(longest / 10.0) * 10.0);
		Match number = Regex.Match(size ?? "", @"\d+");
		if (!number.Success) return null;

		int id = 0;
		try { if (drawingBar.ModelIdentifier != null) id = drawingBar.ModelIdentifier.ID; } catch { }
		string mark = "";
		try { reinf.GetReportProperty("REBAR_POS", ref mark); } catch { }
		if (string.IsNullOrWhiteSpace(mark))
		{
			try
			{
				if (reinf.NumberingSeries != null)
					mark = (reinf.NumberingSeries.Prefix ?? "") + (reinf.NumberingSeries.StartNumber > 0 ? reinf.NumberingSeries.StartNumber.ToString() : "");
			}
			catch { }
		}
		if (string.IsNullOrWhiteSpace(mark))
		{
			try { mark = reinf.Name ?? ""; } catch { }
		}

		var bar = new ModelPlacingBar
		{
			Id = id,
			Mark = string.IsNullOrWhiteSpace(mark) ? (number.Value + "M-" + lengthMm.ToString(CultureInfo.InvariantCulture)) : mark,
			Centers = centers,
			Shapes = shapes,
			Center = centers[0],
			Axis = axis,
			GroupCount = count,
			Key = number.Value + "M-" + lengthMm.ToString(CultureInfo.InvariantCulture),
			SizeText = number.Value + "M - " + lengthMm.ToString(CultureInfo.InvariantCulture),
			Start = startPt,
			End = endPt,
			PointsCount = ptsCount,
			IsCollinear = isCollinear,
			MaxDeviation = maxDev,
			Length = longest
		};
		double sxAll = 0, syAll = 0, szAll = 0;
		foreach (Point c in centers) { sxAll += c.X; syAll += c.Y; szAll += c.Z; }
		bar.Center = new Point(sxAll / centers.Count, syAll / centers.Count, szAll / centers.Count);

		if (!isCollinear)
		{
			bar.PlanOnly = true;
			bar.Reason = "bent-bar(pts=" + ptsCount.ToString(CultureInfo.InvariantCulture) + ",dev=" + maxDev.ToString("0.#", CultureInfo.InvariantCulture) + ")";
		}
		return bar;
	}

	private ModelPlacingChain BuildModelChain(ModelPlacingBar bar, Tekla.Structures.Model.Part part, List<string> labels)
	{
		if (bar.Host == null) return null;
		var stations = new List<double>();
		var barViewPoints = new List<Point>();
		// Every bar position is dimensioned (engineer end view); the old first/last-only shortcut is off.
		bool isFieldExtentGroup = false;
		if (isFieldExtentGroup)
		{
			double minCoord = double.MaxValue;
			double maxCoord = double.MinValue;
			foreach (Point center in bar.Centers)
			{
				Point viewPoint = PanelAxis.ToView(center, bar.Host);
				if (viewPoint == null) continue;
				if (viewPoint.X < minCoord) minCoord = viewPoint.X;
				if (viewPoint.X > maxCoord) maxCoord = viewPoint.X;
			}
			if (minCoord < maxCoord)
			{
				stations.Add(minCoord);
				stations.Add(maxCoord);
			}
		}
		else
		{
			foreach (Point center in bar.Centers)
			{
				Point viewPoint = PanelAxis.ToView(center, bar.Host);
				if (viewPoint == null) continue;
				stations.Add(bar.EndView ? viewPoint.X : viewPoint.Y);
				barViewPoints.Add(new Point(viewPoint.X, viewPoint.Y, 0.0));
			}
		}
		if (GetSolidBoundsInView(bar.Host, part, out double minX, out double maxX, out double minY, out double maxY))
		{
			stations.Add(bar.EndView ? Math.Min(minX, maxX) : Math.Min(minY, maxY));
			stations.Add(bar.EndView ? Math.Max(minX, maxX) : Math.Max(minY, maxY));
		}
		stations = DedupeStations(stations);
		if (stations.Count == 0) return null;
		string qty = FindQtyLabel(labels, bar.Key);
		bool fallback = string.IsNullOrEmpty(qty);
		if (fallback)
		{
			qty = bar.GroupCount.ToString(CultureInfo.InvariantCulture) + "x";
			Console.WriteLine("[place-b] qty fallback " + bar.Key + " " + qty);
		}
		return new ModelPlacingChain
		{
			Id = bar.Id,
			BarPoints = barViewPoints,
			EndView = bar.EndView,
			TopFace = bar.TopFace,
			Key = bar.Key,
			SizeText = bar.SizeText,
			QtyText = qty,
			QtyFallback = fallback,
			GroupCount = bar.GroupCount,
			Stations = stations,
			Extent = stations.Count >= 2 ? stations[stations.Count - 1] - stations[0] : 0,
			FaceName = bar.EndView ? (bar.TopFace ? "above" : "below") : (bar.TopFace ? "left" : "right")
		};
	}

	private string ApplyModelView(View view, Tekla.Structures.Model.Part part, List<ModelPlacingChain> chains, bool endView, int scale)
	{
		string name = endView ? "END 2" : "VIEW A";
		if (view == null)
		{
			Console.WriteLine("[place-b] kept native view=" + name + " reason=no-view");
			return "kept native reason=no-view";
		}
		if (chains.Count == 0)
		{
			Console.WriteLine("[place-b] kept native view=" + name + " reason=no-chains");
			return "kept native reason=no-chains";
		}
		if (!GetSolidBoundsInView(view, part, out double minX, out double maxX, out double minY, out double maxY))
		{
			Console.WriteLine("[place-b] kept native view=" + name + " reason=bounds");
			return "kept native reason=bounds";
		}
		double axisMin = endView ? Math.Min(minX, maxX) : Math.Min(minY, maxY);
		double axisMax = endView ? Math.Max(minX, maxX) : Math.Max(minY, maxY);
		double anchor = endView ? (minY + maxY) * 0.5 : (minX + maxX) * 0.5;
		double bMinX = Math.Min(minX, maxX), bMaxX = Math.Max(minX, maxX), bMinY = Math.Min(minY, maxY), bMaxY = Math.Max(minY, maxY);
		foreach (ModelPlacingChain chain in chains)
		{
			chain.Stations.Add(axisMin);
			chain.Stations.Add(axisMax);
			chain.Stations = DedupeStations(chain.Stations);
			if (chain.BarPoints != null && chain.BarPoints.Count > 0)
			{
				// END 2: horizontal chain, above = top edge; VIEW A: vertical chain, TopFace = left edge.
				Point cornerA, cornerB;
				if (endView)
				{
					double y = chain.TopFace ? bMaxY : bMinY;
					cornerA = new Point(bMinX, y, 0.0); cornerB = new Point(bMaxX, y, 0.0);
				}
				else
				{
					double x = chain.TopFace ? bMinX : bMaxX;
					cornerA = new Point(x, bMinY, 0.0); cornerB = new Point(x, bMaxY, 0.0);
				}
				chain.RealPoints = MergeRealPoints(chain.BarPoints, cornerA, cornerB, endView);
				if (UseRealDimensionPoints) chain.Stations = StationsOf(chain.RealPoints, endView);
			}
			chain.Extent = chain.Stations.Count >= 2 ? chain.Stations[chain.Stations.Count - 1] - chain.Stations[0] : 0;
		}
		// Side and order from where the bars sit in THIS view (engineer END 2 / A-A):
		// bars in the upper half -> chain above (END 2) / left half -> chain left (VIEW A);
		// on one side, the group nearest that edge is the innermost chain.
		var above = new List<ModelPlacingChain>();
		var below = new List<ModelPlacingChain>();
		var edgeDist = new Dictionary<ModelPlacingChain, double>();
		double midPerp = endView ? (bMinY + bMaxY) * 0.5 : (bMinX + bMaxX) * 0.5;
		foreach (ModelPlacingChain chain in chains)
		{
			bool first = chain.TopFace; // fallback: model thickness side
			double perp = midPerp;
			if (chain.BarPoints != null && chain.BarPoints.Count > 0)
			{
				double sum = 0;
				foreach (Point bp in chain.BarPoints) sum += endView ? bp.Y : bp.X;
				perp = sum / chain.BarPoints.Count;
				first = endView ? perp >= midPerp : perp <= midPerp;
			}
			chain.TopFace = first;
			chain.FaceName = endView ? (first ? "above" : "below") : (first ? "left" : "right");
			double edge = endView ? (first ? bMaxY : bMinY) : (first ? bMinX : bMaxX);
			edgeDist[chain] = Math.Abs(edge - perp);
			if (first) above.Add(chain);
			else below.Add(chain);
		}
		Comparison<ModelPlacingChain> byEdge = (a, b) =>
		{
			if (endView)
			{
				// engineer END view: the group with most bars is the inner chain (15M-2620 14x, then 10M-2620 6x,
				// single bars outermost)
				int n = b.GroupCount.CompareTo(a.GroupCount);
				if (n != 0) return n;
			}
			int c = edgeDist[a].CompareTo(edgeDist[b]);
			if (Math.Abs(edgeDist[a] - edgeDist[b]) > 1.0 && c != 0) return c;
			c = b.GroupCount.CompareTo(a.GroupCount);
			return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
		};
		above.Sort(byEdge);
		below.Sort(byEdge);
		foreach (ModelPlacingChain chain in above)
			Console.WriteLine("[place-c] " + name + " " + chain.FaceName + " " + chain.Key + " bars=" + chain.GroupCount.ToString(CultureInfo.InvariantCulture) + " edgeDist=" + edgeDist[chain].ToString("0", CultureInfo.InvariantCulture));
		foreach (ModelPlacingChain chain in below)
			Console.WriteLine("[place-c] " + name + " " + chain.FaceName + " " + chain.Key + " bars=" + chain.GroupCount.ToString(CultureInfo.InvariantCulture) + " edgeDist=" + edgeDist[chain].ToString("0", CultureInfo.InvariantCulture));
		int deleted = DeleteOldPlacingObjects(view);
		var made = new List<DrawingObject>();
		int expected = 0;
		int created = 0;
		int macroMade = 0;
		if (RebarDimMacroSections && (endView ? RebarDimMacroEnd2 : RebarDimMacroViewA))
		{
			// firm way (as TOP IN FORM): Tekla rebar dimension marks on the chain rebars, associative, then moved
			// to the station layout (above/below the centre line for END 2, left/right for VIEW A).
			var existing = SetsInView(view);
			var all = new List<ModelPlacingChain>(above);
			all.AddRange(below);
			macroMade = AddRebarDimMarksByMacro(view, all, endView ? PlacingDimAttrRight : PlacingDimAttrLeft, name);
			if (macroMade > 0)
			{
				var faces = new List<RebarDimFace>
				{
					new RebarDimFace { Name = endView ? "above" : "left", Horizontal = endView, Anchor = anchor, Sign = endView ? 1.0 : -1.0, Pitch = endView ? 9.0 : SectionChainPitch, Start = 0.0, Chains = above },
					new RebarDimFace { Name = endView ? "below" : "right", Horizontal = endView, Anchor = anchor, Sign = endView ? -1.0 : 1.0, Pitch = endView ? 9.0 : SectionChainPitch, Start = 0.0, Chains = below },
				};
				HashSet<ModelPlacingChain> done = PlaceRebarDimSets(view, faces, scale, existing);
				created += macroMade;
				expected += done.Count;
				// Tekla's rebar dimension mark skips single bars (Tekla support: centre dimensioning needs a group),
				// so the chains it did not make get an API chain in their own slot, points on the bar centres.
				int missing = all.Count - done.Count;
				if (missing > 0)
				{
					Console.WriteLine("[place-r] " + name + ": " + missing.ToString(CultureInfo.InvariantCulture) + " chain(s) not made by Tekla (single bars), API chains in their slots");
					// Points on the bar (pins, no ghost "?"), but OWN text tags: with points on a single bar Tekla tied the
					// template tag to a coincident bar and tagged the 15M-2360 chain "15M-240" (09-Dec step22).
					_realPointsNow = true;
					_forceOwnTags = true;
					try
					{
						created += CreateModelFace(view, above, endView, true, anchor, axisMax, scale, made, ref expected, 0.0, done);
						created += CreateModelFace(view, below, endView, false, anchor, axisMax, scale, made, ref expected, 0.0, done);
					}
					finally { _realPointsNow = false; _forceOwnTags = false; }
				}
			}
			else Console.WriteLine("[place-r] " + name + ": macro made nothing, API chains instead");
		}
		if (macroMade == 0)
		{
			// 10-Dec associativity check: VIEW A points sat on stations, the rule list offered only the wall and
			// embeds (no rebar), so a bar change would not move them. Points on the bars + own tags, as END 2 singles.
			bool realHere = !endView && RealPointsViewA;
			_realPointsNow = realHere;
			_forceOwnTags = realHere;
			try
			{
				created += CreateModelFace(view, above, endView, true, anchor, axisMax, scale, made, ref expected);
				created += CreateModelFace(view, below, endView, false, anchor, axisMax, scale, made, ref expected);
			}
			finally { _realPointsNow = false; _forceOwnTags = false; }
		}
		Console.WriteLine("[place-b] created " + name + " chains=" + chains.Count.ToString(CultureInfo.InvariantCulture)
			+ " objects=" + created.ToString(CultureInfo.InvariantCulture)
			+ " deleted=" + deleted.ToString(CultureInfo.InvariantCulture));
		return "created chains=" + chains.Count.ToString(CultureInfo.InvariantCulture) + " deleted=" + deleted.ToString(CultureInfo.InvariantCulture);
	}

	private int CreateModelFace(View view, List<ModelPlacingChain> face, bool endView, bool topFace, double anchor, double axisMax, int scale, List<DrawingObject> made, ref int expected, double startPaper = 0.0, HashSet<ModelPlacingChain> skip = null)
	{
		int created = 0;
		// VIEW A (vertical chains, 7 per side) is the widest view on the sheet: 8.5 mm keeps the rotated tag boxes clear
		double pitchPaper = endView ? 9.00 : SectionChainPitch;
		for (int i = 0; i < face.Count; i++)
		{
			ModelPlacingChain chain = face[i];
			if (chain.Stations.Count < 2) continue;
			if (skip != null && skip.Contains(chain)) continue; // already a Tekla rebar dimension mark in this slot
			double paper = startPaper + (i + 1) * pitchPaper;
			var pts = new PointList();
			bool real = (UseRealDimensionPoints || _realPointsNow) && chain.RealPoints != null && chain.RealPoints.Count >= 2;
			if (real)
			{
				// points on the rebar and on the part corners: Tekla associates them (pin, not a ghost cross)
				foreach (Point rp in chain.RealPoints) pts.Add(new Point(rp.X, rp.Y, 0.0));
			}
			else
			{
				foreach (double station in chain.Stations)
				{
					if (endView) pts.Add(new Point(station, anchor, 0.0));
					else pts.Add(new Point(anchor, station, 0.0));
				}
			}
			// The set distance is measured from the FIRST point (Tekla API docs). Station points all sit on the
			// anchor line; real points do not, so the distance is re-measured from the first real point to keep
			// the dimension line exactly where the station layout put it (anchor + paper).
			double basePerp = real ? (endView ? chain.RealPoints[0].Y : chain.RealPoints[0].X) : anchor;
			double sign = 1.0;
			if (endView) sign = topFace ? 1.0 : -1.0;
			else sign = topFace ? -1.0 : 1.0;
			double line = anchor + sign * paper * scale;
			double setPaper = paper;
			if (real)
			{
				setPaper = sign * (line - basePerp) / scale;
				if (setPaper < 1.0)
				{
					Console.WriteLine("[place-b] WARN real points beyond the line chain=" + chain.Key + " paper=" + setPaper.ToString("0.0", CultureInfo.InvariantCulture) + ", using 1.0");
					setPaper = 1.0;
				}
				Console.WriteLine("[place-b] real points chain=" + chain.Key + " n=" + chain.RealPoints.Count.ToString(CultureInfo.InvariantCulture)
					+ " anchor=" + anchor.ToString("0", CultureInfo.InvariantCulture) + " first=" + basePerp.ToString("0", CultureInfo.InvariantCulture)
					+ " paper " + paper.ToString("0.0", CultureInfo.InvariantCulture) + " -> " + setPaper.ToString("0.0", CultureInfo.InvariantCulture));
			}
			Vector up;
			if (endView) up = topFace ? new Vector(0.0, 1.0, 0.0) : new Vector(0.0, -1.0, 0.0);
			else up = topFace ? new Vector(-1.0, 0.0, 0.0) : new Vector(1.0, 0.0, 0.0);
			// Template rule (SP_Rebar_Dimension_Mark_2021_*_Tag.rdim): load the company file and link the
			// set to the drawing rebar, so Tekla fills the tags itself (STR bar: "SIZE - LENGTH", bent bar:
			// REBAR_POS; lower tag: "<count>x"), with line 161 / text 160, Arial 1.8, combine >= 3.
			// No colour / combine / tag overrides here: the attribute file is the rule.
			string attrFile = endView ? PlacingDimAttrRight : PlacingDimAttrLeft;
			ReinforcementBase rebarInView = FindDrawingRebarInView(view, chain.Id);
			bool linked = false;
			StraightDimensionSet set = null;
			try
			{
				StraightDimensionSet.StraightDimensionSetAttributes attrs = null;
				if (rebarInView != null)
				{
					try
					{
						attrs = new StraightDimensionSet.StraightDimensionSetAttributes(rebarInView, attrFile);
						linked = true;
					}
					catch (Exception ex)
					{
						Console.WriteLine("[place-b] WARN attrs(rebar," + attrFile + ") failed chain=" + chain.Key + ": " + ex.Message);
					}
				}
				if (attrs == null)
				{
					attrs = NewDimensionSetAttributes();
					bool loaded = false;
					try { loaded = attrs.LoadAttributes(attrFile); } catch { }
					if (!loaded)
					{
						try { attrs.LoadAttributes("standard"); } catch { }
						Console.WriteLine("[place-b] WARN attribute file '" + attrFile + "' not found, using standard");
					}
					Console.WriteLine("[place-b] WARN chain=" + chain.Key + " id=" + chain.Id.ToString(CultureInfo.InvariantCulture)
						+ " not linked to a drawing rebar in '" + view.Name + "' (tags fall back to text)");
				}
				// Engineer combines from 2 equal spaces (2@240=480, 2@291=582); the template file says 3.
				try { attrs.CombinedDimension.MinimumNumberToCombine = PlacingMinCombine; } catch { }
				set = _dims.CreateDimensionSet(view, pts, up, setPaper, attrs);
				if (set == null)
				{
					Console.WriteLine("[place-b] WARN template set null chain=" + chain.Key + " in '" + view.Name + "', plain fallback");
					linked = false;
					set = _dims.CreateDimensionSet(view, pts, up, setPaper);
				}
				if (set != null)
				{
					try { set.Distance = setPaper * scale; set.Modify(); } catch { }
					// Own text tags are drawn below for these chains. Once the drawing is shown in the editor Tekla
					// ties the points to every rebar passing there and fills the template tags for each (09-Dec
					// step19-21: columns of tag boxes under VIEW A), so the template tags are cleared.
					if (!(real && linked) || _forceOwnTags) ClearTemplateTags(set, chain.Key);
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine("[place-b] WARN create chain=" + chain.Key + ": " + ex.Message + " (plain fallback)");
				linked = false;
				try { set = _dims.CreateDimensionSet(view, pts, up, setPaper); } catch { }
			}
			Console.WriteLine("[place-b] dim view='" + view.Name + "' chain=" + chain.Key + " attr=" + attrFile
				+ " linked=" + (linked ? "yes" : "no") + " points=" + (real ? "real" : "station") + " created=" + (set != null ? "yes" : "no"));
			expected++;
			if (set != null)
			{
				created++;
				made.Add(set);
				double segSum = 0;
				for (int s = 1; s < chain.Stations.Count; s++)
					segSum += Math.Round(Math.Abs(chain.Stations[s] - chain.Stations[s - 1]));
				double expExtent = Math.Round(chain.Extent);
				bool pass = Math.Abs(segSum - expExtent) <= 1.0;
				Console.WriteLine("[ChainAssert] " + (pass ? "PASS" : "ERROR") + " view='" + view.Name + "' chain='" + chain.Key + "' face=" + chain.FaceName + " sum=" + segSum.ToString("0", CultureInfo.InvariantCulture) + " extent=" + expExtent.ToString("0", CultureInfo.InvariantCulture));
			}
			double tail = (3.72 + 1.0) * scale;

			// Tags: a set created from points does not get the template tags filled by Tekla
			// (only the UI Rebar dimension mark command does), so draw them in the template format:
			// framed "SIZE - LENGTH" (STR) / REBAR_POS (bent) above, "x , <n>x" below.
			string qtyStr = string.IsNullOrEmpty(chain.QtyText) ? "" : ("x , " + chain.QtyText);
			if (real && linked && set != null && !_forceOwnTags)
			{
				// points on the bar: Tekla fills the template tags itself (step18 END 2 showed both), so no text
				Console.WriteLine("[place-b] tags by template chain=" + chain.Key + " (no text tags)");
			}
			else if (endView)
			{
				// END 2: Boxes placed at the right side of the beam, horizontal angle = 0.0
				double boxX = axisMax + tail + 10.0 * scale;
				double boxY = line;
				expected++;
				if (InsertPlacingText(view, boxX, boxY, chain.SizeText, true, 0.0, made)) created++;
				expected++;
				if (InsertPlacingText(view, boxX, boxY - 3.5 * scale, qtyStr, false, 0.0, made)) created++;
			}
			else
			{
				// VIEW A: Boxes placed at the top of each vertical chain, rotated 90 degrees
				double boxX = line;
				double boxY = axisMax + tail + 8.0 * scale;
				expected++;
				if (InsertPlacingText(view, boxX, boxY, chain.SizeText, true, 90.0, made)) created++;
				expected++;
				if (InsertPlacingText(view, boxX + 3.5 * scale, boxY, qtyStr, false, 90.0, made)) created++;
			}
		}
		return created;
	}

	/// <summary>Company rebar dimension templates (model attributes folder). RT: tags at right end; LFT: tags at top/left end.</summary>
	private const string PlacingDimAttrRight = "SP_Rebar_Dimension_Mark_2021_RT_Tag";
	private const string PlacingDimAttrLeft = "SP_Rebar_Dimension_Mark_2021_LFT_Tag";
	// TOP IN FORM pinwheel tag sides (see RebuildPlacingElevation)
	private const string PlacingTopTagAttr = PlacingDimAttrRight;
	private const string PlacingBottomTagAttr = PlacingDimAttrRight;
	private const string PlacingLeftTagAttr = PlacingDimAttrRight;
	private const string PlacingRightTagAttr = PlacingDimAttrRight;

	/// <summary>The drawing rebar object for a model rebar id inside one view (needed to link a dimension set).</summary>
	private static ReinforcementBase FindDrawingRebarInView(View view, int modelId)
	{
		if (view == null || modelId == 0) return null;
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (en.Current is ReinforcementBase rb && rb.ModelIdentifier != null && rb.ModelIdentifier.ID == modelId)
					return rb;
			}
		}
		catch { }
		return null;
	}

	private static bool InsertPlacingText(View view, double x, double y, string text, bool frame, double angle, List<DrawingObject> made)
	{
		try
		{
			var label = new Text(view, new Point(x, y, 0.0), text ?? "");
			label.Attributes.Frame.Type = frame ? FrameTypes.Rectangular : FrameTypes.None;
			if (frame) label.Attributes.Frame.Color = DrawingColors.Green;
			label.Attributes.Font.Color = DrawingColors.Red;
			label.Attributes.Angle = angle;
			try { ApplyDimFont(label.Attributes.Font); } catch { }
			if (!label.Insert()) return false;
			made.Add(label);
			return true;
		}
		catch { return false; }
	}

	private static int DeleteOldPlacingObjects(View view)
	{
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (!(en.Current is DrawingObject obj)) continue;
				if (obj is StraightDimensionSet || obj is StraightDimension || obj is MarkBase || obj is LeaderLine)
					doomed.Add(obj);
				else if (obj is Text text)
				{
					string s = text.TextString ?? "";
					if (Regex.IsMatch(s, @"\d+\s*M", RegexOptions.IgnoreCase) || Regex.IsMatch(s, @"\d+\s*x", RegexOptions.IgnoreCase))
						doomed.Add(obj);
				}
			}
		}
		catch { }
		int n = 0;
		foreach (DrawingObject obj in doomed)
		{
			try { if (obj.Delete()) n++; } catch { }
		}
		return n;
	}

	private List<string> ReadPlacingQtyLabels(ContainerView sheet, View front)
	{
		var labels = new List<string>();
		void Take(DrawingObjectEnumerator en)
		{
			while (en != null && en.MoveNext())
			{
				if (en.Current is MarkBase mark)
				{
					string text = FlattenMarkText(mark);
					if (!string.IsNullOrWhiteSpace(text)) labels.Add(text);
				}
				else if (en.Current is Text text && !string.IsNullOrWhiteSpace(text.TextString))
					labels.Add(text.TextString);
			}
		}
		try { Take(sheet?.GetAllObjects()); } catch { }
		try { Take(front?.GetAllObjects()); } catch { }
		return labels;
	}

	private static string FindQtyLabel(List<string> labels, string key)
	{
		if (labels == null || string.IsNullOrEmpty(key)) return "";
		string compact = key.Replace("-", "");
		foreach (string label in labels)
		{
			string flat = Regex.Replace(label ?? "", @"\s+", "");
			if (flat.IndexOf(key, StringComparison.OrdinalIgnoreCase) < 0
				&& flat.IndexOf(compact, StringComparison.OrdinalIgnoreCase) < 0)
				continue;
			Match qty = Regex.Match(label, @"x\s*,\s*\d+\s*x|\d+\s*x", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
			if (qty.Success) return qty.Value.Trim();
		}
		return "";
	}

	private static Vector ViewNormal(View view)
	{
		if (view == null) return null;
		try
		{
			CoordinateSystem cs = view.ViewCoordinateSystem;
			if (cs?.AxisX == null || cs.AxisY == null) return null;
			Vector normal = cs.AxisX.Cross(cs.AxisY);
			if (normal == null) return null;
			normal.Normalize();
			return normal;
		}
		catch { return null; }
	}

	private static double ParallelScore(Vector axis, Vector normal)
	{
		if (axis == null || normal == null) return 0;
		double dot = axis.Dot(normal);
		return Math.Abs(dot);
	}

	private static Vector ThicknessAxis(Tekla.Structures.Model.Part part, out double mid)
	{
		mid = 0;
		if (part == null) return null;
		Solid solid = null;
		try { solid = part.GetSolid(); } catch { }
		if (solid?.MinimumPoint == null || solid.MaximumPoint == null) return null;
		double dx = Math.Abs(solid.MaximumPoint.X - solid.MinimumPoint.X);
		double dy = Math.Abs(solid.MaximumPoint.Y - solid.MinimumPoint.Y);
		double dz = Math.Abs(solid.MaximumPoint.Z - solid.MinimumPoint.Z);
		if (dx <= dy && dx <= dz)
		{
			mid = (solid.MinimumPoint.X + solid.MaximumPoint.X) * 0.5;
			return new Vector(1, 0, 0);
		}
		if (dy <= dx && dy <= dz)
		{
			mid = (solid.MinimumPoint.Y + solid.MaximumPoint.Y) * 0.5;
			return new Vector(0, 1, 0);
		}
		mid = (solid.MinimumPoint.Z + solid.MaximumPoint.Z) * 0.5;
		return new Vector(0, 0, 1);
	}

	private static double Component(Point point, Vector axis)
	{
		if (Math.Abs(axis.X) > 0.5) return point.X;
		if (Math.Abs(axis.Y) > 0.5) return point.Y;
		return point.Z;
	}

	private static double Median(List<double> values)
	{
		if (values == null || values.Count == 0) return 0;
		var copy = new List<double>(values);
		copy.Sort();
		return copy[copy.Count / 2];
	}

	private void WritePlacingReport(View endView, View sectionView, Tekla.Structures.Model.Part part, int scale, string scaleReason, List<ModelPlacingChain> endChains, List<ModelPlacingChain> secChains, List<ModelPlacingBar> planOnly, List<ModelPlacingBar> allBars, string endResult, string secResult, bool apply)
	{
		var sb = new StringBuilder();
		if (!apply)
		{
			bool cleanMark = CleanMarkRequested
				|| Environment.CommandLine.IndexOf("--clean-mark", StringComparison.OrdinalIgnoreCase) >= 0
				|| Environment.CommandLine.IndexOf("--delete-existing", StringComparison.OrdinalIgnoreCase) >= 0;
			if (cleanMark)
				sb.AppendLine("NOTE: Combined with --clean-mark: the placing sheet was deleted and REBUILT by the macro; CleanPlacing post-processing was skipped.");
			else
				sb.AppendLine("NOTE: Dry-run mode: report model chains only; CleanPlacing post-processing skipped; drawing unchanged.");
		}
		sb.AppendLine("NOTE: VIEW A engineer boxes: rotated 90 deg, two text lines, pitch = box width + gap derived from text height (1.8 mm font, 2 lines) and scale, all on chain top.");
		sb.AppendLine("command=" + Environment.CommandLine);
		sb.AppendLine("piece=" + (_activePiece ?? ""));
		sb.AppendLine("apply=" + (apply ? "yes" : "no"));
		sb.AppendLine("scale=1:" + scale.ToString(CultureInfo.InvariantCulture) + " reason=" + scaleReason);
		sb.AppendLine("END 2 " + endResult);
		AppendChainReport(sb, "END2", endChains);
		sb.AppendLine("VIEW A " + secResult);
		AppendChainReport(sb, "VIEW_A", secChains);
		sb.AppendLine("plan-only count=" + planOnly.Count.ToString(CultureInfo.InvariantCulture));
		foreach (ModelPlacingBar bar in planOnly)
			sb.AppendLine("plan-only " + bar.Key + " reason=" + bar.Reason + " bars=" + bar.GroupCount.ToString(CultureInfo.InvariantCulture));
		sb.AppendLine("=== PER-BAR DUMP (" + (allBars != null ? allBars.Count : 0).ToString(CultureInfo.InvariantCulture) + " bars) ===");
		if (allBars != null)
		{
			foreach (ModelPlacingBar bar in allBars)
			{
				string typeStr = bar.IsCollinear ? "STRAIGHT" : "BENT";
				string startStr = bar.Start != null ? string.Format(CultureInfo.InvariantCulture, "({0:0.#},{1:0.#},{2:0.#})", bar.Start.X, bar.Start.Y, bar.Start.Z) : "(none)";
				string endStr = bar.End != null ? string.Format(CultureInfo.InvariantCulture, "({0:0.#},{1:0.#},{2:0.#})", bar.End.X, bar.End.Y, bar.End.Z) : "(none)";
				string axisStr = bar.Axis != null ? string.Format(CultureInfo.InvariantCulture, "({0:0.###},{1:0.###},{2:0.###})", bar.Axis.X, bar.Axis.Y, bar.Axis.Z) : "(none)";
				string chosenView = bar.PlanOnly ? "plan-only" : (bar.EndView ? "END 2" : "VIEW A");
				string face = bar.PlanOnly ? "none" : (bar.EndView ? (bar.TopFace ? "above" : "below") : (bar.TopFace ? "left" : "right"));

				sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
					"bar id={0} mark={1} size={2} shape={3} pts={4} collinear={5} maxDev={6:0.##} len={7:0.#} count={8} start={9} end={10} axis={11} thickCoord={12:0.#} view={13} face={14} reason={15}",
					bar.Id, bar.Mark, bar.SizeText, typeStr, bar.PointsCount, bar.IsCollinear ? "yes" : "no", bar.MaxDeviation, bar.Length, bar.GroupCount,
					startStr, endStr, axisStr, bar.MidThicknessCoord, chosenView, face, bar.Reason));
			}
		}
		double endSpan = 0, secSpan = 0;
		if (GetSolidBoundsInView(endView, part, out double e0, out double e1, out _, out _)) endSpan = Math.Abs(e1 - e0);
		if (GetSolidBoundsInView(sectionView, part, out _, out _, out double s0, out double s1)) secSpan = Math.Abs(s1 - s0);
		sb.AppendLine("extent END2=" + endSpan.ToString("0.#", CultureInfo.InvariantCulture)
			+ " VIEW_A=" + secSpan.ToString("0.#", CultureInfo.InvariantCulture));
		AppendAcceptance(sb, endChains, secChains, endSpan, secSpan, scale);
		string dir = string.IsNullOrEmpty(_pdfDir) ? Path.Combine("Export", "CivilDrawings") : _pdfDir;
		try
		{
			Directory.CreateDirectory(dir);
			string path = Path.Combine(dir, "placing_report.txt");
			File.WriteAllText(path, sb.ToString());
			Console.WriteLine("[place-b] report " + path);
		}
		catch (Exception ex)
		{
			Console.WriteLine("[place-b] report: " + ex.Message);
		}
		Console.Write(sb.ToString());
	}

	private static void AppendChainReport(StringBuilder sb, string viewName, List<ModelPlacingChain> chains)
	{
		var sums = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (ModelPlacingChain chain in chains)
		{
			sb.AppendLine(viewName + " " + chain.FaceName + " " + chain.Key
				+ " bars=" + chain.GroupCount.ToString(CultureInfo.InvariantCulture)
				+ " points=" + chain.Stations.Count.ToString(CultureInfo.InvariantCulture)
				+ " extent=" + chain.Extent.ToString("0.#", CultureInfo.InvariantCulture)
				+ " qty=" + chain.QtyText + (chain.QtyFallback ? " fallback" : ""));
			sums.TryGetValue(chain.Key, out int n);
			sums[chain.Key] = n + chain.GroupCount;
		}
		foreach (KeyValuePair<string, int> kv in sums)
			sb.AppendLine(viewName + " sum " + kv.Key + " bars=" + kv.Value.ToString(CultureInfo.InvariantCulture));
	}

	private void AppendAcceptance(StringBuilder sb, List<ModelPlacingChain> endChains, List<ModelPlacingChain> secChains, double endSpan, double secSpan, int scale)
	{
		if ((_activePiece ?? "").IndexOf("W10-78", StringComparison.OrdinalIgnoreCase) < 0) return;
		sb.AppendLine("score extent END2 " + (Math.Abs(endSpan - 5120.0) <= 25.0 ? "pass" : "fail")
			+ " VIEW_A " + (Math.Abs(secSpan - 3475.0) <= 25.0 ? "pass" : "fail")
			+ " scale " + (scale == 50 ? "pass" : "fail"));
		ScoreFace(sb, "END2 above", endChains, true, "above", new[] { "10M-2460", "10M-2460", "15M-3120", "10M-3120" });
		ScoreFace(sb, "END2 below", endChains, true, "below", new[] { "10M-3370", "15M-3370", "10M-310" });
		ScoreFace(sb, "VIEW_A left", secChains, false, "left", new[] { "10M-2570", "10M-1830", "10M-5020", "15M-5020", "10M-1430", "15M-2440" });
		ScoreFace(sb, "VIEW_A right", secChains, false, "right", new[] { "15M-2440", "10M-740", "15M-5020", "10M-1830", "10M-2570" });
	}

	private static void ScoreFace(StringBuilder sb, string title, List<ModelPlacingChain> chains, bool endView, string face, string[] expect)
	{
		var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		int extra = 0;
		foreach (ModelPlacingChain chain in chains)
		{
			if (chain.EndView != endView || !string.Equals(chain.FaceName, face, StringComparison.OrdinalIgnoreCase)) continue;
			counts.TryGetValue(chain.Key, out int n);
			counts[chain.Key] = n + 1;
		}
		var need = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (string key in expect)
		{
			need.TryGetValue(key, out int n);
			need[key] = n + 1;
		}
		foreach (KeyValuePair<string, int> kv in need)
		{
			counts.TryGetValue(kv.Key, out int n);
			sb.AppendLine("score " + title + " " + kv.Key + " x" + kv.Value.ToString(CultureInfo.InvariantCulture)
				+ " " + (n == kv.Value ? "pass" : "fail") + " count=" + n.ToString(CultureInfo.InvariantCulture));
		}
		foreach (KeyValuePair<string, int> kv in counts)
		{
			if (!need.ContainsKey(kv.Key))
			{
				extra += kv.Value;
				sb.AppendLine("score " + title + " extra " + kv.Key + " count=" + kv.Value.ToString(CultureInfo.InvariantCulture) + " fail");
			}
		}
		if (extra == 0 && counts.Count == need.Count)
			sb.AppendLine("score " + title + " lines " + expect.Length.ToString(CultureInfo.InvariantCulture));
	}
}
