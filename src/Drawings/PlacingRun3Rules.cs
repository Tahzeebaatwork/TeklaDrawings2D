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

        /// <summary>The current Paisley placing layout (31.2 mm frame). Used when no profile gives the frame.</summary>
        public static SheetFrame PlacingLayout(double sheetWidth, double sheetHeight)
        {
            return FromMargins(sheetWidth, sheetHeight, 31.2, 31.2, 24.2, 24.2, 84.4, 67.2);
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
        /// <summary>The view caption prints under the view.</summary>
        public const double CaptionMm = 8.0;
        /// <summary>Rev 2 leaders run 15-35 mm.</summary>
        public const double MaxLeader = 40.0;
        /// <summary>Clear space between a label and the wall, or a label and the first chain line.</summary>
        public const double LabelClear = 3.0;

        /// <summary>
        /// Pitch of the bar chains in the cut views. A tag stack (framed label on one side of the line, count on the
        /// other) prints about 7 mm wide (W10-78 PDF 2026-12-03). 9 mm made A-A 8.6 mm too wide for the page
        /// (9 chains on one side), so 8 mm: 1 mm clear between tag stacks.
        /// </summary>
        public const double CutChainPitch = 8.0;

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
                if (sv.YOverlaps(e, ViewGap)) lo = Math.Max(lo, e.MaxX + ViewGap - sv.MinX);
                double hi = right - sv.MaxX;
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
}
