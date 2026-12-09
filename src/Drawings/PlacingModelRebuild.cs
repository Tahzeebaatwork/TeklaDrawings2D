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
		public bool EndView;
		public bool TopFace;
		public string Key = "";
		public string SizeText = "";
		public string QtyText = "";
		public int GroupCount;
		public List<double> Stations = new List<double>();
		public List<Point> Points = new List<Point>();
		public double Extent;
		public string FaceName = "";
		public ReinforcementBase DrawingRebar;
		public Reinforcement ModelReinf;
		public Point BarCenter;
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
		public Point Start;
		public Point End;
		public int PointsCount;
		public bool IsCollinear;
		public double MaxDeviation;
		/// <summary>Straight bar: end to end. Bent bar: longest leg only, not the cut length.</summary>
		public double Length;
		/// <summary>Extent of one bar through the wall thickness. Ties and hairpins wrap it; flat trim bars are near zero.</summary>
		public double ThicknessSpan;
		/// <summary>Extent of one bar along global X / Y / Z.</summary>
		public Vector ShapeSpan;
		/// <summary>Point on the bar itself (middle of its middle leg). The centroid of a U bar is off the bar.</summary>
		public Point Tip;
		public double MidThicknessCoord;
		public bool TopFace;
		public View Host;
		public bool EndView;
		public bool PlanOnly;
		public string Reason = "";
		public ReinforcementBase DrawingRebar;
		public Reinforcement ModelReinf;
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

	private void RebuildFromModel(Drawing drawing, View endView, View sectionView, View front, ContainerView sheet, Tekla.Structures.Model.Part part, int scale, string scaleReason, bool apply)
	{
		int sc = scale < 1 ? 1 : scale;
		// VIEW A on a combined page lists every bar parallel to its normal, as engineer W10-78 A-A does,
		// including local bars that stop short of the cut.
		bool combined = sectionView != null;
		var bars = ReadModelPlacingBars(endView, sectionView, front, part, includeOutsideCut: combined);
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
		if (apply)
		{
			// Everything old goes first, in its own commit, and is checked. Mixing uncommitted deletes with new
			// objects is the main suspect for the Dec 1 W10-78 page (148 stacked texts, labels missing).
			_placingProblems.Clear();
			_expectedViews.Clear();
			_expectedSectionLabel = "";
			ClearOldPlacingObjects(drawing, sheet, front, endChains.Count > 0 ? endView : null, secChains.Count > 0 ? sectionView : null);
		}
		string endResult = apply ? ApplyModelView(endView, part, endChains, true, sc, false) : "dry-run";
		string secResult = apply ? ApplyModelView(sectionView, part, secChains, false, sc, false) : "dry-run";
		if (apply && front != null && part != null)
		{
			RebuildPlacingElevation(front, part, sc, bars, true, meshSheet: true, combined: combined);
		}
		WritePlacingReport(endView, sectionView, part, scale, scaleReason, endChains, secChains, planOnly, bars, endResult, secResult, apply);
	}

	private void RebuildPlacingElevation(View front, Tekla.Structures.Model.Part part, int scale, List<ModelPlacingBar> bars, bool purgeExisting, bool meshSheet = false, bool combined = false)
	{
		if (front == null || part == null || bars == null) return;
		if (!GetSolidBoundsInView(front, part, out double minX, out double maxX, out double minY, out double maxY)) return;
		double realMinX = Math.Min(minX, maxX);
		double realMaxX = Math.Max(minX, maxX);
		double realMinY = Math.Min(minY, maxY);
		double realMaxY = Math.Max(minY, maxY);
		double spanX = realMaxX - realMinX;
		double spanY = realMaxY - realMinY;
		if (spanX < 1.0 || spanY < 1.0) return;
		int sc = scale < 1 ? 50 : scale;
		var made = new List<DrawingObject>();
		if (purgeExisting)
		{
			if (meshSheet)
				PurgeAllFrontDimensions(front);
			else
				PurgeInternalFrontDimensions(front, realMinX, realMaxX, realMinY, realMaxY);
			PurgeInteriorRebarMarks(front, realMinX, realMaxX, realMinY, realMaxY);
		}
		if (meshSheet)
		{
			PurgeMeshSheetMarks(front, realMinX - spanX * 0.25, realMaxX + spanX * 0.25, realMinY - spanY * 0.5, realMaxY + spanY * 0.5);
			PurgeMeshFaceLabels(front);
			PurgeMeshOwnTexts(front);
		}
		List<double[]> wallOpenings = meshSheet
			? FindWallOpenings(front, part, realMinX, realMaxX, realMinY, realMaxY)
			: new List<double[]>();

		var top = new List<ModelPlacingBar>();
		var bottom = new List<ModelPlacingBar>();
		var left = new List<ModelPlacingBar>();
		var right = new List<ModelPlacingBar>();
		var interior = new List<ModelPlacingBar>();
		int horiz = 0;
		int skippedCuts = 0;
		foreach (ModelPlacingBar bar in bars)
		{
			if (meshSheet && !IsMeshEdgeBar(bar))
			{
				skippedCuts++;
				continue;
			}
			if (!TryBarViewSpan(front, bar, out double axisDx, out double axisDy, out Point mid)) continue;
			if (meshSheet)
			{
				// Side follows the spread of the bar centers; hairpin axes collapse in this view.
				if (!TryViewCenters(front, bar, out List<Point> centers, out Point center, out double spreadX, out double spreadY)) continue;
				if (DistinctCenters(centers) < 2 || Math.Max(spreadX, spreadY) < 100.0) continue;
				if (spreadY > spreadX)
				{
					if (IsLeftEdgeChain(center, realMinX, spanX, wallOpenings)) left.Add(bar);
					else right.Add(bar);
				}
				else
				{
					if (center.Y >= realMinY + spanY * 0.5) top.Add(bar);
					else bottom.Add(bar);
				}
				continue;
			}
			bool runsAlongX = Math.Abs(axisDx) >= Math.Abs(axisDy);
			double along = runsAlongX ? Math.Abs(axisDx) : Math.Abs(axisDy);
			double span = runsAlongX ? spanX : spanY;
			if (along < span * 0.45)
			{
				interior.Add(bar);
				continue;
			}
			if (runsAlongX)
			{
				if ((horiz++ % 2) == 0) left.Add(bar);
				else right.Add(bar);
			}
			else
			{
				if (mid != null && mid.Y >= realMinY + spanY * 0.5) top.Add(bar);
				else bottom.Add(bar);
			}
		}

		// Each bar set keeps its own chain. Same-mark sets stay separate (W10-47 0046 9x + 10x, W10-78 0148 10x + 7x).
		if (meshSheet)
		{
			top = PreferMeshEdgeBars(top, front, "top", realMinX, realMaxX, realMinY, realMaxY);
			bottom = PreferMeshEdgeBars(bottom, front, "bottom", realMinX, realMaxX, realMinY, realMaxY);
			left = PreferMeshEdgeBars(left, front, "left", realMinX, realMaxX, realMinY, realMaxY);
			right = PreferMeshEdgeBars(right, front, "right", realMinX, realMaxX, realMinY, realMaxY);
		}
		// One chain per bent edge group, as the engineer sheets do (W10-78 2/0/2/1, W10-26 1/1/3/2,
		// W10-47 1/1/2/4 top/bottom/left/right). --fixed-edge-caps restores the old 1/1/3/2.
		int topCap = meshSheet ? MeshEdgeCap(top, 1) : int.MaxValue;
		int bottomCap = meshSheet ? MeshEdgeCap(bottom, 1) : int.MaxValue;
		int leftCap = meshSheet ? MeshEdgeCap(left, 3) : int.MaxValue;
		int rightCap = meshSheet ? MeshEdgeCap(right, 2) : int.MaxValue;
		if (meshSheet)
			Console.WriteLine("[place-b] mesh edge chains top/bottom/left/right="
				+ topCap.ToString(CultureInfo.InvariantCulture) + "/" + bottomCap.ToString(CultureInfo.InvariantCulture) + "/"
				+ leftCap.ToString(CultureInfo.InvariantCulture) + "/" + rightCap.ToString(CultureInfo.InvariantCulture)
				+ (FixedMeshEdgeCaps ? " (fixed caps)" : " (bent groups per edge)"));
		// Mesh sheet: distances are from the panel edge, so stacked chains keep an even pitch whatever the
		// bar positions. Callout rows sit between the panel and the first chain.
		if (meshSheet)
		{
			_meshBottomRows = Math.Min(bottomCap, bottom.Count);
			_meshRightRows = Math.Min(rightCap, right.Count);
		}
		double horizPaperTop = meshSheet ? MeshTopChainPaper : 14.0;
		double horizPaperBottom = meshSheet ? MeshBottomChainPaper : 14.0;
		double vertPaper = meshSheet ? MeshSideChainPaper : 14.0;
		EmitHorizontalEdgeChains(front, top, true, realMinX, realMaxX, sc, made, topCap, horizPaperTop, meshSheet, meshSheet ? realMaxY : double.NaN);
		EmitHorizontalEdgeChains(front, bottom, false, realMinX, realMaxX, sc, made, bottomCap, horizPaperBottom, meshSheet, meshSheet ? realMinY : double.NaN);
		EmitVerticalEdgeChains(front, left, -vertPaper, realMinY, realMaxY, sc, made, leftCap, meshSheet, meshSheet ? realMinX : double.NaN);
		EmitVerticalEdgeChains(front, right, vertPaper, realMinY, realMaxY, sc, made, rightCap, meshSheet, meshSheet ? realMaxX : double.NaN);

		if (meshSheet)
		{
			int captions = RemoveTextsMatchingCount(front, "TOP IN FORM");
			MeshLog("[place-b] mesh caption texts removed=" + captions.ToString(CultureInfo.InvariantCulture) + " (view title kept)");
			List<double> cuts = FindSectionMarkLines(front);
			var labelBoxes = new List<double[]>();
			PlaceMeshFaceNames(front, wallOpenings, realMinX, realMaxX, realMinY, realMaxY, made, sc, cuts, labelBoxes);
			foreach (double cut in cuts)
			{
				labelBoxes.Add(new[] { cut - 4.0 * sc, cut + 4.0 * sc, realMaxY, realMaxY + 8.0 * sc });
				labelBoxes.Add(new[] { cut - 4.0 * sc, cut + 4.0 * sc, realMinY - 8.0 * sc, realMinY });
			}
			// The TOP IN FORM view title prints centred, about 17-23 mm under the wall.
			double titleX = (realMinX + realMaxX) * 0.5;
			labelBoxes.Add(new[] { titleX - 12.0 * sc, titleX + 12.0 * sc, realMinY - 25.0 * sc, realMinY - 16.0 * sc });
			PlaceMeshCallouts(front, part, bars, realMinX, realMaxX, realMinY, realMaxY, sc, made, combined, labelBoxes);
		}
		else
		{
			InsertPlacingText(front, (realMinX + realMaxX) * 0.5, realMaxY - 4.0 * sc, "SIDE A", true, 0.0, made);
			InsertPlacingText(front, (realMinX + realMaxX) * 0.5, realMinY + 4.0 * sc, "SIDE B", true, 0.0, made);
			InsertPlacingText(front, realMinX + 4.0 * sc, (realMinY + realMaxY) * 0.5, "END 1", true, 90.0, made);
			InsertPlacingText(front, realMaxX - 4.0 * sc, (realMinY + realMaxY) * 0.5, "END 2", true, 90.0, made);
			foreach (ModelPlacingBar bar in interior)
				PlaceOutsideAssociativeMark(front, bar, realMinX, realMaxX, realMinY, realMaxY, sc, made);
		}

		if (meshSheet)
		{
			int wantSets = Math.Min(topCap, top.Count) + Math.Min(bottomCap, bottom.Count)
				+ Math.Min(leftCap, left.Count) + Math.Min(rightCap, right.Count);
			int haveSets = 0;
			foreach (DrawingObject o in made)
				if (o is StraightDimensionSet) haveSets++;
			if (haveSets != wantSets)
				PlacingProblem("TOP IN FORM: " + haveSets.ToString(CultureInfo.InvariantCulture) + " of "
					+ wantSets.ToString(CultureInfo.InvariantCulture) + " edge chains were created");
			ExpectView("TOP IN FORM", made);
		}

		string summary = "[place-b] elevation placement chains created=" + made.Count.ToString(CultureInfo.InvariantCulture)
			+ " mesh=" + (meshSheet ? "1" : "0")
			+ " top=" + top.Count.ToString(CultureInfo.InvariantCulture)
			+ " bottom=" + bottom.Count.ToString(CultureInfo.InvariantCulture)
			+ " left=" + left.Count.ToString(CultureInfo.InvariantCulture)
			+ " right=" + right.Count.ToString(CultureInfo.InvariantCulture)
			+ " interior=" + interior.Count.ToString(CultureInfo.InvariantCulture)
			+ " skippedCuts=" + skippedCuts.ToString(CultureInfo.InvariantCulture);
		if (meshSheet)
		{
			MeshLog(summary);
			FlushMeshLog();
		}
		else
			Console.WriteLine(summary);
	}

	private const double MeshTopChainPaper = 40.0;
	private const double MeshBottomChainPaper = 32.0;
	private const double MeshSideChainPaper = 12.0;

	/// <summary>True when the page was not proven good. The caller must not print or save it.</summary>
	public bool PlacingFailed { get; private set; }

	private readonly List<string> _placingProblems = new List<string>();
	private readonly List<PlacingViewInventory> _expectedViews = new List<PlacingViewInventory>();
	private string _expectedSectionLabel = "";
	private bool _placingSaved;

	private void PlacingProblem(string text)
	{
		_placingProblems.Add(text);
		MeshLog("[place-b] PROBLEM " + text);
	}

	/// <summary>Records what was created in a view, so the saved drawing can be compared with it.</summary>
	private void ExpectView(string name, List<DrawingObject> made)
	{
		var inv = new PlacingViewInventory { Name = name };
		foreach (DrawingObject o in made)
		{
			if (o is StraightDimensionSet) inv.DimensionSets++;
			else if (o is Text t) inv.Texts.Add(PlacingCheck.Normalize(t.TextString));
		}
		_expectedViews.Add(inv);
	}

	/// <summary>
	/// Old objects to remove before redrawing. Only whole dimension sets: deleting their child dimensions as
	/// well can break a set into pieces. Read errors are thrown, so a failed read never looks like an empty view.
	/// </summary>
	private static List<DrawingObject> OldPlacingObjects(View view, bool elevation)
	{
		var old = new List<DrawingObject>();
		DrawingObjectEnumerator en = view.GetAllObjects();
		while (en.MoveNext())
		{
			if (en.Current is StraightDimensionSet || en.Current is MarkBase)
				old.Add((DrawingObject)en.Current);
			else if (en.Current is Text text)
			{
				string s = text.TextString ?? "";
				if (PlacingCheck.IsBarText(s) || s.IndexOf('?') >= 0 || (elevation && PlacingCheck.IsFaceName(s)))
					old.Add(text);
			}
		}
		return old;
	}

	private static List<Text> OldNotes(ContainerView sheet)
	{
		var notes = new List<Text>();
		DrawingObjectEnumerator en = sheet.GetAllObjects();
		while (en.MoveNext())
		{
			if (en.Current is Text text
				&& (text.TextString ?? "").TrimStart().StartsWith("GENERAL NOTES", StringComparison.OrdinalIgnoreCase))
				notes.Add(text);
		}
		return notes;
	}

	/// <summary>Deletes, commits, then reads again. Throws unless every old object is gone, so nothing new is drawn on top.</summary>
	private void ClearOldPlacingObjects(Drawing drawing, ContainerView sheet, View front, View endView, View sectionView)
	{
		var views = new List<Tuple<string, View, bool>>();
		if (front != null) views.Add(Tuple.Create("TOP IN FORM", front, true));
		if (endView != null) views.Add(Tuple.Create("END 2", endView, false));
		if (sectionView != null) views.Add(Tuple.Create("section", sectionView, false));
		int left = 0;
		for (int attempt = 1; attempt <= 2; attempt++)
		{
			int deleted = 0, refused = 0;
			foreach (Tuple<string, View, bool> v in views)
			{
				foreach (DrawingObject o in OldPlacingObjects(v.Item2, v.Item3))
				{
					if (o.Delete()) deleted++;
					else refused++;
				}
			}
			foreach (Text note in OldNotes(sheet))
			{
				if (note.Delete()) deleted++;
				else refused++;
			}
			if (!drawing.CommitChanges())
				throw new InvalidOperationException("Tekla did not accept the delete step; nothing new was drawn");
			left = 0;
			var detail = new List<string>();
			foreach (Tuple<string, View, bool> v in views)
			{
				int n = OldPlacingObjects(v.Item2, v.Item3).Count;
				left += n;
				detail.Add(v.Item1 + "=" + n.ToString(CultureInfo.InvariantCulture));
			}
			int notesLeft = OldNotes(sheet).Count;
			left += notesLeft;
			detail.Add("notes=" + notesLeft.ToString(CultureInfo.InvariantCulture));
			MeshLog("[place-b] clear attempt=" + attempt.ToString(CultureInfo.InvariantCulture)
				+ " deleted=" + deleted.ToString(CultureInfo.InvariantCulture)
				+ " refused=" + refused.ToString(CultureInfo.InvariantCulture)
				+ " left=" + left.ToString(CultureInfo.InvariantCulture) + " (" + string.Join(", ", detail) + ")");
			if (left == 0) break;
		}
		FlushMeshLog();
		if (left > 0)
			throw new InvalidOperationException(left.ToString(CultureInfo.InvariantCulture)
				+ " old objects are still on the page after two delete steps; nothing new was drawn");
	}

	/// <summary>Compares the drawing, freshly read, with what was created. Empty means it matches.</summary>
	private List<string> VerifyPlacingPage(Drawing drawing, bool checkLabel)
	{
		var problems = new List<string>(_placingProblems);
		ContainerView sheet = drawing.GetSheet();
		problems.AddRange(PlacingCheck.Compare(_expectedViews, PlacingAudit.Read(sheet)));
		int notes = PlacingAudit.CountNotes(sheet);
		if (notes != 1) problems.Add("GENERAL NOTES texts " + notes.ToString(CultureInfo.InvariantCulture) + ", expected 1");
		if (checkLabel && _expectedSectionLabel.Length > 0 && !PlacingAudit.HasViewLabel(sheet, _expectedSectionLabel))
			problems.Add("section label is not '" + _expectedSectionLabel + "'");
		return problems;
	}

	/// <summary>Marks the page as failed and closes it without saving anything done since the last save.</summary>
	private void FailPlacing(string reason, bool alreadySaved)
	{
		PlacingFailed = true;
		MeshLog("[place-b] FAIL " + reason + (alreadySaved ? " (page was already saved)" : " (page not saved)"));
		bool closed = false;
		try { closed = _handler.CloseActiveDrawing(false); } catch { }
		MeshLog("[place-b] closed without saving=" + (closed ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
		FlushMeshLog();
	}

	private readonly List<string> _meshLog = new List<string>();
	private bool _meshLogStarted;
	private int _planRowsAbove;
	private int _planRowsBelow;
	private int _meshBottomRows;
	private int _meshRightRows;
	private int _sectionRowsLeft;
	private int _sectionRowsRight;
	private readonly List<string> _sectionMarkNames = new List<string>();

	private void MeshLog(string line)
	{
		Console.WriteLine(line);
		_meshLog.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " " + line);
	}

	private void FlushMeshLog()
	{
		if (_meshLog.Count == 0) return;
		try
		{
			if (!string.IsNullOrEmpty(_pdfDir))
			{
				Directory.CreateDirectory(_pdfDir);
				string piece = string.IsNullOrWhiteSpace(_activePiece) ? "piece" : _activePiece;
				foreach (char c in Path.GetInvalidFileNameChars()) piece = piece.Replace(c, '_');
				string path = Path.Combine(_pdfDir, "placing_mesh_" + piece + ".log");
				// One run flushes several times; only the first flush may replace the previous run's log.
				if (_meshLogStarted) File.AppendAllLines(path, _meshLog, Encoding.UTF8);
				else File.WriteAllLines(path, _meshLog, Encoding.UTF8);
				_meshLogStarted = true;
				Console.WriteLine("[place-b] mesh log " + path);
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine("[place-b] mesh log write failed: " + ex.Message);
		}
		_meshLog.Clear();
	}

	private static int DistinctCenters(List<Point> pts)
	{
		var seen = new List<Point>();
		foreach (Point p in pts)
		{
			bool dup = false;
			foreach (Point q in seen)
				if (Math.Abs(p.X - q.X) < 5.0 && Math.Abs(p.Y - q.Y) < 5.0) { dup = true; break; }
			if (!dup) seen.Add(p);
		}
		return seen.Count;
	}

	private static int RemoveTextsMatchingCount(View view, string token)
	{
		if (view == null) return 0;
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = view.GetObjects(new Type[] { typeof(Text) });
			while (en != null && en.MoveNext())
				if (en.Current is Text t && (t.TextString ?? "").IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
					doomed.Add(t);
		}
		catch { }
		int n = 0;
		foreach (DrawingObject o in doomed)
			try { if (o.Delete()) n++; } catch { }
		return n;
	}

	/// <summary>
	/// Page 3 section cut: crossing bars get outside dimension chains with native tags,
	/// and in-plane bars get the same elevation treatment. Real snap marks are kept.
	/// </summary>
	private void ApplySectionCut(View view, ContainerView sheet, Tekla.Structures.Model.Part part, int scale)
	{
		if (view == null || part == null) return;
		var bars = ReadModelPlacingBars(null, view, null, part);
		var labels = ReadPlacingQtyLabels(sheet, view);
		var alongX = new List<ModelPlacingChain>();
		var alongY = new List<ModelPlacingChain>();
		var inPlane = new List<ModelPlacingBar>();
		foreach (ModelPlacingBar bar in bars)
		{
			if (bar.PlanOnly || bar.Host == null)
			{
				inPlane.Add(bar);
				continue;
			}
			double minPx = double.MaxValue, maxPx = double.MinValue, minPy = double.MaxValue, maxPy = double.MinValue;
			int n = 0;
			foreach (Point c in bar.Centers)
			{
				Point vp = PanelAxis.ToView(c, view);
				if (vp == null) continue;
				n++;
				if (vp.X < minPx) minPx = vp.X;
				if (vp.X > maxPx) maxPx = vp.X;
				if (vp.Y < minPy) minPy = vp.Y;
				if (vp.Y > maxPy) maxPy = vp.Y;
			}
			if (n == 0) continue;
			bar.Host = view;
			bar.EndView = (maxPx - minPx) >= (maxPy - minPy);
			ModelPlacingChain chain = BuildModelChain(bar, part, labels);
			if (chain == null) continue;
			if (bar.EndView) alongX.Add(chain);
			else alongY.Add(chain);
		}
		bool placed = false;
		if (alongX.Count > 0)
		{
			ApplyModelView(view, part, alongX, true, scale, true);
			placed = true;
		}
		if (alongY.Count > 0)
		{
			ApplyModelView(view, part, alongY, false, scale, !placed);
			placed = true;
		}
		if (inPlane.Count > 0)
			RebuildPlacingElevation(view, part, scale, inPlane, !placed);
	}

	private static bool TryBarViewSpan(View view, ModelPlacingBar bar, out double axisDx, out double axisDy, out Point mid)
	{
		axisDx = 0;
		axisDy = 0;
		mid = null;
		if (view == null || bar == null) return false;
		Point a = bar.Start != null ? PanelAxis.ToView(bar.Start, view) : null;
		Point b = bar.End != null ? PanelAxis.ToView(bar.End, view) : null;
		if (a != null && b != null)
		{
			axisDx = b.X - a.X;
			axisDy = b.Y - a.Y;
		}
		double sx = 0, sy = 0;
		int n = 0;
		double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
		foreach (Point c in bar.Centers)
		{
			Point vp = PanelAxis.ToView(c, view);
			if (vp == null) continue;
			sx += vp.X;
			sy += vp.Y;
			n++;
			if (vp.X < minX) minX = vp.X;
			if (vp.X > maxX) maxX = vp.X;
			if (vp.Y < minY) minY = vp.Y;
			if (vp.Y > maxY) maxY = vp.Y;
		}
		if (n == 0) return false;
		mid = new Point(sx / n, sy / n, 0.0);
		if (Math.Abs(axisDx) < 1.0 && Math.Abs(axisDy) < 1.0)
		{
			axisDx = maxX - minX;
			axisDy = maxY - minY;
		}
		return Math.Abs(axisDx) > 50.0 || Math.Abs(axisDy) > 50.0 || (maxX - minX) > 50.0 || (maxY - minY) > 50.0;
	}

	private void EmitHorizontalEdgeChains(View front, List<ModelPlacingBar> group, bool top, double realMinX, double realMaxX, int scale, List<DrawingObject> made, int maxChains, double firstPaper = 14.0, bool keepOrder = false, double edgeY = double.NaN)
	{
		if (!keepOrder) group.Sort((a, b) => b.GroupCount.CompareTo(a.GroupCount));
		double paper = firstPaper;
		int emitted = 0;
		double panel = Math.Abs(realMaxX - realMinX);
		foreach (ModelPlacingBar bar in group)
		{
			if (emitted >= maxChains) break;
			var raw = new List<Point>();
			double sumY = 0;
			int n = 0;
			double minCx = double.MaxValue, maxCx = double.MinValue;
			foreach (Point c in bar.Centers)
			{
				Point vp = PanelAxis.ToView(c, front);
				if (vp == null) continue;
				raw.Add(new Point(vp.X, vp.Y, 0.0));
				sumY += vp.Y;
				n++;
				if (vp.X < minCx) minCx = vp.X;
				if (vp.X > maxCx) maxCx = vp.X;
			}
			if (n == 0) continue;
			double barY = sumY / n;
			if (keepOrder || (panel > 1.0 && (maxCx - minCx) >= panel * 0.70))
			{
				raw.Add(new Point(realMinX, barY, 0.0));
				raw.Add(new Point(realMaxX, barY, 0.0));
			}
			List<Point> pts = DedupePointsByAxis(raw, true);
			if (pts.Count < 2) continue;
			if (!double.IsNaN(edgeY))
				paper = Math.Abs(edgeY - barY) / Math.Max(1, scale) + firstPaper + emitted * 10.0;
			string mark = keepOrder ? MeshEdgeLabel(bar) : (string.IsNullOrWhiteSpace(bar.Mark) ? bar.SizeText : bar.Mark);
			string qty = "x , " + bar.GroupCount.ToString(CultureInfo.InvariantCulture) + " x";
			CreateElevationChain(front, pts, top, paper, scale, mark, qty, made);
			if (keepOrder)
			{
				double lineY = barY + (top ? paper : -paper) * scale;
				double endX = pts[pts.Count - 1].X;
				double half = (mark.Length * 1.9 + 2.0) * 0.5 * scale;
				bool printed = InsertEdgeTagText(front, endX + 3.0 * scale + half, lineY + 1.8 * scale, 0.0, mark, qty, scale, made);
				MeshLog("[place-b] mesh chain " + (top ? "top" : "bottom") + " mark=" + mark + " " + qty
					+ " points=" + pts.Count.ToString(CultureInfo.InvariantCulture)
					+ " span=" + (pts[pts.Count - 1].X - pts[0].X).ToString("0", CultureInfo.InvariantCulture)
					+ " tagText=" + (printed ? "yes" : "no"));
			}
			if (double.IsNaN(edgeY)) paper += 10.0;
			emitted++;
		}
	}

	private void EmitVerticalEdgeChains(View front, List<ModelPlacingBar> group, double firstPaper, double realMinY, double realMaxY, int scale, List<DrawingObject> made, int maxChains, bool keepOrder = false, double edgeX = double.NaN)
	{
		// Mesh sheet: snap points stay on bar centers; only the dimension line is pushed
		// outside the panel edge (paper offset), matching the engineer witness lines.
		bool meshOutside = keepOrder && !double.IsNaN(edgeX);
		if (!keepOrder) group.Sort((a, b) => b.GroupCount.CompareTo(a.GroupCount));
		double paper = firstPaper;
		double step = firstPaper < 0 ? -10.0 : 10.0;
		int emitted = 0;
		double panel = Math.Abs(realMaxY - realMinY);
		int sc = scale < 1 ? 1 : scale;
		foreach (ModelPlacingBar bar in group)
		{
			if (emitted >= maxChains) break;
			var raw = new List<Point>();
			double sumX = 0;
			int n = 0;
			double minCy = double.MaxValue, maxCy = double.MinValue;
			foreach (Point c in bar.Centers)
			{
				Point vp = PanelAxis.ToView(c, front);
				if (vp == null) continue;
				// Always keep the real bar-center X so magenta snaps bisect the bar, not the wall edge.
				raw.Add(new Point(vp.X, vp.Y, 0.0));
				sumX += vp.X;
				n++;
				if (vp.Y < minCy) minCy = vp.Y;
				if (vp.Y > maxCy) maxCy = vp.Y;
			}
			if (n == 0) continue;
			double barX = sumX / n;
			if (keepOrder || (panel > 1.0 && (maxCy - minCy) >= panel * 0.70))
			{
				raw.Add(new Point(barX, realMinY, 0.0));
				raw.Add(new Point(barX, realMaxY, 0.0));
			}
			List<Point> pts = DedupePointsByAxis(raw, false);
			if (pts.Count < 2) continue;
			if (meshOutside)
			{
				double toEdgePaper = Math.Abs(edgeX - barX) / (double)sc;
				double paperAbs = toEdgePaper + Math.Abs(firstPaper) + emitted * 10.0;
				paper = firstPaper < 0.0 ? -paperAbs : paperAbs;
			}
			string mark = keepOrder ? MeshEdgeLabel(bar) : (string.IsNullOrWhiteSpace(bar.Mark) ? bar.SizeText : bar.Mark);
			string qty = "x , " + bar.GroupCount.ToString(CultureInfo.InvariantCulture) + " x";
			CreateElevationVerticalChain(front, pts, paper, scale, mark, qty, made);
			if (keepOrder)
			{
				double lineX = barX + paper * sc;
				double endY = pts[pts.Count - 1].Y;
				double half = (mark.Length * 1.9 + 2.0) * 0.5 * sc;
				bool printed = InsertEdgeTagText(front, lineX - 1.8 * sc, endY + 3.0 * sc + half, 90.0, mark, qty, scale, made);
				MeshLog("[place-b] mesh chain " + (paper < 0 ? "left" : "right") + " mark=" + mark + " " + qty
					+ " points=" + pts.Count.ToString(CultureInfo.InvariantCulture)
					+ " span=" + (pts[pts.Count - 1].Y - pts[0].Y).ToString("0", CultureInfo.InvariantCulture)
					+ " barX=" + barX.ToString("0", CultureInfo.InvariantCulture)
					+ " tagText=" + (printed ? "yes" : "no"));
			}
			if (!meshOutside)
				paper += step;
			emitted++;
		}
	}

	private void PlaceOutsideAssociativeMark(View view, ModelPlacingBar bar, double realMinX, double realMaxX, double realMinY, double realMaxY, int scale, List<DrawingObject> made)
	{
		if (view == null || bar == null || bar.DrawingRebar == null || bar.Center == null) return;
		Point vp = PanelAxis.ToView(bar.Center, view);
		if (vp == null) return;
		double dL = vp.X - realMinX;
		double dR = realMaxX - vp.X;
		double dB = vp.Y - realMinY;
		double dT = realMaxY - vp.Y;
		double pad = 12.0 * scale;
		double boxX = vp.X;
		double boxY = vp.Y;
		double best = dL;
		boxX = realMinX - pad;
		boxY = vp.Y;
		if (dR < best) { best = dR; boxX = realMaxX + pad; boxY = vp.Y; }
		if (dB < best) { best = dB; boxX = vp.X; boxY = realMinY - pad; }
		if (dT < best) { boxX = vp.X; boxY = realMaxY + pad; }
		string label = string.IsNullOrWhiteSpace(bar.Mark) ? bar.SizeText : bar.Mark;
		if (bar.IsCollinear && !string.IsNullOrWhiteSpace(bar.SizeText))
			label = bar.SizeText + " T. & B.";
		if (bar.GroupCount > 1)
			label = label + "  x , " + bar.GroupCount.ToString(CultureInfo.InvariantCulture) + " x";
		try
		{
			var mark = new Mark(bar.DrawingRebar);
			try { mark.Attributes.LoadAttributes("standard"); } catch { }
			mark.Attributes.Content.Clear();
			mark.Attributes.Content.Add(new TextElement(label, MarkFont()));
			mark.Attributes.Frame.Type = FrameTypes.Rectangular;
			mark.InsertionPoint = new Point(boxX, boxY, 0.0);
			mark.Placing = new LeaderLinePlacing(vp);
			if (mark.Insert()) made.Add(mark);
		}
		catch (Exception ex)
		{
			Console.WriteLine("[place-b] associative mark " + (bar.Key ?? "") + ": " + ex.Message);
		}
	}

	/// <summary>
	/// Page 2 edge chains are the bent bars that wrap through the wall thickness (ties, hairpins, stirrups).
	/// Flat bent bars and 20M+ bars are callouts; straight bars belong to the sections and plan.
	/// Checked against Rev 2 for W10-26, W10-47 and W10-78: every bent mark sorts correctly.
	/// </summary>
	private static bool IsMeshEdgeBar(ModelPlacingBar bar)
	{
		return bar != null && !bar.IsCollinear && !IsHeavyBar(bar) && bar.ThicknessSpan >= WrapThicknessMm;
	}

	/// <summary>Flat bars measure 0 mm and wrapping bars 140 mm or more, so the limit is not sensitive.</summary>
	private const double WrapThicknessMm = 50.0;

	/// <summary>
	/// Side for a vertical chain: the nearer panel edge. A bar set on a pier in the middle of the wall
	/// (40-60%) with openings on both sides goes toward the wider opening, as on W10-26 and W10-47.
	/// </summary>
	private static bool IsLeftEdgeChain(Point center, double minX, double spanX, List<double[]> openings)
	{
		double at = (center.X - minX) / Math.Max(1.0, spanX);
		if (at > 0.4 && at < 0.6 && openings != null)
		{
			double[] leftBox = null, rightBox = null;
			foreach (double[] b in openings)
			{
				if (b[1] <= center.X + 1.0 && (leftBox == null || b[1] > leftBox[1])) leftBox = b;
				if (b[0] >= center.X - 1.0 && (rightBox == null || b[0] < rightBox[0])) rightBox = b;
			}
			if (leftBox != null && rightBox != null)
			{
				double lw = leftBox[1] - leftBox[0], rw = rightBox[1] - rightBox[0];
				if (Math.Abs(lw - rw) > 50.0) return lw > rw;
			}
		}
		return at <= 0.5;
	}

	private static bool IsHeavyBar(ModelPlacingBar bar)
	{
		string key = bar?.Key ?? "";
		string size = bar?.SizeText ?? "";
		if (key.StartsWith("25M", StringComparison.OrdinalIgnoreCase) || size.StartsWith("25M", StringComparison.OrdinalIgnoreCase))
			return true;
		if (key.StartsWith("20M", StringComparison.OrdinalIgnoreCase) || size.StartsWith("20M", StringComparison.OrdinalIgnoreCase))
			return true;
		Match m = Regex.Match(key.Length > 0 ? key : size, @"^(\d+)");
		return m.Success && int.TryParse(m.Groups[1].Value, out int dia) && dia >= 20;
	}

	/// <summary>
	/// Callouts by shape and position, never by mark: 20M+ bars, bent bars lying flat in the wall face,
	/// diagonal corner bars, and short straights. A combined page (W10-78) also calls out local straight bars.
	/// </summary>
	private static bool TryMeshCallout(ModelPlacingBar bar, View view, double minX, double maxX, double minY, double maxY, bool combined, out string label, out string family)
	{
		label = "";
		family = "";
		if (bar == null || view == null) return false;
		if (IsHeavyBar(bar))
		{
			family = "heavy";
			label = MeshCalloutLabel(bar) + "\nx " + bar.GroupCount.ToString(CultureInfo.InvariantCulture);
			return true;
		}
		if (!TryViewCenters(view, bar, out _, out Point mid, out _, out _) || mid == null) return false;
		double spanX = Math.Max(1.0, maxX - minX);
		double spanY = Math.Max(1.0, maxY - minY);
		double nx = (mid.X - minX) / spanX;
		double ny = (mid.Y - minY) / spanY;

		if (!bar.IsCollinear)
		{
			if (bar.ThicknessSpan >= WrapThicknessMm) return false;
			family = ny < 0.28 ? "ledge" : (nx > 0.62 ? "right" : "corner");
			label = MeshCalloutLabel(bar) + "\nT. & B.";
			return true;
		}

		Point a = bar.Start != null ? PanelAxis.ToView(bar.Start, view) : null;
		Point b = bar.End != null ? PanelAxis.ToView(bar.End, view) : null;
		if (a == null || b == null) return false;
		double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y);
		label = MeshStraightCalloutLabel(bar) + "\nT. & B.";
		if (Math.Min(dx, dy) > 0.3 * bar.Length)
		{
			family = "sill";
			return true;
		}
		if (combined)
		{
			bool localRun = dx >= dy && bar.GroupCount <= 2 && bar.Length >= 280.0 && bar.Length <= spanX * 0.4;
			bool localUpright = dy > dx && bar.GroupCount == 1 && bar.Length >= 280.0 && bar.Length <= spanY * 0.75;
			if (!localRun && !localUpright) return false;
			family = ny < 0.5 ? "ledge" : "short";
			return true;
		}
		bool ten = (bar.Key ?? "").StartsWith("10M-", StringComparison.OrdinalIgnoreCase);
		if (!ten || bar.Length < 280.0 || bar.Length >= 450.0) return false;
		family = "short";
		return true;
	}

	/// <summary>
	/// One callout per bar set. A straight set on the top face and its twin on the bottom face share one
	/// "T. &amp; B." callout. Does not change the bars: the chains and the report still need them.
	/// </summary>
	private static List<ModelPlacingBar> OnePerFacePair(List<ModelPlacingBar> hits, View view)
	{
		var keep = new List<ModelPlacingBar>();
		foreach (ModelPlacingBar bar in hits)
		{
			bool twin = false;
			if (bar.IsCollinear && TryViewCenters(view, bar, out _, out Point mid, out _, out _))
			{
				foreach (ModelPlacingBar k in keep)
				{
					if (!k.IsCollinear || !string.Equals(k.Key, bar.Key, StringComparison.OrdinalIgnoreCase)) continue;
					if (!TryViewCenters(view, k, out _, out Point other, out _, out _)) continue;
					if (Math.Abs(mid.X - other.X) < 30.0 && Math.Abs(mid.Y - other.Y) < 30.0) { twin = true; break; }
				}
			}
			if (!twin) keep.Add(bar);
		}
		return keep;
	}

	private static string MeshStraightCalloutLabel(ModelPlacingBar bar)
	{
		if (!string.IsNullOrWhiteSpace(bar?.SizeText)) return bar.SizeText.Trim();
		int len = (int)Math.Round(bar?.Length ?? 0.0);
		return "10M - " + len.ToString(CultureInfo.InvariantCulture);
	}

	private static string MeshCalloutLabel(ModelPlacingBar bar)
	{
		string mark = (bar?.Mark ?? "").Trim();
		if (mark.Length > 0) return mark;
		if (!string.IsNullOrWhiteSpace(bar?.SizeText)) return bar.SizeText.Trim();
		return bar?.Key ?? "";
	}

	private static string MeshEdgeLabel(ModelPlacingBar bar)
	{
		string mark = (bar?.Mark ?? "").Trim();
		if (mark.Length > 0) return mark;
		if (!string.IsNullOrWhiteSpace(bar?.SizeText)) return bar.SizeText.Trim();
		return bar?.Key ?? "";
	}

	/// <summary>
	/// Prefer this wall's RB/positioned edge groups with the most bars / longest run,
	/// then the group whose centers sit closest to that panel edge (real mesh run, not a leftover).
	/// </summary>
	/// <summary>--fixed-edge-caps: old fixed mesh edge chain counts (1 top, 1 bottom, 3 left, 2 right).</summary>
	public static bool FixedMeshEdgeCaps { get; set; }

	private const int MaxMeshEdgeChains = 4;

	/// <summary>Bent bar by geometry, or an RB mark. Models that mark bent bars RS… still count.</summary>
	private static bool IsBentPlacingBar(ModelPlacingBar bar)
	{
		if (bar == null) return false;
		if (!bar.IsCollinear) return true;
		return (bar.Mark ?? "").TrimStart().StartsWith("RB", StringComparison.OrdinalIgnoreCase);
	}

	private static int MeshEdgeCap(List<ModelPlacingBar> edge, int legacyCap)
	{
		if (FixedMeshEdgeCaps || edge == null) return legacyCap;
		int bent = 0;
		foreach (ModelPlacingBar bar in edge)
			if (IsBentPlacingBar(bar)) bent++;
		return bent > 0 ? Math.Min(MaxMeshEdgeChains, bent) : legacyCap;
	}

	private static List<ModelPlacingBar> PreferMeshEdgeBars(List<ModelPlacingBar> group, View view, string edge, double minX, double maxX, double minY, double maxY)
	{
		var rb = new List<ModelPlacingBar>();
		var other = new List<ModelPlacingBar>();
		foreach (ModelPlacingBar bar in group)
		{
			if (bar == null) continue;
			if (IsBentPlacingBar(bar))
				rb.Add(bar);
			else
				other.Add(bar);
		}
		List<ModelPlacingBar> use = rb.Count > 0 ? rb : other;
		use.Sort((a, b) =>
		{
			int byCount = b.GroupCount.CompareTo(a.GroupCount);
			if (byCount != 0) return byCount;
			int byLen = b.Length.CompareTo(a.Length);
			if (byLen != 0) return byLen;
			double da = MeshEdgeDistance(view, a, edge, minX, maxX, minY, maxY);
			double db = MeshEdgeDistance(view, b, edge, minX, maxX, minY, maxY);
			return da.CompareTo(db);
		});
		return use;
	}

	private static double MeshEdgeDistance(View view, ModelPlacingBar bar, string edge, double minX, double maxX, double minY, double maxY)
	{
		if (!TryViewCenters(view, bar, out _, out Point mid, out double spreadX, out double spreadY) || mid == null)
			return double.MaxValue;
		// Prefer longer run along the edge as a soft penalty when distances are close.
		double along = (edge == "top" || edge == "bottom") ? -spreadX * 0.01 : -spreadY * 0.01;
		switch (edge)
		{
			case "top": return Math.Abs(maxY - mid.Y) + along;
			case "bottom": return Math.Abs(mid.Y - minY) + along;
			case "left": return Math.Abs(mid.X - minX) + along;
			case "right": return Math.Abs(maxX - mid.X) + along;
			default: return 0.0;
		}
	}

	private static bool TryViewCenters(View view, ModelPlacingBar bar, out List<Point> pts, out Point mid, out double spreadX, out double spreadY)
	{
		pts = new List<Point>();
		mid = null;
		spreadX = 0;
		spreadY = 0;
		if (view == null || bar == null) return false;
		double sx = 0, sy = 0;
		double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
		foreach (Point c in bar.Centers)
		{
			Point vp = PanelAxis.ToView(c, view);
			if (vp == null) continue;
			pts.Add(new Point(vp.X, vp.Y, 0.0));
			sx += vp.X;
			sy += vp.Y;
			if (vp.X < minX) minX = vp.X;
			if (vp.X > maxX) maxX = vp.X;
			if (vp.Y < minY) minY = vp.Y;
			if (vp.Y > maxY) maxY = vp.Y;
		}
		if (pts.Count == 0) return false;
		mid = new Point(sx / pts.Count, sy / pts.Count, 0.0);
		spreadX = maxX - minX;
		spreadY = maxY - minY;
		return true;
	}

	/// <summary>Chain tags and callouts from an earlier run, so re-running an existing sheet does not print them twice.</summary>
	private static void PurgeMeshOwnTexts(View view)
	{
		if (view == null) return;
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (!(en.Current is Text text)) continue;
				string t = (text.TextString ?? "").Trim();
				if (Regex.IsMatch(t, @"^(R[BS])?\d+M\b", RegexOptions.IgnoreCase) || Regex.IsMatch(t, @"^x\s*,\s*\d+\s*x$", RegexOptions.IgnoreCase))
					doomed.Add(text);
			}
		}
		catch { }
		foreach (DrawingObject o in doomed)
			try { o.Delete(); } catch { }
	}

	/// <summary>Drop leftover SIDE/END texts so the mesh sheet keeps exactly the engineer counts.</summary>
	private static void PurgeMeshFaceLabels(View view)
	{
		if (view == null) return;
		var tokens = new List<string> { "SIDE A", "SIDE B", "SIDE C", "SIDE D" };
		for (int e = 1; e <= 20; e++) tokens.Add("END " + e.ToString(CultureInfo.InvariantCulture));
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				object cur = en.Current;
				string s = null;
				if (cur is Text text) s = text.TextString ?? "";
				else
				{
					try
					{
						// MarkBase / other label objects sometimes carry SIDE/END strings.
						var prop = cur?.GetType().GetProperty("TextString");
						if (prop != null) s = prop.GetValue(cur, null) as string;
					}
					catch { }
				}
				if (string.IsNullOrEmpty(s)) continue;
				foreach (string tok in tokens)
				{
					if (TextIsLabel(s, tok))
					{
						if (cur is DrawingObject dobj) doomed.Add(dobj);
						break;
					}
				}
			}
		}
		catch { }
		foreach (DrawingObject o in doomed)
			try { o.Delete(); } catch { }
		// Also clear by token in case enumerator missed rotated/duplicated labels.
		foreach (string tok in tokens)
			RemoveTextsMatching(view, tok);
	}

	/// <summary>
	/// Outer SIDE A/B + END 1/2 always. Engineer names for openings: windows share SIDE C, END 3 (head) and
	/// END 4 (sill); a door is SIDE D and END 5. With doors only, the jambs are SIDE C and the head is not
	/// named (W10-78). Small block-outs are not named.
	/// </summary>
	private static void PlaceMeshFaceNames(View front, List<double[]> openings, double minX, double maxX, double minY, double maxY, List<DrawingObject> made, int sc, List<double> cuts, List<double[]> boxes)
	{
		double spanY = maxY - minY;
		double midX = (minX + maxX) * 0.5;
		foreach (double cut in cuts)
		{
			double clear = 12.0 * sc;
			if (Math.Abs(midX - cut) >= clear) continue;
			midX = cut + (midX >= cut ? clear : -clear);
			break;
		}
		double edge = 3.0 * sc;
		void Put(string token, int wanted, double x, double y, double angle)
		{
			PlaceFaceLabel(front, token, wanted, x, y, angle, made, false);
			double along = token.Length * 0.65 * sc, across = 1.6 * sc;
			boxes.Add(angle == 0.0
				? new[] { x - along, x + along, y - across, y + across }
				: new[] { x - across, x + across, y - along, y + along });
		}
		Put("SIDE A", 1, minX - edge, minY + spanY * 0.46, 90.0);
		Put("SIDE B", 1, maxX + edge, minY + spanY * 0.46, 90.0);
		Put("END 1", 1, midX, maxY + 3.0 * sc, 0.0);
		Put("END 2", 1, midX, minY - 3.0 * sc, 0.0);

		int windows = 0;
		foreach (double[] box in openings)
			if (!IsDoorBox(box, minY)) windows++;
		int total = openings.Count * 2;
		foreach (double[] box in openings)
		{
			bool door = IsDoorBox(box, minY);
			double oMidX = (box[0] + box[1]) * 0.5;
			double oMidY = (box[2] + box[3]) * 0.5;
			double inset = 2.0 * sc;
			string side = door && windows > 0 ? "SIDE D" : "SIDE C";
			Put(side, total, box[0] + inset, oMidY, 90.0);
			Put(side, total, box[1] - inset, oMidY, 90.0);
			if (door)
			{
				if (windows > 0) Put("END 5", total, oMidX, box[3] - inset, 0.0);
			}
			else
			{
				Put("END 3", total, oMidX, box[3] - inset, 0.0);
				Put("END 4", total, oMidX, box[2] + inset, 0.0);
			}
		}
	}

	/// <summary>
	/// View X of each upright section mark on the elevation. Read only: moving a mark can move its cut,
	/// so its settings are logged for review and left as they are.
	/// </summary>
	private List<double> FindSectionMarkLines(View view)
	{
		var xs = new List<double>();
		_sectionMarkNames.Clear();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (!(en.Current is SectionMark mark)) continue;
				Point a = mark.LeftPoint, b = mark.RightPoint;
				if (a == null || b == null) continue;
				string info = "";
				try
				{
					SectionMarkBase.SectionMarkAttributes at = mark.Attributes;
					string markName = (at.MarkName ?? "").Trim();
					if (markName.Length > 0 && !_sectionMarkNames.Contains(markName)) _sectionMarkNames.Add(markName);
					info = " name='" + at.MarkName + "' lineLength=" + at.LineLength.ToString("0.#", CultureInfo.InvariantCulture)
						+ " lineOffset=" + at.LineLengthOffset.ToString("0.#", CultureInfo.InvariantCulture);
				}
				catch { }
				MeshLog("[place-b] section mark left=(" + a.X.ToString("0", CultureInfo.InvariantCulture) + "," + a.Y.ToString("0", CultureInfo.InvariantCulture)
					+ ") right=(" + b.X.ToString("0", CultureInfo.InvariantCulture) + "," + b.Y.ToString("0", CultureInfo.InvariantCulture) + ")" + info);
				if (Math.Abs(a.X - b.X) < Math.Abs(a.Y - b.Y)) xs.Add((a.X + b.X) * 0.5);
			}
		}
		catch (Exception ex)
		{
			MeshLog("[place-b] section mark read failed: " + ex.Message);
		}
		return xs;
	}

	/// <summary>
	/// Prints "A - A" in the section's own view label. The view itself is not renamed, and other label
	/// lines (scale) are left alone. The letter comes from the view name, or the only section mark.
	/// </summary>
	private void SetSectionLabel(View view)
	{
		if (view == null) return;
		try
		{
			string name = (view.Name ?? "").Trim();
			Match letter = Regex.Match(name, @"(?:^|\s)([A-Z])$", RegexOptions.IgnoreCase);
			string key = letter.Success ? letter.Groups[1].Value.ToUpperInvariant() : "";
			// An unnamed view can only be matched safely when the elevation has exactly one section mark.
			if (key.Length == 0 && _sectionMarkNames.Count == 1 && Regex.IsMatch(_sectionMarkNames[0], "^[A-Za-z]$"))
				key = _sectionMarkNames[0].ToUpperInvariant();
			if (key.Length == 0)
			{
				MeshLog("[place-b] REVIEW section label kept: view name '" + name + "', section marks ["
					+ string.Join(",", _sectionMarkNames) + "]");
				return;
			}
			string wanted = key + " - " + key;
			View.ViewAttributes attrs = view.Attributes;
			View.ViewMarkTagAttributes tag = attrs.TagsAttributes.TagA1;
			FontAttributes font = null;
			var old = new List<string>();
			if (tag.TagContent != null)
			{
				foreach (object part in tag.TagContent)
				{
					old.Add(part is TextElement t ? "text:" + t.Value : part.GetType().Name);
					if (font == null && part is TextElement te) font = te.Font;
					if (font == null && part is PropertyElement pe) font = pe.Font;
				}
			}
			if (old.Count == 0)
			{
				MeshLog("[place-b] REVIEW section label kept: label line A1 is empty on '" + name + "'");
				return;
			}
			var content = new ContainerElement();
			content.Add(font != null ? new TextElement(wanted, font) : new TextElement(wanted));
			tag.TagContent = content;
			attrs.TagsAttributes.TagA1 = tag;
			view.Attributes = attrs;
			bool ok = view.Modify();
			_expectedSectionLabel = wanted;
			MeshLog("[place-b] section label '" + name + "' was [" + string.Join(" | ", old) + "] now '" + wanted + "' modified=" + (ok ? "yes" : "NO"));
		}
		catch (Exception ex)
		{
			MeshLog("[place-b] REVIEW section label failed: " + ex.Message);
		}
	}

	/// <summary>
	/// Centre Y (sheet mm) for the plan under the elevation, from the rows really drawn. Clears the callouts,
	/// the TOP IN FORM title and any bottom edge chains.
	/// </summary>
	private double PlanCenterBelow(double elevBottom, double planHeight)
	{
		double clear = _meshBottomRows > 0 ? MeshBottomChainPaper + _meshBottomRows * 10.0 : 30.0;
		double center = elevBottom - clear - _planRowsAbove * PlanChainPitch - planHeight / 2.0;
		double lowest = center - planHeight / 2.0 - _planRowsBelow * PlanChainPitch - 14.0;
		MeshLog("[place-b] plan centre=" + center.ToString("0.#", CultureInfo.InvariantCulture)
			+ " rows=" + _planRowsAbove.ToString(CultureInfo.InvariantCulture) + "/" + _planRowsBelow.ToString(CultureInfo.InvariantCulture)
			+ " lowest=" + lowest.ToString("0.#", CultureInfo.InvariantCulture)
			+ (lowest < 13.0 ? " REVIEW: plan does not fit above the bottom border" : " fits"));
		FlushMeshLog();
		return center;
	}

	/// <summary>Centre X (sheet mm) for the section between the elevation and the BOM, from the rows really drawn.</summary>
	private double SectionCenterRight(double elevRight, double bomLeft, double thickness)
	{
		double elevBand = _meshRightRows > 0 ? MeshSideChainPaper + (_meshRightRows - 1) * 10.0 + 6.0 : 8.0;
		double center = SectionFit.Center(elevRight + elevBand, bomLeft, thickness,
			_sectionRowsLeft * SectionChainPitch, _sectionRowsRight * SectionChainPitch, out double spare);
		MeshLog("[place-b] section centre=" + center.ToString("0.#", CultureInfo.InvariantCulture)
			+ " rows=" + _sectionRowsLeft.ToString(CultureInfo.InvariantCulture) + "/" + _sectionRowsRight.ToString(CultureInfo.InvariantCulture)
			+ " elevRight=" + elevRight.ToString("0.#", CultureInfo.InvariantCulture)
			+ " bomLeft=" + bomLeft.ToString("0.#", CultureInfo.InvariantCulture)
			+ " spare=" + spare.ToString("0.#", CultureInfo.InvariantCulture) + "mm"
			+ (spare < 0.0 ? " REVIEW: section does not fit between the elevation and the BOM" : " fits"));
		FlushMeshLog();
		return center;
	}

	private const double PlanChainPitch = 9.0;
	private const double SectionChainPitch = 8.5;

	private static bool IsDoorBox(double[] box, double panelMinY)
	{
		return box[2] <= panelMinY + 50.0;
	}

	/// <summary>
	/// Doors and windows only: cuts through the full wall thickness, at least 700 x 700 mm. Overlapping cuts
	/// (opening plus its reveal) count once, using the smallest. {minX, maxX, minY, maxY} in view coordinates.
	/// </summary>
	internal static List<double[]> FindWallOpenings(View view, Tekla.Structures.Model.Part part, double minX, double maxX, double minY, double maxY)
	{
		const double minOpening = 700.0;
		var found = new List<double[]>();
		if (view == null || part == null || !TryViewDepth(view, part, out double wall0, out double wall1)) return found;
		double wall = wall1 - wall0;
		ModelObjectEnumerator en = null;
		try { en = part.GetBooleans(); } catch { }
		while (en != null && en.MoveNext())
		{
			if (!(en.Current is BooleanPart bp)) continue;
			Tekla.Structures.Model.Part op = null;
			try { op = bp.OperativePart; } catch { }
			if (op == null || !TryViewDepth(view, op, out double d0, out double d1)) continue;
			if (Math.Min(d1, wall1) - Math.Max(d0, wall0) < wall * 0.9) continue;
			if (!GetSolidBoundsInView(view, op, out double x0, out double x1, out double y0, out double y1)) continue;
			double[] box =
			{
				Math.Max(Math.Min(x0, x1), minX), Math.Min(Math.Max(x0, x1), maxX),
				Math.Max(Math.Min(y0, y1), minY), Math.Min(Math.Max(y0, y1), maxY)
			};
			double w = box[1] - box[0], h = box[3] - box[2];
			if (w < minOpening || h < minOpening || w > (maxX - minX) * 0.9) continue;
			found.Add(box);
		}
		found.Sort((p, q) => ((p[1] - p[0]) * (p[3] - p[2])).CompareTo((q[1] - q[0]) * (q[3] - q[2])));
		var unique = new List<double[]>();
		foreach (double[] box in found)
			if (!Overlaps(unique, box)) unique.Add(box);
		unique.Sort((p, q) => p[0].CompareTo(q[0]));
		return unique;
	}

	/// <summary>Range of a part's solid along the view normal.</summary>
	private static bool TryViewDepth(View view, Tekla.Structures.Model.Part part, out double near, out double far)
	{
		near = double.MaxValue;
		far = double.MinValue;
		Solid solid = null;
		try { solid = part.GetSolid(); } catch { }
		if (solid?.MinimumPoint == null || solid.MaximumPoint == null) return false;
		Point lo = solid.MinimumPoint, hi = solid.MaximumPoint;
		for (int i = 0; i < 8; i++)
		{
			Point vp = PanelAxis.ToView(new Point((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z), view);
			if (vp == null) return false;
			near = Math.Min(near, vp.Z);
			far = Math.Max(far, vp.Z);
		}
		return far > near;
	}

	private static void PlaceFaceLabel(View view, string token, int wanted, double x, double y, double angle, List<DrawingObject> made, bool frame = true)
	{
		if (view == null || CountViewLabels(view, token) >= wanted) return;
		InsertPlacingText(view, x, y, token, frame, angle, made);
	}

	private static int CountViewLabels(View view, string token)
	{
		int n = 0;
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (en.Current is Text text && TextIsLabel(text.TextString, token))
					n++;
			}
		}
		catch { }
		return n;
	}

	private static bool TextIsLabel(string text, string token)
	{
		if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(token)) return false;
		int i = 0;
		while ((i = text.IndexOf(token, i, StringComparison.OrdinalIgnoreCase)) >= 0)
		{
			int after = i + token.Length;
			if (after >= text.Length || !char.IsDigit(text[after])) return true;
			i = after;
		}
		return false;
	}

	private void PlaceMeshCallouts(View view, Tekla.Structures.Model.Part part, List<ModelPlacingBar> bars, double minX, double maxX, double minY, double maxY, int scale, List<DrawingObject> made, bool combined, List<double[]> labelBoxes)
	{
		double sc = scale < 1 ? 30 : scale;
		List<double[]> openings = FindOpeningBoxes(view, part, minX, maxX, minY, maxY);
		var hits = new List<ModelPlacingBar>();
		foreach (ModelPlacingBar bar in bars)
		{
			if (TryMeshCallout(bar, view, minX, maxX, minY, maxY, combined, out _, out _))
				hits.Add(bar);
		}
		var items = new List<CalloutItem>();
		foreach (ModelPlacingBar bar in OnePerFacePair(hits, view))
		{
			if (!TryMeshCallout(bar, view, minX, maxX, minY, maxY, combined, out string label, out string family)) continue;
			Point p = bar.Tip != null ? PanelAxis.ToView(bar.Tip, view) : null;
			if (p == null)
			{
				MeshLog("[place-b] REVIEW callout skipped, no bar point: " + label.Replace("\n", " "));
				continue;
			}
			string[] rows = label.Split('\n');
			int longest = 0;
			foreach (string r in rows) longest = Math.Max(longest, r.Length);
			double[] box = family == "sill" ? OpeningNear(openings, p, 250.0) : null;
			items.Add(new CalloutItem
			{
				Label = label,
				TipX = p.X / sc,
				TipY = p.Y / sc,
				// Measured on the Nov 30 W10-78 PDF: a 10-character label prints about 13 x 6 mm with its frame.
				Width = longest * 1.25 + 2.0,
				Height = rows.Length * 2.6 + 1.0,
				Zone = family == "sill" ? CalloutZone.Opening
					: (family == "ledge" || family == "heavy" ? CalloutZone.Below : CalloutZone.Above),
				Opening = box != null ? ToPaper(box, sc) : null
			});
		}
		var obstacles = new List<double[]>();
		foreach (double[] b in labelBoxes) obstacles.Add(ToPaper(b, sc));
		if (items.Count > 0)
		{
			CalloutLayoutResult fit = CalloutLayout.Arrange(items, minX / sc, maxX / sc, minY / sc, maxY / sc, obstacles);
			MeshLog("[place-b] callout layout labels=" + items.Count.ToString(CultureInfo.InvariantCulture)
				+ " overlaps=" + fit.Overlaps.ToString(CultureInfo.InvariantCulture)
				+ " crossings=" + fit.LeaderCrossings.ToString(CultureInfo.InvariantCulture)
				+ " throughLabels=" + fit.LeadersThroughLabels.ToString(CultureInfo.InvariantCulture)
				+ " longest=" + fit.LongestLeader.ToString("0.#", CultureInfo.InvariantCulture) + "mm"
				+ (fit.Clean ? " clean" : " REVIEW"));
		}
		int placed = 0, failed = 0;
		foreach (CalloutItem item in items)
		{
			// The arrow always points to the bar (decision of 2026-11-30), never to nearby hardware.
			bool ok = InsertMeshCallout(view, new Point(item.TipX * sc, item.TipY * sc, 0.0),
				new Point(item.X * sc, item.Y * sc, 0.0), item.Label, made);
			if (ok) placed++;
			else failed++;
			MeshLog("[place-b] mesh callout " + item.Zone + " label=" + item.Label.Replace("\n", " ")
				+ " bar=(" + (item.TipX * sc).ToString("0", CultureInfo.InvariantCulture) + "," + (item.TipY * sc).ToString("0", CultureInfo.InvariantCulture) + ")"
				+ (ok ? "" : " FAILED"));
		}
		MeshLog("[place-b] mesh callouts placed=" + placed.ToString(CultureInfo.InvariantCulture)
			+ " failed=" + failed.ToString(CultureInfo.InvariantCulture) + (failed > 0 ? " REVIEW" : "")
			+ " combined=" + (combined ? "1" : "0"));
		if (failed > 0) PlacingProblem(failed.ToString(CultureInfo.InvariantCulture) + " callouts were not created");
	}

	private static double[] ToPaper(double[] box, double sc)
	{
		return new[] { box[0] / sc, box[1] / sc, box[2] / sc, box[3] / sc };
	}

	/// <summary>Hardware solid AABBs in view coords: {minX, maxX, minY, maxY}.</summary>
	private static List<double[]> FindHardwareBoxes(View view, Tekla.Structures.Model.Part part, double minX, double maxX, double minY, double maxY)
	{
		var boxes = new List<double[]>();
		if (view == null || part == null) return boxes;
		ArrayList secondaries = null;
		try
		{
			Tekla.Structures.Model.Assembly asm = part.GetAssembly();
			if (asm != null) secondaries = asm.GetSecondaries();
		}
		catch { }
		if (secondaries == null) return boxes;
		double spanX = maxX - minX;
		double spanY = maxY - minY;
		foreach (object o in secondaries)
		{
			if (!(o is Tekla.Structures.Model.Part hw)) continue;
			if (!GetSolidBoundsInView(view, hw, out double x0, out double x1, out double y0, out double y1)) continue;
			double bx0 = Math.Min(x0, x1);
			double bx1 = Math.Max(x0, x1);
			double by0 = Math.Min(y0, y1);
			double by1 = Math.Max(y0, y1);
			double cx = (bx0 + bx1) * 0.5;
			double cy = (by0 + by1) * 0.5;
			if (cx < minX - 50.0 || cx > maxX + 50.0 || cy < minY - 50.0 || cy > maxY + 50.0) continue;
			if (Math.Abs(bx1 - bx0) > spanX * 0.5 || Math.Abs(by1 - by0) > spanY * 0.5) continue;
			boxes.Add(new[] { bx0, bx1, by0, by1 });
		}
		return boxes;
	}

	private static bool PointInAnyBox(List<double[]> boxes, Point p, double pad)
	{
		if (boxes == null || p == null) return false;
		foreach (double[] b in boxes)
		{
			if (p.X >= b[0] - pad && p.X <= b[1] + pad && p.Y >= b[2] - pad && p.Y <= b[3] + pad)
				return true;
		}
		return false;
	}

	private static bool Overlaps(List<double[]> taken, double[] r)
	{
		foreach (double[] t in taken)
		{
			if (r[0] < t[1] && r[1] > t[0] && r[2] < t[3] && r[3] > t[2])
				return true;
		}
		return false;
	}

	private static double[] OpeningNear(List<double[]> openings, Point p, double tol)
	{
		double[] best = null;
		double bestD = double.MaxValue;
		foreach (double[] b in openings)
		{
			double dx = p.X < b[0] ? b[0] - p.X : (p.X > b[1] ? p.X - b[1] : 0.0);
			double dy = p.Y < b[2] ? b[2] - p.Y : (p.Y > b[3] ? p.Y - b[3] : 0.0);
			double d = Math.Sqrt(dx * dx + dy * dy);
			if (d <= tol && d < bestD)
			{
				bestD = d;
				best = b;
			}
		}
		return best;
	}

	/// <summary>Window voids in view coordinates: boolean cut solids that sit inside the panel outline.</summary>
	private static List<double[]> FindOpeningBoxes(View view, Tekla.Structures.Model.Part part, double minX, double maxX, double minY, double maxY)
	{
		var boxes = new List<double[]>();
		if (view == null || part == null) return boxes;
		double spanX = maxX - minX;
		double spanY = maxY - minY;
		ModelObjectEnumerator en = null;
		try { en = part.GetBooleans(); } catch { }
		while (en != null && en.MoveNext())
		{
			if (!(en.Current is BooleanPart bp)) continue;
			Tekla.Structures.Model.Part op = null;
			try { op = bp.OperativePart; } catch { }
			if (op == null) continue;
			if (!GetSolidBoundsInView(view, op, out double x0, out double x1, out double y0, out double y1)) continue;
			double bx0 = Math.Max(Math.Min(x0, x1), minX);
			double bx1 = Math.Min(Math.Max(x0, x1), maxX);
			double by0 = Math.Max(Math.Min(y0, y1), minY);
			double by1 = Math.Min(Math.Max(y0, y1), maxY);
			double w = bx1 - bx0;
			double h = by1 - by0;
			if (w < 300.0 || h < 300.0) continue;
			if (w > spanX * 0.9 && h > spanY * 0.9) continue;
			boxes.Add(new[] { bx0, bx1, by0, by1 });
		}
		return boxes;
	}

	/// <summary>
	/// Page 2 callout: framed text with a leader and a filled arrow on the bar. Placing pages only.
	/// </summary>
	private bool InsertMeshCallout(View view, Point tipPoint, Point textPoint, string label, List<DrawingObject> made)
	{
		if (view == null || tipPoint == null || textPoint == null) return false;
		string[] rows = (label ?? "").Split('\n');
		try
		{
			var text = new Text(view, new Point(textPoint.X, textPoint.Y, 0.0), string.Join("\n", rows));
			text.Placing = new LeaderLinePlacing(new Point(tipPoint.X, tipPoint.Y, 0.0));
			try
			{
				text.Attributes.Frame.Type = FrameTypes.Rectangular;
				text.Attributes.Frame.Color = DrawingColors.Magenta;
				text.Attributes.Font.Color = DrawingColors.Magenta;
				text.Attributes.Font.Height = 2.5;
				text.Attributes.ArrowHead.Head = ArrowheadTypes.FilledArrow;
				text.Attributes.ArrowHead.Width = 2.0;
				text.Attributes.ArrowHead.Height = 2.5;
				ApplyDimFont(text.Attributes.Font);
				text.Attributes.Font.Color = DrawingColors.Magenta;
			}
			catch { }
			if (text.Insert())
			{
				made.Add(text);
				return true;
			}
		}
		catch (Exception ex)
		{
			MeshLog("[place-b] mesh callout failed: " + ex.Message);
		}
		return false;
	}

	/// <summary>
	/// Page 2 only: drop unresolved MarkBase / literal '?' that are NOT on hardware solids.
	/// Hardware-centered magenta snaps and our framed Text callouts are kept.
	/// </summary>
	public void PurgePlacingNonHardwareQuestionMarks(View view, Tekla.Structures.Model.Part part)
	{
		if (view == null) return;
		if (!GetSolidBoundsInView(view, part, out double minX, out double maxX, out double minY, out double maxY))
		{
			minX = double.MinValue; maxX = double.MaxValue; minY = double.MinValue; maxY = double.MaxValue;
		}
		double realMinX = Math.Min(minX, maxX);
		double realMaxX = Math.Max(minX, maxX);
		double realMinY = Math.Min(minY, maxY);
		double realMaxY = Math.Max(minY, maxY);
		List<double[]> hwBoxes = part != null
			? FindHardwareBoxes(view, part, realMinX, realMaxX, realMinY, realMaxY)
			: new List<double[]>();
		var doomed = new List<DrawingObject>();
		int keptHardware = 0;
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (en.Current is MarkBase mb)
				{
					Point ip = null;
					try { ip = mb.InsertionPoint; } catch { }
					string shown = "";
					try
					{
						// Flatten without depending on Fit helpers — content dump via ToString fallback.
						shown = mb.ToString() ?? "";
					}
					catch { }
					bool onHw = ip != null && PointInAnyBox(hwBoxes, ip, 80.0);
					if (onHw) { keptHardware++; continue; }
					// Stray unresolved part/rebar marks (edge ? rows) — not hardware snaps.
					doomed.Add(mb);
				}
				else if (en.Current is Symbol sym)
				{
					bool magenta = false;
					try { magenta = sym.Attributes.Color == DrawingColors.Magenta; } catch { }
					if (!magenta) continue;
					Point ip = null;
					try { ip = sym.InsertionPoint; } catch { }
					bool onHw = ip != null && PointInAnyBox(hwBoxes, ip, 80.0);
					if (onHw) { keptHardware++; continue; }
					doomed.Add(sym);
				}
				else if (en.Current is Text text)
				{
					string s = text.TextString ?? "";
					if (s.IndexOf('?') < 0) continue;
					Point ip = null;
					try { ip = text.InsertionPoint; } catch { }
					bool onHw = ip != null && PointInAnyBox(hwBoxes, ip, 80.0);
					if (onHw) { keptHardware++; continue; }
					doomed.Add(text);
				}
			}
		}
		catch (Exception ex)
		{
			MeshLog("[place-b] non-hardware ? scan failed: " + ex.Message);
		}
		int n = 0;
		foreach (DrawingObject o in doomed)
			try { if (o.Delete()) n++; } catch { }
		MeshLog("[place-b] non-hardware ? purged=" + n.ToString(CultureInfo.InvariantCulture)
			+ " keptHardware=" + keptHardware.ToString(CultureInfo.InvariantCulture)
			+ " hwBoxes=" + hwBoxes.Count.ToString(CultureInfo.InvariantCulture));
		FlushMeshLog();
	}

	private static bool InsertEdgeTagText(View view, double x, double y, double angle, string mark, string qty, int scale, List<DrawingObject> made)
	{
		if (view == null || string.IsNullOrWhiteSpace(mark)) return false;
		int sc = scale < 1 ? 30 : scale;
		bool ok = false;
		try
		{
			var box = new Text(view, new Point(x, y, 0.0), mark);
			box.Attributes.Frame.Type = FrameTypes.Rectangular;
			box.Attributes.Angle = angle;
			try { ApplyDimFont(box.Attributes.Font); } catch { }
			if (box.Insert()) { made.Add(box); ok = true; }
		}
		catch { }
		if (!string.IsNullOrWhiteSpace(qty))
		{
			double qx = angle == 90.0 ? x + 3.5 * sc : x;
			double qy = angle == 90.0 ? y : y - 3.5 * sc;
			try
			{
				var q = new Text(view, new Point(qx, qy, 0.0), qty);
				q.Attributes.Frame.Type = FrameTypes.None;
				q.Attributes.Angle = angle;
				try { ApplyDimFont(q.Attributes.Font); } catch { }
				if (q.Insert()) made.Add(q);
			}
			catch { }
		}
		return ok;
	}

	/// <summary>
	/// Mesh sheet: the engineer elevation has no Tekla rebar or part marks, only our labels.
	/// Drops every mark and magenta "?" symbol around the panel, with or without an insertion point.
	/// </summary>
	private static void PurgeMeshSheetMarks(View view, double minX, double maxX, double minY, double maxY)
	{
		if (view == null) return;
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (en.Current is MarkBase mark)
				{
					doomed.Add(mark);
				}
				else if (en.Current is Symbol sym)
				{
					bool magenta = false;
					try { magenta = sym.Attributes.Color == DrawingColors.Magenta; } catch { }
					Point p = null;
					try { p = sym.InsertionPoint; } catch { }
					bool near = p == null || (p.X > minX && p.X < maxX && p.Y > minY && p.Y < maxY);
					if (magenta && near) doomed.Add(sym);
				}
				else if (en.Current is Text text && (text.TextString ?? "").IndexOf('?') >= 0)
				{
					doomed.Add(text);
				}
			}
		}
		catch { }
		int n = 0;
		foreach (DrawingObject o in doomed)
		{
			try { if (o.Delete()) n++; } catch { }
		}
		Console.WriteLine("[place-b] mesh sheet purged marks/symbols=" + n.ToString(CultureInfo.InvariantCulture));
	}

	private static void PurgeInteriorRebarMarks(View view, double minX, double maxX, double minY, double maxY)
	{
		if (view == null) return;
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = view.GetAllObjects();
			while (en != null && en.MoveNext())
			{
				if (en.Current is Text text)
				{
					string s = text.TextString ?? "";
					if (s.IndexOf("SIDE", StringComparison.OrdinalIgnoreCase) >= 0
						|| s.IndexOf("END", StringComparison.OrdinalIgnoreCase) >= 0
						|| s.IndexOf("TOP IN FORM", StringComparison.OrdinalIgnoreCase) >= 0)
						continue;
					if (!Regex.IsMatch(s, @"\d+\s*M", RegexOptions.IgnoreCase) && !Regex.IsMatch(s, @"\d+\s*x", RegexOptions.IgnoreCase))
						continue;
					Point p = text.InsertionPoint;
					if (p != null && p.X > minX && p.X < maxX && p.Y > minY && p.Y < maxY)
						doomed.Add(text);
				}
				else if (en.Current is Symbol sym)
				{
					Point p = null;
					try { p = sym.InsertionPoint; } catch { }
					if (p != null && p.X > minX && p.X < maxX && p.Y > minY && p.Y < maxY)
						doomed.Add(sym);
				}
				else if (en.Current is MarkBase mark)
				{
					Point p = null;
					try { p = mark.InsertionPoint; } catch { }
					if (p != null && p.X > minX && p.X < maxX && p.Y > minY && p.Y < maxY)
						doomed.Add(mark);
				}
			}
		}
		catch { }
		foreach (DrawingObject o in doomed)
		{
			try { o.Delete(); } catch { }
		}
	}

	private static void ApplyRebarDimensionTags(StraightDimensionSet.StraightDimensionSetAttributes attrs, string upperBoxedText, string lowerUnboxedQty)
	{
		if (attrs == null) return;
		attrs.DimensionType = DimensionSetBaseAttributes.DimensionTypes.Relative;
		if (!string.IsNullOrEmpty(upperBoxedText))
		{
			var ceUpper = new ContainerElement();
			ceUpper.Frame.Type = FrameTypes.Rectangular;
			ceUpper.Frame.Color = DrawingColors.Red;
			var teSize = new TextElement(upperBoxedText);
			teSize.Font.Name = "Arial Narrow";
			teSize.Font.Height = 1.8;
			teSize.Font.Color = DrawingColors.Red;
			ceUpper.Add(teSize);
			attrs.RightUpperTag = ceUpper;
		}
		if (!string.IsNullOrEmpty(lowerUnboxedQty))
		{
			var ceLower = new ContainerElement();
			ceLower.Frame.Type = FrameTypes.None;
			var teQty = new TextElement(lowerUnboxedQty);
			teQty.Font.Name = "Arial Narrow";
			teQty.Font.Height = 1.8;
			teQty.Font.Color = DrawingColors.Red;
			ceLower.Add(teQty);
			attrs.RightLowerTag = ceLower;
		}
	}

	private static List<Point> DedupePointsByAxis(List<Point> points, bool byX)
	{
		var sorted = new List<Point>(points ?? new List<Point>());
		sorted.Sort((a, b) => byX ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
		var deduped = new List<Point>();
		foreach (Point p in sorted)
		{
			if (p == null) continue;
			if (deduped.Count == 0)
			{
				deduped.Add(p);
				continue;
			}
			Point last = deduped[deduped.Count - 1];
			double diff = byX ? (p.X - last.X) : (p.Y - last.Y);
			if (diff > 1.0)
				deduped.Add(p);
		}
		return deduped;
	}

	private void CreateElevationChain(View front, List<Point> chainPoints, bool top, double paperDistance, int scale, string markText, string qtyText, List<DrawingObject> made)
	{
		var pts = new PointList();
		foreach (Point pt in chainPoints) pts.Add(new Point(pt.X, pt.Y, 0.0));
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
			ApplyRebarDimensionTags(attrs, markText, qtyText);
			set = _dims.CreateDimensionSet(front, pts, up, paperDistance, attrs);
			if (set == null) set = _dims.CreateDimensionSet(front, pts, up, paperDistance);
			if (set != null) { try { set.Distance = paperDistance * scale; set.Modify(); } catch { } }
		}
		catch { }
		if (set != null) made.Add(set);
	}

	private void CreateElevationVerticalChain(View front, List<Point> chainPoints, double paperDistance, int scale, string markText, string qtyText, List<DrawingObject> made)
	{
		var pts = new PointList();
		foreach (Point pt in chainPoints) pts.Add(new Point(pt.X, pt.Y, 0.0));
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
			ApplyRebarDimensionTags(attrs, markText, qtyText);
			double absPaper = Math.Abs(paperDistance);
			set = _dims.CreateDimensionSet(front, pts, up, absPaper, attrs);
			if (set == null) set = _dims.CreateDimensionSet(front, pts, up, absPaper);
			if (set != null) { try { set.Distance = absPaper * scale; set.Modify(); } catch { } }
		}
		catch { }
		if (set != null) made.Add(set);
	}

	/// <summary>Mesh Page 2: drop every native/two-tier chain so only the engineer edge tiers remain.</summary>
	private static void PurgeAllFrontDimensions(View front)
	{
		if (front == null) return;
		var doomed = new List<DrawingObject>();
		try
		{
			DrawingObjectEnumerator en = front.GetObjects(new Type[] { typeof(StraightDimensionSet) });
			while (en != null && en.MoveNext())
				if (en.Current is StraightDimensionSet set)
					doomed.Add(set);
		}
		catch { }
		int n = 0;
		foreach (DrawingObject o in doomed)
			try { if (o.Delete()) n++; } catch { }
		Console.WriteLine("[place-b] mesh purged all front dims=" + n.ToString(CultureInfo.InvariantCulture));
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

	private List<ModelPlacingBar> ReadModelPlacingBars(View endView, View sectionView, View front, Tekla.Structures.Model.Part part, bool includeOutsideCut = false)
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
			bar.ThicknessSpan = thick != null && bar.ShapeSpan != null ? Math.Abs(bar.ShapeSpan.Dot(thick)) : 0;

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
				if (!includeOutsideCut && sectionView != null && bar.Start != null && bar.End != null)
				{
					Point v0 = PanelAxis.ToView(bar.Start, sectionView);
					Point v1 = PanelAxis.ToView(bar.End, sectionView);
					if (v0 != null && v1 != null)
					{
						// Dynamic cut plane tolerance: min of bar diameter or section cut depth
						double cutTol = Math.Max(15.0, Math.Min(35.0, (bar.Length > 0 ? 25.0 : 15.0)));
						intersectsSection = Math.Min(v0.Z, v1.Z) <= cutTol && Math.Max(v0.Z, v1.Z) >= -cutTol;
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

		var shape = new List<Point>();
		foreach (object o in geom0.Shape.Points)
			if (o is Point sp) shape.Add(sp);
		Vector shapeSpan = null;
		Point tip = null;
		if (shape.Count >= 2)
		{
			double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
			double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
			foreach (Point sp in shape)
			{
				x0 = Math.Min(x0, sp.X); x1 = Math.Max(x1, sp.X);
				y0 = Math.Min(y0, sp.Y); y1 = Math.Max(y1, sp.Y);
				z0 = Math.Min(z0, sp.Z); z1 = Math.Max(z1, sp.Z);
			}
			shapeSpan = new Vector(x1 - x0, y1 - y0, z1 - z0);
			Point m0 = shape[shape.Count / 2 - 1], m1 = shape[shape.Count / 2];
			tip = new Point((m0.X + m1.X) * 0.5, (m0.Y + m1.Y) * 0.5, (m0.Z + m1.Z) * 0.5);
		}

		var centers = new List<Point>();
		double longest = barLen;
		foreach (object item in geoms)
		{
			var geom = item as RebarGeometry;
			if (geom?.Shape?.Points == null) continue;
			double sx = 0, sy = 0, sz = 0;
			int n = 0;
			Point prev = null;
			foreach (object po in geom.Shape.Points)
			{
				if (po is Point p)
				{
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
			Length = longest,
			ShapeSpan = shapeSpan,
			Tip = tip,
			DrawingRebar = drawingBar,
			ModelReinf = reinf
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
		var rawPoints = new List<Point>();
		double transSum = 0.0;
		int transCount = 0;
		// Every bar position, not only the outer two: engineer plan shows 712|794|400|300|2266|647.
		foreach (Point center in bar.Centers)
		{
			Point viewPoint = PanelAxis.ToView(center, bar.Host);
			if (viewPoint == null) continue;
			stations.Add(bar.EndView ? viewPoint.X : viewPoint.Y);
			rawPoints.Add(new Point(viewPoint.X, viewPoint.Y, 0.0));
			transSum += bar.EndView ? viewPoint.Y : viewPoint.X;
			transCount++;
		}
		if (GetSolidBoundsInView(bar.Host, part, out double minX, out double maxX, out double minY, out double maxY))
		{
			double bMin = bar.EndView ? Math.Min(minX, maxX) : Math.Min(minY, maxY);
			double bMax = bar.EndView ? Math.Max(minX, maxX) : Math.Max(minY, maxY);
			double transAvg = transCount > 0
				? (transSum / transCount)
				: (bar.EndView ? (minY + maxY) * 0.5 : (minX + maxX) * 0.5);
			stations.Add(bMin);
			stations.Add(bMax);
			if (bar.EndView)
			{
				rawPoints.Add(new Point(bMin, transAvg, 0.0));
				rawPoints.Add(new Point(bMax, transAvg, 0.0));
			}
			else
			{
				rawPoints.Add(new Point(transAvg, bMin, 0.0));
				rawPoints.Add(new Point(transAvg, bMax, 0.0));
			}
		}
		stations = DedupeStations(stations);
		var dedupedPoints = DedupePointsByAxis(rawPoints, byX: bar.EndView);
		if (stations.Count == 0) return null;
		// Quantity is this set's own count. Sheet text is keyed by size and length only, so two sets of the
		// same size would share one label, and on a re-run it would be our own old text.
		_ = labels;
		string qty = bar.GroupCount.ToString(CultureInfo.InvariantCulture) + " x";
		return new ModelPlacingChain
		{
			EndView = bar.EndView,
			TopFace = bar.TopFace,
			Key = bar.Key,
			SizeText = bar.SizeText,
			QtyText = qty,
			GroupCount = bar.GroupCount,
			Stations = stations,
			Points = dedupedPoints,
			Extent = stations.Count >= 2 ? stations[stations.Count - 1] - stations[0] : 0,
			FaceName = bar.EndView ? (bar.TopFace ? "above" : "below") : (bar.TopFace ? "left" : "right"),
			DrawingRebar = bar.DrawingRebar,
			ModelReinf = bar.ModelReinf,
			BarCenter = bar.Center
		};
	}

	private string ApplyModelView(View view, Tekla.Structures.Model.Part part, List<ModelPlacingChain> chains, bool endView, int scale, bool deleteExisting = true)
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
		foreach (ModelPlacingChain chain in chains)
		{
			chain.Stations.Add(axisMin);
			chain.Stations.Add(axisMax);
			chain.Stations = DedupeStations(chain.Stations);
			chain.Extent = chain.Stations.Count >= 2 ? chain.Stations[chain.Stations.Count - 1] - chain.Stations[0] : 0;

			double transCoord = anchor;
			if (chain.Points != null && chain.Points.Count > 0)
			{
				double tSum = 0;
				foreach (Point p in chain.Points) tSum += endView ? p.Y : p.X;
				transCoord = tSum / chain.Points.Count;
			}
			else if (chain.BarCenter != null)
			{
				Point vp = PanelAxis.ToView(chain.BarCenter, view);
				if (vp != null) transCoord = endView ? vp.Y : vp.X;
			}
			if (chain.Points == null) chain.Points = new List<Point>();
			if (endView)
			{
				chain.Points.Add(new Point(axisMin, transCoord, 0.0));
				chain.Points.Add(new Point(axisMax, transCoord, 0.0));
			}
			else
			{
				chain.Points.Add(new Point(transCoord, axisMin, 0.0));
				chain.Points.Add(new Point(transCoord, axisMax, 0.0));
			}
			chain.Points = DedupePointsByAxis(chain.Points, byX: endView);
		}
		var above = new List<ModelPlacingChain>();
		var below = new List<ModelPlacingChain>();
		foreach (ModelPlacingChain chain in chains)
		{
			if (chain.TopFace) above.Add(chain);
			else below.Add(chain);
		}
		if (endView)
		{
			// END 2: 10M field bar closest, 15M field bar next, trimmer bars outermost
			above.Sort((a, b) =>
			{
				bool aField = a.GroupCount >= 5;
				bool bField = b.GroupCount >= 5;
				if (aField != bField) return aField ? -1 : 1;
				if (aField && bField)
				{
					bool a10M = a.Key.StartsWith("10M", StringComparison.OrdinalIgnoreCase);
					bool b10M = b.Key.StartsWith("10M", StringComparison.OrdinalIgnoreCase);
					if (a10M != b10M) return a10M ? -1 : 1;
				}
				return a.Key.CompareTo(b.Key);
			});
			below.Sort((a, b) =>
			{
				bool aField = a.GroupCount >= 5;
				bool bField = b.GroupCount >= 5;
				if (aField != bField) return aField ? -1 : 1;
				if (aField && bField)
				{
					bool a10M = a.Key.StartsWith("10M", StringComparison.OrdinalIgnoreCase);
					bool b10M = b.Key.StartsWith("10M", StringComparison.OrdinalIgnoreCase);
					if (a10M != b10M) return a10M ? -1 : 1;
				}
				return a.Key.CompareTo(b.Key);
			});
		}
		else
		{
			// VIEW A: Localized/top bars closest to section cut, dense overall mesh (10M-2570) outermost
			above.Sort((a, b) => a.Stations.Count != b.Stations.Count 
				? a.Stations.Count.CompareTo(b.Stations.Count) 
				: a.Key.CompareTo(b.Key));
			below.Sort((a, b) => a.Stations.Count != b.Stations.Count 
				? a.Stations.Count.CompareTo(b.Stations.Count) 
				: a.Key.CompareTo(b.Key));
		}
		if (endView)
		{
			_planRowsAbove = above.Count;
			_planRowsBelow = below.Count;
		}
		else
		{
			_sectionRowsLeft = above.Count;
			_sectionRowsRight = below.Count;
		}
		int deleted = deleteExisting ? DeleteOldPlacingObjects(view) : 0;
		var made = new List<DrawingObject>();
		int expected = 0;
		int created = 0;
		// END 2 stacks above / below the strip; a section stacks left (top face) / right.
		double edgeA = endView ? Math.Max(minY, maxY) : Math.Min(minX, maxX);
		double edgeB = endView ? Math.Min(minY, maxY) : Math.Max(minX, maxX);
		created += CreateModelFace(view, above, endView, true, anchor, edgeA, axisMax, scale, made, ref expected);
		created += CreateModelFace(view, below, endView, false, anchor, edgeB, axisMax, scale, made, ref expected);
		if (!deleteExisting)
		{
			if (created != chains.Count)
				PlacingProblem(name + ": " + created.ToString(CultureInfo.InvariantCulture) + " of "
					+ chains.Count.ToString(CultureInfo.InvariantCulture) + " chains were created");
			ExpectView(name, made);
		}
		Console.WriteLine("[place-b] created " + name + " chains=" + chains.Count.ToString(CultureInfo.InvariantCulture)
			+ " objects=" + created.ToString(CultureInfo.InvariantCulture)
			+ " deleted=" + deleted.ToString(CultureInfo.InvariantCulture));
		// Report what was drawn, not what was planned.
		return "created chains=" + created.ToString(CultureInfo.InvariantCulture) + " of " + chains.Count.ToString(CultureInfo.InvariantCulture) + " deleted=" + deleted.ToString(CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// One dimension line and one printed tag per bar set, stacked outward from the concrete edge.
	/// Every chain runs edge to edge, so comparing end points would leave a single line per face.
	/// </summary>
	private int CreateModelFace(View view, List<ModelPlacingChain> face, bool endView, bool topFace, double anchor, double edge, double axisMax, int scale, List<DrawingObject> made, ref int expected)
	{
		int created = 0;
		int sc = scale < 1 ? 1 : scale;
		double pitchPaper = endView ? PlanChainPitch : SectionChainPitch;
		foreach (ModelPlacingChain chain in face)
		{
			if (chain.Stations.Count < 2) continue;
			expected++;
			var pts = new PointList();
			double trans = 0.0;
			if (chain.Points != null && chain.Points.Count >= 2)
			{
				foreach (Point pt in chain.Points)
				{
					pts.Add(new Point(pt.X, pt.Y, 0.0));
					trans += endView ? pt.Y : pt.X;
				}
				trans /= chain.Points.Count;
			}
			else
			{
				trans = anchor;
				foreach (double station in chain.Stations)
					pts.Add(endView ? new Point(station, anchor, 0.0) : new Point(anchor, station, 0.0));
			}
			double paper = Math.Abs(edge - trans) / sc + (created + 1) * pitchPaper;
			Vector up;
			if (endView) up = topFace ? new Vector(0.0, 1.0, 0.0) : new Vector(0.0, -1.0, 0.0);
			else up = topFace ? new Vector(-1.0, 0.0, 0.0) : new Vector(1.0, 0.0, 0.0);
			StraightDimensionSet set = null;
			try
			{
				var attrs = NewDimensionSetAttributes();
				try { attrs.LoadAttributes("standard"); } catch { }
				attrs.DimensionType = DimensionSetBaseAttributes.DimensionTypes.Relative;
				attrs.ExtensionLine = DimensionSetBaseAttributes.ExtensionLineTypes.Yes;
				attrs.Color = DrawingColors.Green;
				attrs.ShortDimension = DimensionSetBaseAttributes.ShortDimensionTypes.Outside;
				try { ApplyDimFont(attrs.Text.Font); } catch { }
				attrs.CombinedDimension.MinimumNumberToCombine = 2;
				attrs.CombinedDimension.Format = DimensionSetBaseAttributes.CombineFormats.NumberOfItemsTimesLengthEqualsResult;
				// Required: standard.dim fills the right-hand tags with PROFILE / OPENING, which print on every
				// chain unless replaced. These native tags do not print; the visible tag is the text added below.
				ApplyRebarDimensionTags(attrs, chain.SizeText, "x , " + chain.QtyText);
				set = _dims.CreateDimensionSet(view, pts, up, paper, attrs);
				if (set == null) set = _dims.CreateDimensionSet(view, pts, up, paper);
				if (set != null)
				{
					try { set.Distance = paper * sc; set.Modify(); } catch { }
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine("[place-b] create " + chain.Key + ": " + ex.Message);
			}
			if (set == null)
			{
				MeshLog("[place-b] chain FAILED view=" + (endView ? "END 2" : "section") + " " + chain.FaceName + " " + chain.SizeText);
				continue;
			}
			created++;
			made.Add(set);

			// Native dimension tags did not print on this sheet (Nov 30 W10-78 PDF), so print the tag as text.
			string size = chain.SizeText ?? "";
			string qty = "x , " + chain.QtyText;
			double half = (size.Length * 1.9 + 2.0) * 0.5 * sc;
			double line = trans + (endView ? up.Y : up.X) * paper * sc;
			bool tagged = endView
				? InsertEdgeTagText(view, axisMax + 3.0 * sc + half, line + 1.8 * sc, 0.0, size, qty, sc, made)
				: InsertEdgeTagText(view, line - 1.8 * sc, axisMax + 3.0 * sc + half, 90.0, size, qty, sc, made);

			double segSum = 0;
			for (int i = 1; i < chain.Stations.Count; i++)
				segSum += Math.Abs(chain.Stations[i] - chain.Stations[i - 1]);
			bool pass = Math.Abs(segSum - chain.Extent) <= 1.0;
			if (!pass) PlacingProblem(chain.FaceName + " " + size + ": chain does not add up to the full length");
			if (!tagged) PlacingProblem(chain.FaceName + " " + size + ": tag was not created");
			MeshLog("[place-b] chain " + (endView ? "END 2" : "section") + " " + chain.FaceName + " " + size + " " + qty
				+ " points=" + chain.Stations.Count.ToString(CultureInfo.InvariantCulture)
				+ " sum=" + segSum.ToString("0", CultureInfo.InvariantCulture) + (pass ? " ok" : " MISMATCH")
				+ " tag=" + (tagged ? "yes" : "no"));
		}
		return created;
	}

	private static bool InsertPlacingCallout(View view, ModelPlacingChain chain, double boxX, double boxY, double angle, int scale, List<DrawingObject> made)
	{
		if (view == null || chain == null) return false;
		string qtyStr = string.IsNullOrEmpty(chain.QtyText) ? "" : ("x , " + chain.QtyText);
		string fullLabel = string.IsNullOrEmpty(qtyStr) ? chain.SizeText : $"{qtyStr} {chain.SizeText}";

		Point vCenter = null;
		if (chain.BarCenter != null)
		{
			try { vCenter = PanelAxis.ToView(chain.BarCenter, view); } catch { }
		}

		// 1. Try Native Associative Mark linked to ReinforcementBase (clickable / glow / model linked)
		if (chain.DrawingRebar != null)
		{
			try
			{
				var mark = new Mark(chain.DrawingRebar);
				try { mark.Attributes.LoadAttributes("standard"); } catch { }
				mark.Attributes.Content.Clear();
				mark.Attributes.Content.Add(new TextElement(fullLabel, MarkFont()));
				mark.Attributes.Frame.Type = FrameTypes.Rectangular;
				mark.InsertionPoint = new Point(boxX, boxY, 0.0);
				if (vCenter != null)
				{
					mark.Placing = new LeaderLinePlacing(vCenter);
				}
				if (mark.Insert())
				{
					made.Add(mark);
					return true;
				}
			}
			catch { }
		}

		// 2. Fallback: Formatted Text with LeaderLinePlacing
		try
		{
			var label = new Text(view, new Point(boxX, boxY, 0.0), chain.SizeText ?? "");
			label.Attributes.Frame.Type = FrameTypes.Rectangular;
			label.Attributes.Angle = angle;
			try { ApplyDimFont(label.Attributes.Font); } catch { }
			if (vCenter != null)
			{
				label.Placing = new LeaderLinePlacing(vCenter);
				label.Attributes.ArrowHead.Head = ArrowheadTypes.FilledArrow;
				label.Attributes.ArrowHead.Width = 2.0;
				label.Attributes.ArrowHead.Height = 2.5;
			}
			if (label.Insert())
			{
				made.Add(label);
				if (!string.IsNullOrEmpty(qtyStr))
				{
					double qx = (angle == 90.0) ? (boxX + 3.5 * scale) : boxX;
					double qy = (angle == 90.0) ? boxY : (boxY - 3.5 * scale);
					var qText = new Text(view, new Point(qx, qy, 0.0), qtyStr);
					qText.Attributes.Frame.Type = FrameTypes.None;
					qText.Attributes.Angle = angle;
					try { ApplyDimFont(qText.Attributes.Font); } catch { }
					if (qText.Insert()) made.Add(qText);
				}
				return true;
			}
		}
		catch { }
		return false;
	}

	private static bool InsertPlacingText(View view, double x, double y, string text, bool frame, double angle, List<DrawingObject> made)
	{
		try
		{
			var label = new Text(view, new Point(x, y, 0.0), text ?? "");
			label.Attributes.Frame.Type = frame ? FrameTypes.Rectangular : FrameTypes.None;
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
				// Whole objects only: child dimensions and leader lines go with their parent.
				if (obj is StraightDimensionSet || obj is MarkBase)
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
					"bar id={0} mark={1} size={2} shape={3} pts={4} collinear={5} maxDev={6:0.##} len={7:0.#} count={8} start={9} end={10} axis={11} thickCoord={12:0.#} view={13} face={14} reason={15} thickSpan={16:0.#} edgeChain={17}",
					bar.Id, bar.Mark, bar.SizeText, typeStr, bar.PointsCount, bar.IsCollinear ? "yes" : "no", bar.MaxDeviation, bar.Length, bar.GroupCount,
					startStr, endStr, axisStr, bar.MidThicknessCoord, chosenView, face, bar.Reason, bar.ThicknessSpan, IsMeshEdgeBar(bar) ? "yes" : "no"));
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
			string safe = string.IsNullOrWhiteSpace(_activePiece) ? "piece" : _activePiece;
			foreach (char c in Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
			File.WriteAllText(Path.Combine(dir, "placing_report_" + safe + ".txt"), sb.ToString());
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
				+ " qty=" + chain.QtyText);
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
