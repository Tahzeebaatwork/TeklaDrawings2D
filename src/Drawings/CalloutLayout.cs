using System;
using System.Collections.Generic;
using System.Linq;

namespace TeklaExtractor.Services
{
    public enum CalloutZone
    {
        Above,
        Below,
        /// <summary>Inside <see cref="CalloutItem.Opening"/>; above or below the panel when it does not fit.</summary>
        Opening
    }

    /// <summary>One leader label. All values are paper mm in the view's axes.</summary>
    public sealed class CalloutItem
    {
        public string Label = "";
        public double TipX, TipY;
        public double Width, Height;
        public CalloutZone Zone;
        /// <summary>{minX, maxX, minY, maxY}</summary>
        public double[] Opening;
        /// <summary>Label centre, set by <see cref="CalloutLayout.Arrange"/>.</summary>
        public double X, Y;
    }

    public sealed class CalloutLayoutResult
    {
        public int Overlaps;
        public int LeaderCrossings;
        public int LeadersThroughLabels;
        public double LongestLeader;
        /// <summary>Leaders longer than the limit passed to <see cref="CalloutLayout.Arrange(IList{CalloutItem}, Func{CalloutItem, List{double[]}}, IList{double[]}, double)"/>.</summary>
        public int LongLeaders;
        public bool Clean => Overlaps == 0 && LeaderCrossings == 0 && LeadersThroughLabels == 0;
    }

    /// <summary>Room for a section and its chain rows between the elevation and the BOM. Paper mm, no Tekla calls.</summary>
    public static class SectionFit
    {
        /// <summary>A rotated tag and its quantity reach this far past the outermost chain line.</summary>
        public const double TagMm = 5.0;
        public const double BomGapMm = 3.0;

        /// <summary>
        /// Centred in the free space. When it does not fit, <paramref name="spare"/> is negative and the section
        /// stays clear of the elevation, so it can never cover the wall.
        /// </summary>
        public static double Center(double leftLimit, double bomLeft, double thickness, double leftRows, double rightRows, out double spare)
        {
            double min = leftLimit + TagMm + leftRows + thickness / 2.0;
            double max = bomLeft - BomGapMm - TagMm - rightRows - thickness / 2.0;
            spare = max - min;
            return spare >= 0.0 ? (min + max) / 2.0 : min;
        }
    }

    /// <summary>
    /// Places every callout on a sheet together: short leaders, no overlapping labels, no crossing leaders.
    /// Works from positions and sizes only (no marks, no wall names, no Tekla calls), so it can be tested
    /// offline. The same input always gives the same layout.
    /// </summary>
    public static class CalloutLayout
    {
        private const double Step = 2.0;
        private const double Pad = 0.8;
        private const double OverlapCost = 1000.0;
        private const double ThroughLabelCost = 120.0;
        private const double CrossingCost = 80.0;
        private static readonly double[] RowsAbove = { 10.0, 18.0, 26.0, 34.0 };
        private static readonly double[] RowsBelow = { 12.0, 20.0, 27.0 };

        /// <summary>Leaders longer than this cost extra (set for one Arrange call).</summary>
        [ThreadStatic] private static double leaderLimit;
        private const double LongLeaderCost = 10.0;

        public static CalloutLayoutResult Arrange(IList<CalloutItem> items, double minX, double maxX, double minY, double maxY, IList<double[]> obstacles)
        {
            return Arrange(items, c => Candidates(c, minX, maxX, minY, maxY), obstacles, double.MaxValue);
        }

        /// <summary>
        /// Same search with the caller's label spots (label centres). Every mm a leader runs past
        /// <paramref name="maxLeader"/> costs <see cref="LongLeaderCost"/>.
        /// </summary>
        public static CalloutLayoutResult Arrange(IList<CalloutItem> items, Func<CalloutItem, List<double[]>> spots, IList<double[]> obstacles, double maxLeader)
        {
            int n = items.Count;
            leaderLimit = maxLeader;
            var blocked = obstacles ?? new List<double[]>();
            var candidates = new List<double[]>[n];
            for (int i = 0; i < n; i++)
            {
                candidates[i] = spots(items[i]);
                if (candidates[i] == null || candidates[i].Count == 0)
                    throw new InvalidOperationException("no room for the label " + items[i].Label.Replace("\n", " / "));
            }

            double[][] best = null;
            double bestCost = double.MaxValue;
            foreach (int[] order in StartOrders(items))
            {
                var at = new double[n][];
                foreach (int i in order)
                    at[i] = BestSpot(i, items, candidates, at, blocked);
                Improve(items, candidates, at, blocked);
                double cost = Total(items, at, blocked);
                if (cost < bestCost - 1e-6)
                {
                    bestCost = cost;
                    best = at;
                }
            }
            for (int i = 0; i < n; i++)
            {
                items[i].X = best[i][0];
                items[i].Y = best[i][1];
            }
            return Measure(items, best, blocked);
        }

        /// <summary>Scores labels at given centres (paper mm) with the same metrics as Arrange. Moves nothing.</summary>
        public static CalloutLayoutResult Score(IList<CalloutItem> items, IList<double[]> centres, IList<double[]> obstacles, double maxLeader)
        {
            leaderLimit = maxLeader;
            return Measure(items, centres.ToArray(), obstacles ?? new List<double[]>());
        }

        /// <summary>One number to compare two results: overlaps, then crossings, then long leaders, then the longest.</summary>
        public static double Rank(CalloutLayoutResult r)
        {
            return r.Overlaps * OverlapCost + (r.LeaderCrossings + r.LeadersThroughLabels) * CrossingCost + r.LongLeaders * LongLeaderCost + r.LongestLeader / 100.0;
        }

        private static List<double[]> Candidates(CalloutItem c, double minX, double maxX, double minY, double maxY)
        {
            var spots = new List<double[]>();
            CalloutZone zone = c.Zone;
            if (zone == CalloutZone.Opening)
            {
                if (c.Opening != null)
                {
                    double x0 = c.Opening[0] + c.Width / 2 + 1.0, x1 = c.Opening[1] - c.Width / 2 - 1.0;
                    double y0 = c.Opening[2] + c.Height / 2 + 1.0, y1 = c.Opening[3] - c.Height / 2 - 1.0;
                    for (double y = y0; y <= y1 + 1e-9; y += Step)
                        for (double x = x0; x <= x1 + 1e-9; x += Step)
                            spots.Add(new[] { x, y });
                }
                if (spots.Count > 0) return spots;
                zone = c.TipY >= (minY + maxY) / 2 ? CalloutZone.Above : CalloutZone.Below;
            }
            double left = minX + c.Width / 2, right = maxX - c.Width / 2;
            if (right < left) left = right = (minX + maxX) / 2;
            foreach (double row in zone == CalloutZone.Above ? RowsAbove : RowsBelow)
            {
                double y = zone == CalloutZone.Above ? maxY + row : minY - row;
                for (double x = left; x <= right + 1e-9; x += Step)
                    spots.Add(new[] { x, y });
            }
            return spots;
        }

        private static IEnumerable<int[]> StartOrders(IList<CalloutItem> items)
        {
            int n = items.Count;
            var keys = new Func<CalloutItem, double>[] { c => c.TipX, c => -c.TipX, c => c.TipY, c => -c.TipY };
            foreach (Func<CalloutItem, double> key in keys)
            {
                var order = new int[n];
                for (int i = 0; i < n; i++) order[i] = i;
                Array.Sort(order, (a, b) =>
                {
                    int byKey = key(items[a]).CompareTo(key(items[b]));
                    return byKey != 0 ? byKey : a.CompareTo(b);
                });
                yield return order;
            }
        }

        /// <summary>Moves single labels, then re-places pairs, until nothing gets better.</summary>
        private static void Improve(IList<CalloutItem> items, List<double[]>[] candidates, double[][] at, IList<double[]> blocked)
        {
            int n = items.Count;
            for (int pass = 0; pass < 6; pass++)
            {
                double before = Total(items, at, blocked);
                for (int i = 0; i < n; i++)
                {
                    at[i] = null;
                    at[i] = BestSpot(i, items, candidates, at, blocked);
                }
                for (int i = 0; i < n; i++)
                {
                    for (int j = 0; j < n; j++)
                    {
                        if (i == j) continue;
                        double[] oldI = at[i], oldJ = at[j];
                        double old = PairCost(i, j, items, at, blocked);
                        at[i] = at[j] = null;
                        at[j] = BestSpot(j, items, candidates, at, blocked);
                        at[i] = BestSpot(i, items, candidates, at, blocked);
                        if (PairCost(i, j, items, at, blocked) >= old - 1e-6)
                        {
                            at[i] = oldI;
                            at[j] = oldJ;
                        }
                    }
                }
                if (Total(items, at, blocked) >= before - 1e-6) return;
            }
        }

        /// <summary>Cost of everything that involves i or j. The i-j interaction is counted once.</summary>
        private static double PairCost(int i, int j, IList<CalloutItem> items, double[][] at, IList<double[]> blocked)
        {
            double cost = Cost(i, at[i], items, at, blocked);
            double[] keep = at[i];
            at[i] = null;
            cost += Cost(j, at[j], items, at, blocked);
            at[i] = keep;
            return cost;
        }

        private static double Total(IList<CalloutItem> items, double[][] at, IList<double[]> blocked)
        {
            double cost = 0;
            var seen = new double[at.Length][];
            for (int i = 0; i < at.Length; i++)
            {
                cost += Cost(i, at[i], items, seen, blocked);
                seen[i] = at[i];
            }
            return cost;
        }

        private static double[] BestSpot(int i, IList<CalloutItem> items, List<double[]>[] candidates, double[][] at, IList<double[]> blocked)
        {
            double[] best = null;
            double bestCost = double.MaxValue;
            foreach (double[] spot in candidates[i])
            {
                double cost = Cost(i, spot, items, at, blocked);
                if (cost >= bestCost) continue;
                bestCost = cost;
                best = spot;
            }
            return best;
        }

        /// <summary>Cost of label i at a spot, against the obstacles and the labels already placed in <paramref name="at"/>.</summary>
        private static double Cost(int i, double[] spot, IList<CalloutItem> items, double[][] at, IList<double[]> blocked)
        {
            CalloutItem c = items[i];
            double[] box = Box(c, spot);
            double[] lead = Leader(c, box);
            double cost = Length(lead);
            if (cost > leaderLimit) cost += (cost - leaderLimit) * LongLeaderCost;
            foreach (double[] b in blocked)
            {
                if (Overlap(box, b)) cost += OverlapCost;
                else if (Crosses(lead, b)) cost += ThroughLabelCost / 4;
            }
            for (int k = 0; k < at.Length; k++)
            {
                if (k == i || at[k] == null) continue;
                double[] otherBox = Box(items[k], at[k]);
                double[] otherLead = Leader(items[k], otherBox);
                if (Overlap(box, otherBox)) cost += OverlapCost;
                if (Crosses(lead, otherBox)) cost += ThroughLabelCost;
                if (Crosses(otherLead, box)) cost += ThroughLabelCost;
                if (SegmentsCross(lead, otherLead)) cost += CrossingCost;
            }
            return cost;
        }

        private static CalloutLayoutResult Measure(IList<CalloutItem> items, double[][] at, IList<double[]> blocked)
        {
            var r = new CalloutLayoutResult();
            for (int i = 0; i < items.Count; i++)
            {
                double[] box = Box(items[i], at[i]);
                double[] lead = Leader(items[i], box);
                r.LongestLeader = Math.Max(r.LongestLeader, Length(lead));
                if (Length(lead) > leaderLimit) r.LongLeaders++;
                foreach (double[] b in blocked)
                    if (Overlap(box, b)) r.Overlaps++;
                for (int k = i + 1; k < items.Count; k++)
                {
                    double[] otherBox = Box(items[k], at[k]);
                    double[] otherLead = Leader(items[k], otherBox);
                    if (Overlap(box, otherBox)) r.Overlaps++;
                    if (Crosses(lead, otherBox)) r.LeadersThroughLabels++;
                    if (Crosses(otherLead, box)) r.LeadersThroughLabels++;
                    if (SegmentsCross(lead, otherLead)) r.LeaderCrossings++;
                }
            }
            return r;
        }

        private static double[] Box(CalloutItem c, double[] at)
        {
            return new[] { at[0] - c.Width / 2, at[0] + c.Width / 2, at[1] - c.Height / 2, at[1] + c.Height / 2 };
        }

        /// <summary>From the point of the box nearest the tip, to the tip: {x0, y0, x1, y1}.</summary>
        private static double[] Leader(CalloutItem c, double[] box)
        {
            double x = Math.Max(box[0], Math.Min(box[1], c.TipX));
            double y = Math.Max(box[2], Math.Min(box[3], c.TipY));
            return new[] { x, y, c.TipX, c.TipY };
        }

        private static double Length(double[] s)
        {
            double dx = s[2] - s[0], dy = s[3] - s[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static bool Overlap(double[] a, double[] b)
        {
            return a[0] < b[1] + Pad && a[1] > b[0] - Pad && a[2] < b[3] + Pad && a[3] > b[2] - Pad;
        }

        private static bool SegmentsCross(double[] a, double[] b)
        {
            double d1 = Side(b, a[0], a[1]), d2 = Side(b, a[2], a[3]);
            double d3 = Side(a, b[0], b[1]), d4 = Side(a, b[2], b[3]);
            return d1 * d2 < 0 && d3 * d4 < 0;
        }

        private static double Side(double[] s, double x, double y)
        {
            return (s[2] - s[0]) * (y - s[1]) - (s[3] - s[1]) * (x - s[0]);
        }

        /// <summary>True when the segment passes through the box (Liang-Barsky clip).</summary>
        private static bool Crosses(double[] s, double[] box)
        {
            double dx = s[2] - s[0], dy = s[3] - s[1], t0 = 0.0, t1 = 1.0;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { s[0] - box[0], box[1] - s[0], s[1] - box[2], box[3] - s[1] };
            for (int i = 0; i < 4; i++)
            {
                if (Math.Abs(p[i]) < 1e-9)
                {
                    if (q[i] <= 0) return false;
                    continue;
                }
                double t = q[i] / p[i];
                if (p[i] < 0) t0 = Math.Max(t0, t);
                else t1 = Math.Min(t1, t);
                if (t0 >= t1) return false;
            }
            return true;
        }
    }
}
