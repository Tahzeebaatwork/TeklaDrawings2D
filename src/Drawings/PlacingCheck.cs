using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TeklaExtractor.Services
{
    /// <summary>What one view holds: dimension sets and the texts this tool prints (tags, quantities, callouts, face names).</summary>
    public sealed class PlacingViewInventory
    {
        public string Name = "";
        public int DimensionSets;
        public int Marks;
        public int QuestionMarks;
        /// <summary>Texts printed twice at the same point.</summary>
        public int StackedTexts;
        public readonly List<string> Texts = new List<string>();
    }

    /// <summary>
    /// Rules that decide whether a placing page may be kept. No Tekla calls, so they can be tested offline.
    /// </summary>
    public static class PlacingCheck
    {
        /// <summary>Distance of the BOM line from the right sheet edge on this template: about 71 mm. 86 is the 345 mm fallback.</summary>
        private const double MinBomColumnMm = 66.0;
        private const double MaxBomColumnMm = 95.0;

        public static bool BomEdgeOk(double edge, double sheetWidth)
        {
            double column = sheetWidth - edge;
            return column >= MinBomColumnMm && column <= MaxBomColumnMm;
        }

        public static string Normalize(string text)
        {
            return Regex.Replace(text ?? "", @"\s+", " ").Trim();
        }

        public static bool IsFaceName(string text)
        {
            return Regex.IsMatch(Normalize(text), @"^(SIDE [A-D]|END \d+)$", RegexOptions.IgnoreCase);
        }

        /// <summary>Bar tag, quantity or callout printed by this tool.</summary>
        public static bool IsBarText(string text)
        {
            string t = Normalize(text);
            return Regex.IsMatch(t, @"^(R[BS])?\d+M\b", RegexOptions.IgnoreCase)
                || Regex.IsMatch(t, @"^x\s*,\s*\d+\s*x$", RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Differences between what was created and what the drawing holds. Empty means they match.
        /// Views are paired by content, because view names can be empty and ids can change when a drawing is reopened.
        /// </summary>
        public static List<string> Compare(IList<PlacingViewInventory> expected, IList<PlacingViewInventory> actual)
        {
            var problems = new List<string>();
            if (expected.Count == 0)
            {
                problems.Add("nothing was recorded as created");
                return problems;
            }
            var pairs = new List<Tuple<int, int, int>>();
            for (int e = 0; e < expected.Count; e++)
                for (int a = 0; a < actual.Count; a++)
                    pairs.Add(Tuple.Create(Difference(expected[e], actual[a]), e, a));
            var match = new int[expected.Count];
            for (int e = 0; e < match.Length; e++) match[e] = -1;
            var used = new HashSet<int>();
            foreach (Tuple<int, int, int> p in pairs.OrderBy(p => p.Item1).ThenBy(p => p.Item2).ThenBy(p => p.Item3))
            {
                if (match[p.Item2] >= 0 || used.Contains(p.Item3)) continue;
                match[p.Item2] = p.Item3;
                used.Add(p.Item3);
            }
            for (int e = 0; e < expected.Count; e++)
            {
                if (match[e] < 0)
                {
                    problems.Add(expected[e].Name + ": view not found");
                    continue;
                }
                Describe(expected[e], actual[match[e]], problems);
            }
            return problems;
        }

        /// <summary>
        /// Differences between two readings of the same page: counts and every text. Positions are not compared,
        /// and view order does not matter. Empty means the same.
        /// </summary>
        public static List<string> StateDiff(IList<PlacingViewInventory> before, IList<PlacingViewInventory> after)
        {
            List<string> b = before.Select(State).ToList();
            var problems = new List<string>();
            foreach (string state in after.Select(State))
            {
                if (!b.Remove(state)) problems.Add("new or changed view: " + Short(state));
            }
            foreach (string state in b) problems.Add("missing or changed view, it was: " + Short(state));
            return problems;
        }

        private static string State(PlacingViewInventory v)
        {
            return v.Name + " dimensionSets=" + v.DimensionSets.ToString(CultureInfo.InvariantCulture)
                + " marks=" + v.Marks.ToString(CultureInfo.InvariantCulture)
                + " stacked=" + v.StackedTexts.ToString(CultureInfo.InvariantCulture)
                + " texts=" + v.Texts.Count.ToString(CultureInfo.InvariantCulture)
                + " | " + string.Join(" | ", v.Texts.Select(Normalize).OrderBy(t => t, StringComparer.Ordinal));
        }

        private static string Short(string state)
        {
            return state.Length <= 160 ? state : state.Substring(0, 160) + "...";
        }

        private static void Describe(PlacingViewInventory want, PlacingViewInventory have, List<string> problems)
        {
            if (want.DimensionSets != have.DimensionSets)
                problems.Add(want.Name + ": dimension sets " + have.DimensionSets.ToString(CultureInfo.InvariantCulture)
                    + ", expected " + want.DimensionSets.ToString(CultureInfo.InvariantCulture));
            if (have.Marks > 0)
                problems.Add(want.Name + ": " + have.Marks.ToString(CultureInfo.InvariantCulture) + " old marks left");
            if (have.QuestionMarks > 0)
                problems.Add(want.Name + ": " + have.QuestionMarks.ToString(CultureInfo.InvariantCulture) + " unresolved '?' texts");
            if (have.StackedTexts > 0)
                problems.Add(want.Name + ": " + have.StackedTexts.ToString(CultureInfo.InvariantCulture) + " texts stacked on a copy");
            Dictionary<string, int> w = Count(want, want), h = Count(have, want);
            foreach (string key in w.Keys.Union(h.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                w.TryGetValue(key, out int nw);
                h.TryGetValue(key, out int nh);
                if (nw != nh)
                    problems.Add(want.Name + ": '" + key + "' x" + nh.ToString(CultureInfo.InvariantCulture)
                        + ", expected x" + nw.ToString(CultureInfo.InvariantCulture));
            }
        }

        private static int Difference(PlacingViewInventory want, PlacingViewInventory have)
        {
            int d = Math.Abs(want.DimensionSets - have.DimensionSets);
            Dictionary<string, int> w = Count(want, want), h = Count(have, want);
            foreach (string key in w.Keys.Union(h.Keys))
            {
                w.TryGetValue(key, out int nw);
                h.TryGetValue(key, out int nh);
                d += Math.Abs(nw - nh);
            }
            return d;
        }

        /// <summary>Face names only count where this tool created some; other views may carry their own.</summary>
        private static Dictionary<string, int> Count(PlacingViewInventory view, PlacingViewInventory want)
        {
            bool faces = want.Texts.Any(IsFaceName);
            var n = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in view.Texts)
            {
                if (!IsBarText(raw) && !(faces && IsFaceName(raw))) continue;
                string key = Normalize(raw);
                n.TryGetValue(key, out int c);
                n[key] = c + 1;
            }
            return n;
        }
    }
}
