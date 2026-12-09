using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TeklaExtractor.Services
{
    /// <summary>One bar set as drawn in one view. Shapes are bar polylines in view coordinates (x, y, z).</summary>
    public sealed class PlanBar
    {
        public int Id;
        public string Position = "";
        public string Size = "";
        public List<double[][]> Shapes = new List<double[][]>();
    }

    /// <summary>One dimension set: its points (view x, y) and the bars Tekla links it to.</summary>
    public sealed class PlanSet
    {
        public int Index;
        public List<double[]> Points = new List<double[]>();
        public List<int> BarIds = new List<int>();
        /// <summary>Up direction (x, y) and distance of the dimension line, from its first dimension. Null when unknown.</summary>
        public double[] Up;
        public double Distance;
    }

    /// <summary>A mark in a view and the bars Tekla links it to.</summary>
    public sealed class PlanMark
    {
        public List<int> BarIds = new List<int>();
    }

    /// <summary>A dimension chain to create: points in view coordinates, up direction and distance (view units).</summary>
    public sealed class ChainSpec
    {
        public List<double[]> Points = new List<double[]>();
        public double[] Up;
        public double Distance;
        public string Side = "";
    }

    public sealed class PlanView
    {
        public string Name = "";
        public string Type = "";
        public double Scale;
        public List<PlanSet> Sets = new List<PlanSet>();
        public List<PlanBar> Bars = new List<PlanBar>();
        public List<PlanMark> Marks = new List<PlanMark>();
    }

    public sealed class PlanAction
    {
        public string View = "";
        public string Action = "";
        public string What = "";
        public string Why = "";
        public int SetIndex = -1;
        public int BarId;
        public string Label = "";
    }

    /// <summary>
    /// Decides what to keep, delete, add or review on a placing page. Uses only bar shapes, sizes and positions,
    /// never mark numbers or wall names. No Tekla calls, so it is tested offline on a saved page report.
    /// </summary>
    public static class PlacingPlanRules
    {
        public const string Keep = "KEEP";
        public const string Delete = "DELETE";
        public const string Review = "REVIEW";
        public const string Leave = "LEAVE";
        public const string AddChain = "ADD-CHAIN";
        public const string AddEdgeChain = "ADD-EDGE-CHAIN";
        public const string AddCallout = "ADD-CALLOUT";
        public const string SetScale = "SET-SCALE";

        /// <summary>Bars running into the view: |z| of the bar direction at least this.</summary>
        private const double IntoView = 0.95;
        /// <summary>Bars lying in the view plane: |z| at most this.</summary>
        private const double InPlane = 0.05;
        /// <summary>Bent bars that wrap through the wall thickness measure 140 mm or more; flat ones 0.</summary>
        private const double WrapMm = 50.0;
        private const double HeavyDiameter = 20.0;

        public static List<PlanAction> Build(IList<PlanView> views)
        {
            var actions = new List<PlanAction>();
            PlanView front = views.FirstOrDefault(v => v.Type == "FrontView");
            bool combined = views.Any(v => v.Type == "SectionView" && v.Sets.Count > 0);
            foreach (PlanView v in views)
            {
                if (front != null && v != front && v.Scale > 0 && Math.Abs(v.Scale - front.Scale) > 0.01)
                    actions.Add(new PlanAction
                    {
                        View = Name(v), Action = SetScale,
                        What = "1:" + Text(v.Scale) + " to 1:" + Text(front.Scale),
                        Why = "every view on the page uses the elevation scale"
                    });
                if (v == front) PlanFront(v, combined, actions);
                else PlanCutView(v, actions);
            }
            return actions;
        }

        private static void PlanCutView(PlanView v, List<PlanAction> actions)
        {
            var bars = v.Bars.ToDictionary(b => b.Id);
            var chained = new HashSet<int>();
            Dictionary<int, string> faceDuplicates = FaceDuplicates(v);
            foreach (PlanSet s in v.Sets)
            {
                if (s.BarIds.Count == 0)
                {
                    actions.Add(new PlanAction { View = Name(v), Action = Leave, SetIndex = s.Index, What = "set " + s.Index + " " + Spacing(s), Why = "not linked to a bar (outline dimension)" });
                    continue;
                }
                if (s.BarIds.Count != 1 || !bars.ContainsKey(s.BarIds[0]))
                {
                    actions.Add(new PlanAction { View = Name(v), Action = Review, SetIndex = s.Index, What = "set " + s.Index, Why = "linked to " + s.BarIds.Count + " bars" });
                    continue;
                }
                PlanBar bar = bars[s.BarIds[0]];
                chained.Add(bar.Id);
                double z = DepthShare(bar);
                string what = "set " + s.Index + " " + Describe(bar) + " " + Spacing(s);
                if (!IsStraight(bar))
                    actions.Add(new PlanAction { View = Name(v), Action = Review, SetIndex = s.Index, BarId = bar.Id, What = what, Why = "bent bar" });
                else if (z >= IntoView && faceDuplicates.TryGetValue(bar.Id, out string dup))
                    actions.Add(new PlanAction { View = Name(v), Action = Delete, SetIndex = s.Index, BarId = bar.Id, What = what, Why = dup });
                else if (z >= IntoView)
                    actions.Add(new PlanAction { View = Name(v), Action = Keep, SetIndex = s.Index, BarId = bar.Id, What = what, Why = "bars run into this view" });
                else if (z <= InPlane)
                    actions.Add(new PlanAction { View = Name(v), Action = Delete, SetIndex = s.Index, BarId = bar.Id, What = what, Why = "bars lie flat in this view" });
                else
                    actions.Add(new PlanAction { View = Name(v), Action = Review, SetIndex = s.Index, BarId = bar.Id, What = what, Why = "bars are at an angle (z=" + z.ToString("0.00", CultureInfo.InvariantCulture) + ")" });
            }
            foreach (PlanBar bar in v.Bars.Where(b => IsStraight(b) && DepthShare(b) >= IntoView && !chained.Contains(b.Id) && !faceDuplicates.ContainsKey(b.Id)))
                actions.Add(new PlanAction
                {
                    View = Name(v), Action = AddChain, BarId = bar.Id, What = Describe(bar),
                    Why = "bars run into this view but have no chain", Label = Size(bar) + " - " + Length(bar)
                });
        }

        /// <summary>Two marks count as the same wall span when both ends along the wall agree within this (model mm).</summary>
        public const double FaceSpanTolerance = 5.0;

        /// <summary>
        /// Cut views: bars whose chain Rev 2 leaves out (W10-78 A-A, 2026-12-08). When two marks each have one bar on
        /// both faces over the same wall span (both ends within <see cref="FaceSpanTolerance"/>), Rev 2 dimensions one
        /// mark per face: 0153 (15M-1990) on +x and 0133 (10M-1990) on -x, not both on both. The first mark, by
        /// diameter, then length (both largest first), then position mark, keeps its +face bar; the second keeps its
        /// -face bar. Three or more such marks are left alone. Faces are the sides of the wall's thin direction
        /// (the outline box's shorter side). Returns bar id to the reason.
        /// </summary>
        public static Dictionary<int, string> FaceDuplicates(PlanView v)
        {
            var result = new Dictionary<int, string>();
            double[] ob = OutlineBox(v);
            if (ob == null) return result;
            int across = ob[1] - ob[0] <= ob[3] - ob[2] ? 0 : 1;
            List<PlanBar> into = v.Bars.Where(b => IsStraight(b) && DepthShare(b) >= IntoView && b.Shapes.Count > 0).ToList();
            if (into.Count == 0) return result;
            double Across(PlanBar b) => b.Shapes.SelectMany(sh => sh).Average(p => p[across]);
            // Middle of the bar layers (A-A W10-78: bars at x -76.7 and +76.7, outline set -127..25).
            double mid = (into.Min(Across) + into.Max(Across)) / 2.0;
            int Face(PlanBar b)
            {
                double c = Across(b);
                return Math.Abs(c - mid) < 1.0 ? 0 : Math.Sign(c - mid);
            }
            var marks = new List<Tuple<string, PlanBar, PlanBar, double, double>>();
            foreach (IGrouping<string, PlanBar> g in into.GroupBy(b => b.Position ?? "", StringComparer.Ordinal))
            {
                List<PlanBar> plus = g.Where(b => Face(b) > 0).ToList(), minus = g.Where(b => Face(b) < 0).ToList();
                if (plus.Count != 1 || minus.Count != 1 || g.Count() != 2) continue;
                List<double> zs = g.SelectMany(b => b.Shapes).SelectMany(sh => sh).Select(p => p.Length > 2 ? p[2] : 0.0).ToList();
                marks.Add(Tuple.Create(g.Key, plus[0], minus[0], zs.Min(), zs.Max()));
            }
            bool Same(Tuple<string, PlanBar, PlanBar, double, double> a, Tuple<string, PlanBar, PlanBar, double, double> b)
                => Math.Abs(a.Item4 - b.Item4) <= FaceSpanTolerance && Math.Abs(a.Item5 - b.Item5) <= FaceSpanTolerance;
            foreach (var m in marks)
            {
                List<Tuple<string, PlanBar, PlanBar, double, double>> group = marks.Where(o => Same(m, o)).ToList();
                if (group.Count != 2) continue;
                List<Tuple<string, PlanBar, PlanBar, double, double>> order = group
                    .OrderByDescending(o => Diameter(o.Item2)).ThenByDescending(o => Length(o.Item2)).ThenBy(o => o.Item1, StringComparer.Ordinal).ToList();
                string pair = order[0].Item1 + " / " + order[1].Item1;
                if (m == order[0]) result[m.Item3.Id] = "same wall span as " + pair + " on both faces: one mark per face, this one on the + face only";
                else result[m.Item2.Id] = "same wall span as " + pair + " on both faces: one mark per face, this one on the - face only";
            }
            return result;
        }

        private static void PlanFront(PlanView v, bool combined, List<PlanAction> actions)
        {
            var chainedBars = new HashSet<int>();
            foreach (PlanSet s in v.Sets)
            {
                PlanBar own = s.BarIds.Count == 1 ? v.Bars.FirstOrDefault(b => b.Id == s.BarIds[0]) : null;
                bool edge = own != null && IsEdgeBar(own);
                if (edge) chainedBars.Add(own.Id);
                actions.Add(new PlanAction
                {
                    View = Name(v), Action = s.BarIds.Count == 0 ? Leave : (edge ? Keep : Review), SetIndex = s.Index, BarId = own?.Id ?? 0,
                    What = "set " + s.Index + " " + (own != null ? Describe(own) + " " : "") + Spacing(s),
                    Why = s.BarIds.Count == 0 ? "not linked to a bar (outline dimension)" : (edge ? "edge chain of a bent bar that wraps through the wall" : "existing bar chain on the elevation")
                });
            }
            var markedBars = new HashSet<int>(v.Marks.Where(m => m.BarIds.Count == 1).Select(m => m.BarIds[0]));
            List<double[]> all = v.Bars.SelectMany(b => b.Shapes).SelectMany(p => p).ToList();
            if (all.Count == 0) return;
            double minX = all.Min(p => p[0]), maxX = all.Max(p => p[0]), minY = all.Min(p => p[1]), maxY = all.Max(p => p[1]);
            double spanX = Math.Max(1.0, maxX - minX), spanY = Math.Max(1.0, maxY - minY);
            var called = new List<Tuple<string, double, double>>();
            foreach (PlanBar bar in v.Bars.OrderBy(b => b.Id))
            {
                double[] c = Centre(bar);
                bool heavy = Diameter(bar) >= HeavyDiameter;
                if (!IsStraight(bar))
                {
                    if (IsEdgeBar(bar) && chainedBars.Contains(bar.Id)) continue;
                    if (!IsEdgeBar(bar) && markedBars.Contains(bar.Id))
                    {
                        actions.Add(new PlanAction { View = Name(v), Action = Keep, BarId = bar.Id, What = Describe(bar), Why = "callout already on the bar" });
                        continue;
                    }
                    if (IsEdgeBar(bar))
                        actions.Add(new PlanAction
                        {
                            View = Name(v), Action = AddEdgeChain, BarId = bar.Id, What = Describe(bar),
                            Why = "bent bar that wraps through the wall", Label = bar.Position + " / x , " + bar.Shapes.Count + " x"
                        });
                    else
                        actions.Add(new PlanAction
                        {
                            View = Name(v), Action = AddCallout, BarId = bar.Id, What = Describe(bar),
                            Why = heavy ? "heavy bar" : "bent bar lying flat in the wall face",
                            Label = bar.Position + " / x " + bar.Shapes.Count
                        });
                    continue;
                }
                double[] d = Direction(bar);
                double dx = Math.Abs(d[0]), dy = Math.Abs(d[1]), length = Length(bar);
                string why = null;
                if (heavy) why = "heavy bar";
                else if (Math.Min(dx, dy) > 0.3 * Math.Max(1e-9, Math.Sqrt(dx * dx + dy * dy))) why = "diagonal bar";
                else if (combined && dx >= dy && bar.Shapes.Count <= 2 && length >= 280.0 && length <= spanX * 0.4) why = "short local bar along the wall";
                else if (combined && dy > dx && bar.Shapes.Count == 1 && length >= 280.0 && length <= spanY * 0.75) why = "single local upright bar";
                else if (!combined && Diameter(bar) == 10 && length >= 280.0 && length < 450.0) why = "short 10M bar";
                if (why == null) continue;
                string key = Size(bar) + "-" + Length(bar).ToString(CultureInfo.InvariantCulture);
                if (called.Any(t => t.Item1 == key && Math.Abs(t.Item2 - c[0]) < 30.0 && Math.Abs(t.Item3 - c[1]) < 30.0))
                    continue; // the twin set on the other face shares this callout
                called.Add(Tuple.Create(key, c[0], c[1]));
                // A callout on either face's set counts for the pair.
                PlanBar twin = v.Bars.FirstOrDefault(b => b.Id != bar.Id && IsStraight(b) && Size(b) + "-" + Length(b).ToString(CultureInfo.InvariantCulture) == key
                    && Math.Abs(Centre(b)[0] - c[0]) < 30.0 && Math.Abs(Centre(b)[1] - c[1]) < 30.0);
                if (markedBars.Contains(bar.Id) || (twin != null && markedBars.Contains(twin.Id)))
                {
                    actions.Add(new PlanAction { View = Name(v), Action = Keep, BarId = bar.Id, What = Describe(bar), Why = "callout already on the bar" });
                    continue;
                }
                actions.Add(new PlanAction
                {
                    View = Name(v), Action = AddCallout, BarId = bar.Id, What = Describe(bar), Why = why,
                    Label = heavy ? bar.Position + " / x " + bar.Shapes.Count : Size(bar) + " - " + Length(bar) + " / T. & B."
                });
            }
        }

        /// <summary>
        /// Sets run 1 deletes: DELETE, plus cut-view sets whose bars are at an angle (decision of 2026-12-02:
        /// Rev 2 shows those bars as elevation callouts only). Never KEEP, LEAVE or anything on the elevation.
        /// </summary>
        public static List<PlanAction> Run1Deletes(IEnumerable<PlanAction> plan)
        {
            return plan.Where(a => a.SetIndex >= 0 && !a.View.Contains("[FrontView]")
                && (a.Action == Delete || (a.Action == Review && a.Why.StartsWith("bars are at an angle", StringComparison.Ordinal))))
                .ToList();
        }

        /// <summary>Bent bar under 20M that wraps through the wall thickness: gets an edge chain on the elevation.</summary>
        public static bool IsEdgeBar(PlanBar b)
        {
            return !IsStraight(b) && Diameter(b) < HeavyDiameter && ThicknessSpan(b) >= WrapMm;
        }

        /// <summary>Outline extents (minX, maxX, minY, maxY) from the dimension sets that are not linked to a bar.</summary>
        public static double[] OutlineBox(PlanView v)
        {
            List<double[]> pts = v.Sets.Where(s => s.BarIds.Count == 0).SelectMany(s => s.Points).ToList();
            // One outline dimension gives its own direction only; the caller uses the matching extent.
            if (pts.Count < 2) return null;
            return new[] { pts.Min(p => p[0]), pts.Max(p => p[0]), pts.Min(p => p[1]), pts.Max(p => p[1]) };
        }

        /// <summary>
        /// Edge chains for the elevation: one per wrapping bent bar set, through every bar centre plus both outline
        /// edges, on the side nearest the bars. Chains on one side stack outward, nearest bars first.
        /// Distances are in view units: <paramref name="firstPaper"/> and <paramref name="pitchPaper"/> times the scale.
        /// </summary>
        public static Dictionary<int, ChainSpec> EdgeChains(PlanView v, IEnumerable<int> barIds, double firstTopPaper, double firstOtherPaper, double pitchPaper)
        {
            var result = new Dictionary<int, ChainSpec>();
            double[] box = OutlineBox(v);
            if (box == null) return result;
            double midX = (box[0] + box[1]) / 2.0, midY = (box[2] + box[3]) / 2.0;
            var specs = new List<Tuple<int, ChainSpec, double>>();
            foreach (int id in barIds)
            {
                PlanBar b = v.Bars.FirstOrDefault(x => x.Id == id);
                if (b == null) continue;
                List<double[]> centres = b.Shapes.Select(s => new[] { s.Average(p => p[0]), s.Average(p => p[1]) }).ToList();
                bool alongX = centres.Max(c => c[0]) - centres.Min(c => c[0]) >= centres.Max(c => c[1]) - centres.Min(c => c[1]);
                double across = alongX ? centres.Average(c => c[1]) : centres.Average(c => c[0]);
                var spec = new ChainSpec();
                double edge;
                if (alongX)
                {
                    bool top = across >= midY;
                    spec.Side = top ? "top" : "bottom";
                    spec.Up = new[] { 0.0, top ? 1.0 : -1.0 };
                    edge = top ? box[3] : box[2];
                    spec.Points.Add(new[] { box[0], across });
                    spec.Points.AddRange(centres.Select(c => new[] { c[0], across }));
                    spec.Points.Add(new[] { box[1], across });
                    spec.Points = spec.Points.OrderBy(p => p[0]).ToList();
                }
                else
                {
                    bool right = across >= midX;
                    spec.Side = right ? "right" : "left";
                    spec.Up = new[] { right ? 1.0 : -1.0, 0.0 };
                    edge = right ? box[1] : box[0];
                    spec.Points.Add(new[] { across, box[2] });
                    spec.Points.AddRange(centres.Select(c => new[] { across, c[1] }));
                    spec.Points.Add(new[] { across, box[3] });
                    spec.Points = spec.Points.OrderBy(p => p[1]).ToList();
                }
                specs.Add(Tuple.Create(id, spec, Math.Abs(edge - across)));
            }
            double scale = Math.Max(1.0, v.Scale);
            foreach (var side in specs.GroupBy(s => s.Item2.Side))
            {
                int n = 0;
                foreach (var s in side.OrderBy(s => s.Item3))
                {
                    double first = side.Key == "top" ? firstTopPaper : firstOtherPaper;
                    s.Item2.Distance = s.Item3 + (first + n * pitchPaper) * scale;
                    result[s.Item1] = s.Item2;
                    n++;
                }
            }
            return result;
        }

        /// <summary>
        /// A chain for a bar set that runs into a cut view: its bar points plus the outline ends, placed outside the
        /// existing chains on the same side of the cut.
        /// </summary>
        public static ChainSpec CutChain(PlanView v, int barId, double pitchPaper)
        {
            PlanBar b = v.Bars.FirstOrDefault(x => x.Id == barId);
            double[] box = OutlineBox(v);
            if (b == null || box == null) return null;
            List<double[]> centres = b.Shapes.Select(s => new[] { s.Average(p => p[0]), s.Average(p => p[1]) }).ToList();
            bool vertical = box[3] - box[2] >= box[1] - box[0];
            List<double[]> barPts = v.Bars.SelectMany(x => x.Shapes).SelectMany(s => s).ToList();
            double scale = Math.Max(1.0, v.Scale);
            var spec = new ChainSpec();
            if (vertical)
            {
                double across = centres.Average(c => c[0]);
                double mid = (barPts.Min(p => p[0]) + barPts.Max(p => p[0])) / 2.0;
                bool right = across >= mid;
                spec.Side = right ? "right" : "left";
                spec.Up = new[] { right ? 1.0 : -1.0, 0.0 };
                spec.Points.Add(new[] { across, box[2] });
                spec.Points.AddRange(centres.Select(c => new[] { across, c[1] }));
                spec.Points.Add(new[] { across, box[3] });
                spec.Points = spec.Points.OrderBy(p => p[1]).ToList();
                double outer = across;
                foreach (PlanSet s in v.Sets.Where(s => s.BarIds.Count > 0 && s.Up != null && Math.Abs(s.Up[0]) > 0.9 && (s.Up[0] > 0) == right && s.Points.Count > 0))
                {
                    double line = s.Points.Average(p => p[0]) + s.Up[0] * s.Distance;
                    if (right ? line > outer : line < outer) outer = line;
                }
                spec.Distance = Math.Abs(outer - across) + pitchPaper * scale;
            }
            else
            {
                double across = centres.Average(c => c[1]);
                double mid = (barPts.Min(p => p[1]) + barPts.Max(p => p[1])) / 2.0;
                bool top = across >= mid;
                spec.Side = top ? "top" : "bottom";
                spec.Up = new[] { 0.0, top ? 1.0 : -1.0 };
                spec.Points.Add(new[] { box[0], across });
                spec.Points.AddRange(centres.Select(c => new[] { c[0], across }));
                spec.Points.Add(new[] { box[1], across });
                spec.Points = spec.Points.OrderBy(p => p[0]).ToList();
                double outer = across;
                foreach (PlanSet s in v.Sets.Where(s => s.BarIds.Count > 0 && s.Up != null && Math.Abs(s.Up[1]) > 0.9 && (s.Up[1] > 0) == top && s.Points.Count > 0))
                {
                    double line = s.Points.Average(p => p[1]) + s.Up[1] * s.Distance;
                    if (top ? line > outer : line < outer) outer = line;
                }
                spec.Distance = Math.Abs(outer - across) + pitchPaper * scale;
            }
            return spec;
        }

        /// <summary>
        /// Leader tip for a callout, in view coordinates: the middle of a straight bar, or the middle of a bent
        /// bar's middle leg (the centroid of a U bar is off the bar).
        /// </summary>
        public static double[] CalloutTip(PlanBar b)
        {
            double[][] s = b.Shapes[0];
            if (s.Length == 2) return new[] { (s[0][0] + s[1][0]) / 2.0, (s[0][1] + s[1][1]) / 2.0 };
            double[] m0 = s[s.Length / 2 - 1], m1 = s[s.Length / 2];
            return new[] { (m0[0] + m1[0]) / 2.0, (m0[1] + m1[1]) / 2.0 };
        }

        public static bool IsStraight(PlanBar b)
        {
            return b.Shapes.Count > 0 && b.Shapes.All(s => s.Length == 2);
        }

        /// <summary>|z| share of the first bar's direction: 1 runs into the view, 0 lies in it.</summary>
        public static double DepthShare(PlanBar b)
        {
            double[] d = Direction(b);
            double l = Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
            return l < 1e-9 ? 0.0 : Math.Abs(d[2]) / l;
        }

        private static double[] Direction(PlanBar b)
        {
            double[][] s = b.Shapes[0];
            return new[] { s[s.Length - 1][0] - s[0][0], s[s.Length - 1][1] - s[0][1], s[s.Length - 1][2] - s[0][2] };
        }

        /// <summary>Extent of one bar along the view direction (the wall thickness on the elevation).</summary>
        private static double ThicknessSpan(PlanBar b)
        {
            return b.Shapes[0].Max(p => p[2]) - b.Shapes[0].Min(p => p[2]);
        }

        private static double[] Centre(PlanBar b)
        {
            double[][] s = b.Shapes[0];
            return new[] { s.Average(p => p[0]), s.Average(p => p[1]) };
        }

        /// <summary>Straight length rounded to 10 mm, as in the bar schedule. Bent bars: 0 (not used for them).</summary>
        private static int Length(PlanBar b)
        {
            if (!IsStraight(b)) return 0;
            double[] d = Direction(b);
            return (int)(Math.Round(Math.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]) / 10.0) * 10.0);
        }

        private static int Diameter(PlanBar b)
        {
            Match m = Regex.Match(b.Size ?? "", @"\d+");
            return m.Success ? int.Parse(m.Value, CultureInfo.InvariantCulture) : 0;
        }

        private static string Size(PlanBar b)
        {
            return Diameter(b).ToString(CultureInfo.InvariantCulture) + "M";
        }

        private static string Describe(PlanBar b)
        {
            return b.Position + " " + Size(b) + (IsStraight(b) ? "-" + Length(b) : " bent") + " (" + b.Shapes.Count + " bars, id " + b.Id + ")";
        }

        private static string Spacing(PlanSet s)
        {
            if (s.Points.Count < 2) return "";
            double dx = s.Points.Max(p => p[0]) - s.Points.Min(p => p[0]);
            double dy = s.Points.Max(p => p[1]) - s.Points.Min(p => p[1]);
            int axis = dx >= dy ? 0 : 1;
            List<double> st = s.Points.Select(p => Math.Round(p[axis])).Distinct().OrderBy(x => x).ToList();
            return "[" + string.Join(" ", st.Zip(st.Skip(1), (a, b) => (b - a).ToString("0", CultureInfo.InvariantCulture))) + "]";
        }

        private static string Name(PlanView v)
        {
            return (v.Name.Length > 0 ? v.Name : "(no name)") + " [" + v.Type + "]";
        }

        private static string Text(double v)
        {
            return v.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }
}
