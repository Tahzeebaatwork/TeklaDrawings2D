using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TeklaExtractor.Services
{
    /// <summary>Axis-aligned box in sheet (paper) mm.</summary>
    public sealed class PaperBox
    {
        public double MinX, MaxX, MinY, MaxY;

        public PaperBox(double minX, double maxX, double minY, double maxY)
        {
            MinX = minX; MaxX = maxX; MinY = minY; MaxY = maxY;
        }

        public PaperBox Shift(double dx, double dy) => new PaperBox(MinX + dx, MaxX + dx, MinY + dy, MaxY + dy);

        public PaperBox Union(PaperBox o) => o == null ? this
            : new PaperBox(Math.Min(MinX, o.MinX), Math.Max(MaxX, o.MaxX), Math.Min(MinY, o.MinY), Math.Max(MaxY, o.MaxY));

        public bool Overlaps(PaperBox o, double gap) =>
            MinX < o.MaxX + gap && MaxX > o.MinX - gap && MinY < o.MaxY + gap && MaxY > o.MinY - gap;

        public bool XOverlaps(PaperBox o, double gap) => MinX < o.MaxX + gap && MaxX > o.MinX - gap;

        public bool YOverlaps(PaperBox o, double gap) => MinY < o.MaxY + gap && MaxY > o.MinY - gap;

        public override string ToString() => "x " + F(MinX) + ".." + F(MaxX) + " y " + F(MinY) + ".." + F(MaxY);

        internal static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Printable area of the placing page layout, sheet mm. The frame lines and the right column (BOM above,
    /// title block below) come from the layout template, not from the wall; measured from the printed
    /// W10-78 page 2 on 2026-12-02 (sheet 431.8 x 279.4, frame 31.2..400.6 x 24.2..255.2, BOM column from 347.4,
    /// title block top 67.2). Margins are kept relative to the sheet size.
    /// </summary>
    public sealed class SheetFrame
    {
        public double Left, Right, Bottom, Top;
        /// <summary>Left edge of the BOM / title block column.</summary>
        public double ColumnLeft;
        /// <summary>Top of the title block inside the column.</summary>
        public double TitleTop;

        /// <summary>
        /// The Paisley placing layout (WETCAST_REINF_PLACING_METRIC) in sheet mm: 12.7 mm frame, column at 360.4,
        /// title top 59.9, the same as the Rev 2 PDFs. Used when no profile gives the frame. (Before 2026-12-04 this
        /// was 31.2 / 24.2 / 84.4 / 67.2: measured on a PDF printed at 0.909, so print mm, not sheet mm.)
        /// </summary>
        public static SheetFrame PlacingLayout(double sheetWidth, double sheetHeight)
        {
            return FromMargins(sheetWidth, sheetHeight, 12.7, 12.7, 12.7, 12.7, 71.4, 59.9);
        }

        /// <summary>Frame from the layout's margins (mm from the sheet edges); the column width is measured from the right sheet edge.</summary>
        public static SheetFrame FromMargins(double sheetWidth, double sheetHeight, double left, double right, double bottom, double top, double columnFromRight, double titleTop)
        {
            return new SheetFrame
            {
                Left = left,
                Right = sheetWidth - right,
                Bottom = bottom,
                Top = sheetHeight - top,
                ColumnLeft = sheetWidth - columnFromRight,
                TitleTop = titleTop
            };
        }

        public override string ToString() => "frame x " + PaperBox.F(Left) + ".." + PaperBox.F(Right) + " y " + PaperBox.F(Bottom) + ".." + PaperBox.F(Top)
            + ", column from x " + PaperBox.F(ColumnLeft) + ", title top " + PaperBox.F(TitleTop);
    }

    /// <summary>
    /// GENERAL NOTES as a framed table in the right column, as in Rev 2 (W10-78 Rev 2 page 2: header row 4.7 mm,
    /// 7 rows at 3.95 mm, label 1.5 mm from the left line, value 1.9 mm from the right line). Sheet mm, y up.
    /// </summary>
    public sealed class NotesTable
    {
        public const double HeaderMm = 4.7, RowMm = 3.95, LabelPad = 1.5, ValuePad = 1.9, GapAboveTitle = 3.0;

        public PaperBox Outer;
        /// <summary>The line under the header.</summary>
        public double HeaderLineY;
        public double HeaderCentreX, HeaderCentreY;
        /// <summary>Row centres, row 1 at the top.</summary>
        public double[] RowCentreY;
        public double LabelLeft, ValueRight;

        public static NotesTable At(SheetFrame f, int rows)
        {
            double bottom = f.TitleTop + GapAboveTitle, top = bottom + rows * RowMm + HeaderMm;
            var t = new NotesTable
            {
                Outer = new PaperBox(f.ColumnLeft, f.Right, bottom, top),
                HeaderLineY = top - HeaderMm,
                HeaderCentreX = (f.ColumnLeft + f.Right) / 2.0,
                HeaderCentreY = top - HeaderMm / 2.0,
                RowCentreY = new double[rows],
                LabelLeft = f.ColumnLeft + LabelPad,
                ValueRight = f.Right - ValuePad
            };
            for (int i = 0; i < rows; i++) t.RowCentreY[i] = top - HeaderMm - (i + 0.5) * RowMm;
            return t;
        }

        /// <summary>Problems with printed text boxes: outside the table, or a label and its value closer than 1 mm.</summary>
        public List<string> Check(IList<PaperBox> labels, IList<PaperBox> values)
        {
            var problems = new List<string>();
            foreach (PaperBox b in labels.Concat(values).Where(b => b != null))
                if (b.MinX < Outer.MinX || b.MaxX > Outer.MaxX || b.MinY < Outer.MinY - 0.5 || b.MaxY > Outer.MaxY + 0.5)
                    problems.Add("notes text outside the table (" + b + ")");
            for (int i = 0; i < Math.Min(labels.Count, values.Count); i++)
                if (labels[i] != null && values[i] != null && values[i].MinX - labels[i].MaxX < 1.0)
                    problems.Add("notes row " + (i + 1) + ": label and value " + PaperBox.F(values[i].MinX - labels[i].MaxX) + " mm apart");
            return problems;
        }
    }

    public sealed class ViewMove
    {
        public string View = "";
        public double Dx, Dy;
        public PaperBox Before, After;
    }

    /// <summary>Run 3 rules, paper mm, no Tekla calls.</summary>
    public static class PlacingRun3Rules
    {
        /// <summary>Rev 2 keeps the first side edge chain about 29 mm off the wall, leaving a callout column between.</summary>
        public const double SideFirstPaper = 30.0;
        public const double FrameGap = 2.0;
        public const double ViewGap = 4.0;
        /// <summary>
        /// Smallest gap between the elevation and the section, used only when <see cref="ViewGap"/> leaves the section
        /// short of room (W10-78 run 2026-12-08 13:39: A-A 0.1 mm short after the outline dimensions moved out).
        /// </summary>
        public const double MinViewGap = 2.0;
        /// <summary>The view caption prints under the view.</summary>
        public const double CaptionMm = 8.0;
        /// <summary>Rev 2 leaders run 15-35 mm.</summary>
        public const double MaxLeader = 40.0;
        /// <summary>Clear space between a label and the wall, or a label and the first chain line.</summary>
        public const double LabelClear = 3.0;
        /// <summary>
        /// Band room past an outline dimension line (paper mm): its text 3, clear 3, a two-line label 8, clear 3.
        /// The callout rows then reach past the line (W10-78 overall width 6.3 mm under the wall: band 23.3).
        /// </summary>
        public const double RowPastOutline = 17.0;

        /// <summary>
        /// A callout whose bar lies within this (paper mm) of the wall's top or bottom edge goes in that edge's band,
        /// as Rev 2 puts RB25M 0138 (7 mm above the W10-78 bottom edge) under the wall, not beside it.
        /// </summary>
        public const double EdgeBand = 10.0;

        /// <summary>+1 when the callout's tip is within <see cref="EdgeBand"/> of the wall top, -1 of the bottom, else 0.</summary>
        public static int EdgeSide(CalloutItem c, PaperBox wall)
        {
            if (c.TipX < wall.MinX || c.TipX > wall.MaxX) return 0;
            double toTop = wall.MaxY - c.TipY, toBottom = c.TipY - wall.MinY;
            if (toTop >= 0 && toTop <= EdgeBand && toTop < toBottom) return 1;
            if (toBottom >= 0 && toBottom <= EdgeBand) return -1;
            return 0;
        }

        /// <summary>True when a label centred at <paramref name="at"/> sits in the band its edge rule asks for (or there is no rule).</summary>
        public static bool InEdgeBand(CalloutItem c, double[] at, PaperBox wall)
        {
            int side = EdgeSide(c, wall);
            if (side == 0) return true;
            return side > 0 ? at[1] - c.Height / 2.0 >= wall.MaxY - 1e-6 : at[1] + c.Height / 2.0 <= wall.MinY + 1e-6;
        }

        /// <summary>The spots in the callout's edge band when it has one and any are there; otherwise all spots.</summary>
        public static List<double[]> EdgeSpots(CalloutItem c, PaperBox wall, List<double[]> spots)
        {
            if (EdgeSide(c, wall) == 0) return spots;
            List<double[]> band = spots.Where(p => InEdgeBand(c, p, wall)).ToList();
            return band.Count > 0 ? band : spots;
        }

        /// <summary>
        /// Order of the bar chains on one side of an END view, from the view outward (Rev 2 W10-78 END 2: top 10M-3120,
        /// 15M-3120, 10M-2460; bottom 10M-3370, 15M-3370, 10M-310, 10M-2460): chains of a set of several bars first,
        /// then single bars; within each, smaller diameter first, then shorter bar, then position mark, then index.
        /// Items: index, bar count, diameter, length, position. Returns the indices in order.
        /// </summary>
        public static List<int> EndChainOrder(IEnumerable<Tuple<int, int, int, int, string>> chains)
        {
            return chains.OrderBy(c => c.Item2 > 1 ? 0 : 1).ThenBy(c => c.Item3).ThenBy(c => c.Item4)
                .ThenBy(c => c.Item5 ?? "", StringComparer.Ordinal).ThenBy(c => c.Item1).Select(c => c.Item1).ToList();
        }

        /// <summary>Even pitch in a given order: the innermost current offset first, then one pitch per chain. Result in input order.</summary>
        public static double[] RepackInOrder(IList<double> offsets, IList<int> order, double pitch)
        {
            var result = new double[offsets.Count];
            if (offsets.Count == 0) return result;
            double first = offsets.Min();
            for (int k = 0; k < order.Count; k++) result[order[k]] = first + k * pitch;
            return result;
        }

        /// <summary>
        /// Pitch of the bar chains in the cut views. A tag stack (framed label on one side of the line, count on the
        /// other) prints about 7 mm wide (W10-78 PDF 2026-12-03). 9 mm made A-A 8.6 mm too wide for the page
        /// (9 chains on one side), so 8 mm: 1 mm clear between tag stacks. 2026-12-08: 9 mm. With 2.4 mm text the tag
        /// stacks collided at 8 mm (PDF 13:43); 15 chains (one mark per face, <see cref="PlacingPlanRules.FaceDuplicates"/>)
        /// at 9 mm fit A-A between the elevation and the BOM column.
        /// </summary>
        public const double CutChainPitch = 9.0;

        /// <summary>
        /// Pitch of horizontal cut-view chains (END 2): their tag stack is the framed label above the line and the
        /// count below, about 8.5 mm; at 8 mm the END 2 tags ran into each other (PDF 2026-12-03 15:58).
        /// </summary>
        public const double CutChainPitchAcross = 10.0;

        /// <summary>
        /// Even pitch for chains on one side: the innermost keeps its offset, the others follow in their current
        /// order at <paramref name="pitch"/>. Result in the input order. Offsets are paper mm out from the wall face.
        /// </summary>
        public static double[] Repack(IList<double> offsets, double pitch)
        {
            var result = new double[offsets.Count];
            if (offsets.Count == 0) return result;
            List<int> order = Enumerable.Range(0, offsets.Count).OrderBy(i => offsets[i]).ThenBy(i => i).ToList();
            double first = offsets[order[0]];
            for (int k = 0; k < order.Count; k++) result[order[k]] = first + k * pitch;
            return result;
        }

        /// <summary>How far to push the side chains out (paper mm) so the innermost sits at <see cref="SideFirstPaper"/>. Never pulls in.</summary>
        public static double SideShift(IEnumerable<double> offsets)
        {
            List<double> list = offsets.ToList();
            return list.Count == 0 ? 0.0 : Math.Max(0.0, SideFirstPaper - list.Min());
        }

        /// <summary>
        /// Three zones as in Rev 2: the elevation in the top-left corner of the frame; the section top-aligned with it,
        /// centred between the elevation and the BOM column; the other views right under the elevation, left-aligned
        /// with it (under the section when there is no room). Same boxes give the same moves, so a rerun moves nothing.
        /// Boxes must already include captions. Problems are returned, never thrown.
        /// </summary>
        public static List<ViewMove> LayoutViews(string elevationName, PaperBox elevation, string sectionName, PaperBox section,
            IList<KeyValuePair<string, PaperBox>> others, SheetFrame f, List<string> problems)
        {
            var moves = new List<ViewMove>();
            double left = f.Left + FrameGap, right = f.ColumnLeft - FrameGap, bottom = f.Bottom + FrameGap, top = f.Top - FrameGap;

            double ex = left - elevation.MinX, ey = top - elevation.MaxY;
            PaperBox e = elevation.Shift(ex, ey);
            if (e.MaxX > right) problems.Add(elevationName + " is wider than the free area (" + e + ")");
            if (e.MinY < bottom) problems.Add(elevationName + " is taller than the free area (" + e + ")");
            moves.Add(new ViewMove { View = elevationName, Dx = ex, Dy = ey, Before = elevation, After = e });

            PaperBox s = null;
            if (section != null)
            {
                double sy = Clamp(top - section.MaxY, bottom - section.MinY, top - section.MaxY, sectionName + " height", problems);
                PaperBox sv = section.Shift(0.0, sy);
                double lo = left - sv.MinX;
                double hi = right - sv.MaxX;
                if (sv.YOverlaps(e, ViewGap))
                {
                    double gap = e.MaxX + ViewGap - sv.MinX > hi ? MinViewGap : ViewGap;
                    lo = Math.Max(lo, e.MaxX + gap - sv.MinX);
                }
                double sx = Clamp((lo + hi) / 2.0, lo, hi, sectionName + " width", problems);
                s = sv.Shift(sx, 0.0);
                moves.Add(new ViewMove { View = sectionName, Dx = sx, Dy = sy, Before = section, After = s });
            }

            var placed = new List<KeyValuePair<string, PaperBox>> { new KeyValuePair<string, PaperBox>(elevationName, e) };
            if (s != null) placed.Add(new KeyValuePair<string, PaperBox>(sectionName, s));
            foreach (KeyValuePair<string, PaperBox> o in others)
            {
                // Under the elevation as in Rev 2; under the section when that has no room.
                var first = new List<string>();
                PaperBox after = Under(o.Key, o.Value, e, placed, s, f, first);
                if (first.Count > 0 && s != null)
                {
                    var second = new List<string>();
                    PaperBox alt = Under(o.Key, o.Value, s, placed, s, f, second);
                    if (second.Count == 0)
                    {
                        after = alt;
                        first.Clear();
                    }
                }
                problems.AddRange(first);
                moves.Add(new ViewMove { View = o.Key, Dx = after.MinX - o.Value.MinX, Dy = after.MinY - o.Value.MinY, Before = o.Value, After = after });
                placed.Add(new KeyValuePair<string, PaperBox>(o.Key, after));
            }

            problems.AddRange(Clashes(placed, f));
            return moves;
        }

        /// <summary>Views outside the free area or on top of each other.</summary>
        public static List<string> Clashes(IList<KeyValuePair<string, PaperBox>> views, SheetFrame f)
        {
            var problems = new List<string>();
            const double tol = 0.5;
            foreach (KeyValuePair<string, PaperBox> v in views)
            {
                PaperBox b = v.Value;
                if (b.MinX < f.Left + tol || b.MaxX > f.ColumnLeft - tol || b.MinY < f.Bottom + tol || b.MaxY > f.Top - tol)
                    problems.Add(v.Key + " is outside the free area (" + b + ")");
            }
            for (int i = 0; i < views.Count; i++)
                for (int j = i + 1; j < views.Count; j++)
                    if (views[i].Value.Overlaps(views[j].Value, -tol))
                        problems.Add(views[i].Key + " overlaps " + views[j].Key);
            return problems;
        }

        /// <summary>
        /// Label centres around the wall: above, left, right and below, each band between the wall and the
        /// innermost chain line on that side (<paramref name="bands"/>: clear paper mm above, below, left, right).
        /// </summary>
        public static List<double[]> CalloutSpots(CalloutItem c, PaperBox wall, double[] bands, double step)
        {
            var spots = new List<double[]>();
            double hw = c.Width / 2.0, hh = c.Height / 2.0;
            // above / below: rows across the wall width
            for (int side = 0; side < 2; side++)
            {
                double near = LabelClear + hh, far = bands[side] - LabelClear - hh;
                for (double d = near; d <= far + 1e-9; d += step)
                {
                    double y = side == 0 ? wall.MaxY + d : wall.MinY - d;
                    for (double x = wall.MinX + hw; x <= wall.MaxX - hw + 1e-9; x += step)
                        spots.Add(new[] { x, y });
                }
            }
            // left / right: columns along the wall height
            for (int side = 2; side < 4; side++)
            {
                double near = LabelClear + hw, far = bands[side] - LabelClear - hw;
                for (double d = near; d <= far + 1e-9; d += step)
                {
                    double x = side == 2 ? wall.MinX - d : wall.MaxX + d;
                    for (double y = wall.MinY + hh; y <= wall.MaxY - hh + 1e-9; y += step)
                        spots.Add(new[] { x, y });
                }
            }
            return spots;
        }

        /// <summary>Puts <paramref name="b"/> under <paramref name="host"/>: x kept when it overlaps the host, else moved under it; y below every placed view it overlaps in x.</summary>
        private static PaperBox Under(string name, PaperBox b, PaperBox host, IList<KeyValuePair<string, PaperBox>> placed, PaperBox section, SheetFrame f, List<string> problems)
        {
            double left = f.Left + FrameGap, right = f.ColumnLeft - FrameGap, bottom = f.Bottom + FrameGap, top = f.Top - FrameGap;
            double xlo = left - b.MinX, xhi = right - b.MaxX;
            double want = host.MinX - b.MinX;
            if (section != null && host != section && b.MaxX > section.MinX - ViewGap && b.MinX < section.MinX) xhi = Math.Min(xhi, section.MinX - ViewGap - b.MaxX);
            double bx = Clamp(want, xlo, xhi, name + " width", problems);
            PaperBox bv = b.Shift(bx, 0.0);
            double yhi = top - bv.MaxY;
            foreach (KeyValuePair<string, PaperBox> p in placed)
                if (bv.XOverlaps(p.Value, ViewGap)) yhi = Math.Min(yhi, p.Value.MinY - ViewGap - bv.MaxY);
            double by = Clamp(yhi, bottom - bv.MinY, yhi, name + " height", problems);
            return bv.Shift(0.0, by);
        }

        /// <summary>Label centres on a grid of <paramref name="step"/> within <paramref name="reach"/> mm of <paramref name="at"/>, the centre first.</summary>
        public static List<double[]> NudgeSpots(double[] at, double reach, double step)
        {
            var spots = new List<double[]>();
            if (at == null) return spots;
            spots.Add(new[] { at[0], at[1] });
            if (step <= 0) return spots;
            for (double dy = -reach; dy <= reach + 1e-9; dy += step)
                for (double dx = -reach; dx <= reach + 1e-9; dx += step)
                    if (Math.Abs(dx) > 1e-9 || Math.Abs(dy) > 1e-9) spots.Add(new[] { at[0] + dx, at[1] + dy });
            return spots;
        }

        /// <summary>
        /// True when the label at <paramref name="at"/> touches no bar: a label over the wall must not cover a bar
        /// (a nudge put two labels on their own bar, leader 0 mm, dry run 17:30). Labels off the wall always pass.
        /// </summary>
        public static bool ClearOfBars(CalloutItem c, double[] at, PaperBox wall, IList<double[]> segments)
        {
            var box = new[] { at[0] - c.Width / 2.0 - 1.0, at[0] + c.Width / 2.0 + 1.0, at[1] - c.Height / 2.0 - 1.0, at[1] + c.Height / 2.0 + 1.0 };
            if (box[1] <= wall.MinX || box[0] >= wall.MaxX || box[3] <= wall.MinY || box[2] >= wall.MaxY) return true;
            foreach (double[] s in segments)
                if (SegmentInBox(s, box)) return false;
            return true;
        }

        /// <summary>
        /// Label centres inside the wall where the label touches no bar: the openings and other empty areas
        /// (Rev 2 puts the door labels in the door). <paramref name="segments"/> are bar segments {x0, y0, x1, y1}
        /// in the same paper mm; a bar seen end-on is a zero-length segment.
        /// </summary>
        public static List<double[]> InsideSpots(CalloutItem c, PaperBox wall, IList<double[]> segments, double step)
        {
            var spots = new List<double[]>();
            double hw = c.Width / 2.0 + 1.0, hh = c.Height / 2.0 + 1.0;
            for (double y = wall.MinY + hh; y <= wall.MaxY - hh + 1e-9; y += step)
                for (double x = wall.MinX + hw; x <= wall.MaxX - hw + 1e-9; x += step)
                {
                    var box = new[] { x - hw, x + hw, y - hh, y + hh };
                    bool free = true;
                    foreach (double[] s in segments)
                        if (SegmentInBox(s, box)) { free = false; break; }
                    if (free) spots.Add(new[] { x, y });
                }
            return spots;
        }

        /// <summary>True when the polyline (points {x, y, ...}) crosses or touches the segment {x0, y0, x1, y1} in 2D.</summary>
        public static bool CutCrosses(double[][] polyline, double[] cut)
        {
            for (int i = 0; i + 1 < polyline.Length; i++)
                if (SegmentsMeet(polyline[i][0], polyline[i][1], polyline[i + 1][0], polyline[i + 1][1], cut[0], cut[1], cut[2], cut[3])) return true;
            return false;
        }

        private static bool SegmentsMeet(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double Cross(double ox, double oy, double px, double py, double qx, double qy) => (px - ox) * (qy - oy) - (py - oy) * (qx - ox);
            bool Between(double a, double b, double v) => v >= Math.Min(a, b) - 1e-6 && v <= Math.Max(a, b) + 1e-6;
            double d1 = Cross(cx, cy, dx, dy, ax, ay), d2 = Cross(cx, cy, dx, dy, bx, by);
            double d3 = Cross(ax, ay, bx, by, cx, cy), d4 = Cross(ax, ay, bx, by, dx, dy);
            if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) return true;
            if (Math.Abs(d1) < 1e-9 && Between(cx, dx, ax) && Between(cy, dy, ay)) return true;
            if (Math.Abs(d2) < 1e-9 && Between(cx, dx, bx) && Between(cy, dy, by)) return true;
            if (Math.Abs(d3) < 1e-9 && Between(ax, bx, cx) && Between(ay, by, cy)) return true;
            if (Math.Abs(d4) < 1e-9 && Between(ax, bx, dx) && Between(ay, by, dy)) return true;
            return false;
        }

        /// <summary>True when any part of the segment lies inside the box {minX, maxX, minY, maxY} (Liang-Barsky).</summary>
        public static bool SegmentInBox(double[] s, double[] box)
        {
            double dx = s[2] - s[0], dy = s[3] - s[1], t0 = 0.0, t1 = 1.0;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { s[0] - box[0], box[1] - s[0], s[1] - box[2], box[3] - s[1] };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-12)
                {
                    if (q[i] < 0) return false;
                    continue;
                }
                double r = q[i] / p[i];
                if (p[i] < 0) t0 = Math.Max(t0, r);
                else t1 = Math.Min(t1, r);
                if (t0 > t1) return false;
            }
            return true;
        }

        private static double Clamp(double want, double lo, double hi, string what, List<string> problems)
        {
            if (lo > hi + 1e-6)
            {
                problems.Add(what + " does not fit (" + PaperBox.F(hi - lo) + " mm short)");
                return lo;
            }
            return Math.Max(lo, Math.Min(hi, want));
        }
    }

    /// <summary>A face name to print on the elevation. Align: -1 = box max edge at X (or Y), 0 = centre, +1 = box min edge.</summary>
    public sealed class FaceLabel
    {
        public string Text = "";
        public double X, Y, Angle;
        public int AlignX, AlignY;

        public override string ToString() => Text + " at " + PaperBox.F(X) + "," + PaperBox.F(Y) + " align " + AlignX + "," + AlignY + (Angle != 0.0 ? " upright" : "");
    }

    /// <summary>
    /// Engineer face names (decision of 2026-12-03, Rev 2 W10-78 positions): SIDE A just left of the wall, SIDE B just
    /// right, both upright and centred on the wall height; END 1 above the top edge, END 2 under the bottom edge, centred
    /// on the wall (moved clear of a cut symbol). Openings: doors only gives SIDE C on both jambs, inside the opening
    /// and centred on its height, head not named; with windows, windows get SIDE C plus END 3 (head) and END 4 (sill),
    /// doors SIDE D plus END 5 (head). All values paper mm in view-local coordinates.
    /// </summary>
    public static class FaceNames
    {
        public const double TextHeight = 2.4;
        public const double SideGap = 1.0;
        public const double EndGap = 3.0;
        public const double JambInset = 2.0;
        public const double CutClear = 12.0;
        /// <summary>An opening whose bottom is this close to the wall bottom is a door (50 mm at 1:50).</summary>
        public const double DoorBottom = 1.0;

        public static readonly string[] Tokens = { "SIDE A", "SIDE B", "SIDE C", "SIDE D", "END 1", "END 2", "END 3", "END 4", "END 5" };

        public static bool IsToken(string s) => Tokens.Contains((s ?? "").Trim());

        public static List<FaceLabel> Plan(PaperBox wall, IList<PaperBox> openings, IList<double> cutXs)
        {
            var list = new List<FaceLabel>();
            double midX = (wall.MinX + wall.MaxX) / 2.0, midY = (wall.MinY + wall.MaxY) / 2.0;
            double endX = midX;
            foreach (double cut in cutXs ?? new List<double>())
                if (Math.Abs(endX - cut) < CutClear) { endX = cut + (midX >= cut ? CutClear : -CutClear); break; }
            list.Add(new FaceLabel { Text = "SIDE A", X = wall.MinX - SideGap, Y = midY, Angle = 90.0, AlignX = -1, AlignY = 0 });
            list.Add(new FaceLabel { Text = "SIDE B", X = wall.MaxX + SideGap, Y = midY, Angle = 90.0, AlignX = 1, AlignY = 0 });
            list.Add(new FaceLabel { Text = "END 1", X = endX, Y = wall.MaxY + EndGap, AlignX = 0, AlignY = 1 });
            list.Add(new FaceLabel { Text = "END 2", X = endX, Y = wall.MinY - EndGap, AlignX = 0, AlignY = -1 });
            List<PaperBox> open = (openings ?? new List<PaperBox>()).OrderBy(o => o.MinX).ToList();
            bool windows = open.Any(o => !IsDoor(o, wall));
            foreach (PaperBox o in open)
            {
                bool door = IsDoor(o, wall);
                string side = door && windows ? "SIDE D" : "SIDE C";
                double oy = (o.MinY + o.MaxY) / 2.0, ox = (o.MinX + o.MaxX) / 2.0;
                list.Add(new FaceLabel { Text = side, X = o.MinX + JambInset, Y = oy, Angle = 90.0, AlignX = 1, AlignY = 0 });
                list.Add(new FaceLabel { Text = side, X = o.MaxX - JambInset, Y = oy, Angle = 90.0, AlignX = -1, AlignY = 0 });
                if (door)
                {
                    if (windows) list.Add(new FaceLabel { Text = "END 5", X = ox, Y = o.MaxY - JambInset, AlignX = 0, AlignY = -1 });
                }
                else
                {
                    list.Add(new FaceLabel { Text = "END 3", X = ox, Y = o.MaxY - JambInset, AlignX = 0, AlignY = -1 });
                    list.Add(new FaceLabel { Text = "END 4", X = ox, Y = o.MinY + JambInset, AlignX = 0, AlignY = 1 });
                }
            }
            return list;
        }

        public static bool IsDoor(PaperBox o, PaperBox wall) => o.MinY <= wall.MinY + DoorBottom;

        /// <summary>
        /// Box a planned label will take (paper mm), for the dry run's callout obstacles. Measured on W10-78 at 2.4 mm:
        /// 'SIDE A' 11.7 x 3.6, 'END 1' 10.6 x 3.6, so about 2.1 mm a character along and 1.5 x the height across.
        /// </summary>
        public static PaperBox Box(FaceLabel f)
        {
            double along = 2.1 * (f.Text ?? "").Length, across = 1.5 * TextHeight;
            double w = f.Angle != 0.0 ? across : along, h = f.Angle != 0.0 ? along : across;
            double x0 = f.AlignX < 0 ? f.X - w : f.AlignX > 0 ? f.X : f.X - w / 2.0;
            double y0 = f.AlignY < 0 ? f.Y - h : f.AlignY > 0 ? f.Y : f.Y - h / 2.0;
            return new PaperBox(x0, x0 + w, y0, y0 + h);
        }

        /// <summary>Move (dx, dy) that puts a label box where the plan wants it.</summary>
        public static double[] Move(FaceLabel f, PaperBox box)
        {
            double dx = f.AlignX < 0 ? f.X - box.MaxX : f.AlignX > 0 ? f.X - box.MinX : f.X - (box.MinX + box.MaxX) / 2.0;
            double dy = f.AlignY < 0 ? f.Y - box.MaxY : f.AlignY > 0 ? f.Y - box.MinY : f.Y - (box.MinY + box.MaxY) / 2.0;
            return new[] { dx, dy };
        }
    }

    /// <summary>
    /// Text heights (paper mm) measured on Rev 2 W10-78 page 2 printed 1:1: every dimension, chain tag and callout
    /// 9 pt, elevation caption and section letters 12 pt, cut-view captions 11.25 pt, scale line 7.5 pt. Our 1.8 mm
    /// prints 6.8 pt (3.78 pt a mm), so 9 pt is 2.4 mm. The firm preset SP_REBAR_DIMProp_RT_Tag says 1.8; Rev 2 is
    /// the benchmark.
    /// </summary>
    public static class TextRules
    {
        public const double AnnotationMm = 2.4;
        public const double CaptionMm = 3.2;
        public const double CutCaptionMm = 3.0;
        public const double ScaleLineMm = 2.0;
        public const double SectionLetterMm = 3.2;
        /// <summary>Heights closer than this count as the same.</summary>
        public const double Tolerance = 0.05;
        /// <summary>Old annotation height (the macro presets), for scaling label boxes in a dry run.</summary>
        public const double OldAnnotationMm = 1.8;

        /// <summary>
        /// Printed width (mm) of <paramref name="text"/> in Arial at the annotation height, from Arial advance widths
        /// (em units; the text height is the cap height, 0.716 em). W10-78 PDF: "10M - 2460" 16.2 mm (16.3 here),
        /// "RB10M 0072" 18.7 mm (19.5 here).
        /// </summary>
        public static double TextWidth(string text)
        {
            double em = 0;
            foreach (char c in text ?? "")
            {
                if (c >= '0' && c <= '9') em += 0.556;
                else if (c == ' ') em += 0.278;
                else if (c == '-') em += 0.333;
                else if (c == '.' || c == ',') em += 0.278;
                else if (c == 'M') em += 0.833;
                else if (c == 'R' || c == '&') em += 0.722;
                else if (char.IsUpper(c)) em += 0.667;
                else em += 0.5;
            }
            // 0.98: Tekla prints Arial slightly narrower than the font metrics (fits both W10-78 labels within 0.4 mm).
            return em * AnnotationMm / 0.716 * 0.98;
        }

        /// <summary>
        /// Box width of a framed callout whose longest line is <paramref name="line"/>: text plus 2 mm frame and margins.
        /// Gives the boxes Tekla reported before the 2026-12-09 restart: RB10M 0072 21.1, 10M - 600 16.8.
        /// </summary>
        public static double LabelWidth(string line) => TextWidth(line) + 2.0;

        /// <summary>
        /// Box height of a callout with <paramref name="lines"/> lines: 1.5 x the text height per line plus 1.1 mm frame.
        /// Two lines give 8.3 mm, the height Tekla reported before the 2026-12-09 restart (after it: 11).
        /// </summary>
        public static double LabelHeight(int lines) => lines * AnnotationMm * 1.5 + 1.1;

        public static bool Same(double height, double want) => Math.Abs(height - want) <= Tolerance;

        /// <summary>Caption line height: the first caption line (view name) on the elevation or a cut view, or the scale line.</summary>
        public static double Caption(bool elevation, bool scaleLine) => scaleLine ? ScaleLineMm : elevation ? CaptionMm : CutCaptionMm;
    }

    /// <summary>Callout and chain tag text rules from Rev 2 W10-78.</summary>
    public static class TagRules
    {
        /// <summary>Two bars of a bent mark this far apart in depth (model mm) sit one on each face.</summary>
        public const double FaceGapMm = 20.0;
        /// <summary>Rev 2 puts a jamb edge chain this far (paper mm) outside the outermost chain on that side.</summary>
        public const double JambChainGap = 10.0;

        /// <summary>
        /// Where a bar chain inside the wall goes (paper mm, view x): <see cref="JambChainGap"/> past the outermost bar
        /// chain on its side, or the first side slot (<paramref name="firstSlot"/> off the edge) when that side has no
        /// bar chain. Outline dimensions do not count: on W10-78 the right height dimension sits 6 mm off the wall and the
        /// callouts sit past it, so 10 mm past that dimension put 0073 over three callouts (real run 2026-12-07 18:41).
        /// </summary>
        public static double JambTarget(int side, double edge, IList<double> outsideBarLines, double firstSlot)
        {
            if (outsideBarLines == null || outsideBarLines.Count == 0) return edge + side * firstSlot;
            double outer = side < 0 ? outsideBarLines.Min() : outsideBarLines.Max();
            return outer + side * JambChainGap;
        }
        /// <summary>Outline dimensions sit this far (paper mm) past the outermost bar chain on their side, then stack at the same pitch.</summary>
        public const double OutlineGap = 10.0;

        /// <summary>
        /// Line (paper mm, view axis) for the <paramref name="order"/>-th outline dimension (0 = nearest the wall) on a
        /// side with bar chains at <paramref name="barLines"/>: <see cref="OutlineGap"/> past the outermost, then stacked.
        /// </summary>
        public static double OutlineTarget(int side, IList<double> barLines, int order)
        {
            double outer = side < 0 ? barLines.Min() : barLines.Max();
            return outer + side * OutlineGap * (order + 1);
        }

        /// <summary>
        /// A count written as text in a chain tag: "5 x" or "x , 4 x". Returns {text before the number, text after it}
        /// (for example {"x , ", " x"}), or null when the text is not a count.
        /// </summary>
        public static string[] CountText(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(value, @"^(.*?)(\d+)(\s*x)\s*$");
            return m.Success ? new[] { m.Groups[1].Value, m.Groups[3].Value } : null;
        }

        /// <summary>A chain's first or last number prints outside a short end space: room for it (paper mm).</summary>
        public const double ChainEndText = 4.0;

        /// <summary>Rev 2 prints "T. & B." instead of "x 2" when a bent mark has exactly one bar on each face.</summary>
        public static bool TopAndBottom(IList<double> shapeDepths)
        {
            return shapeDepths != null && shapeDepths.Count == 2 && Math.Abs(shapeDepths[0] - shapeDepths[1]) >= FaceGapMm;
        }

        /// <summary>Rev 2 END view count tag: "5 x".</summary>
        public static string CountTag(int n) => n.ToString(CultureInfo.InvariantCulture) + " x";
    }
}
