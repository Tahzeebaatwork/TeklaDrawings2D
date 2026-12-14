using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TeklaExtractor.Services
{
    /// <summary>One drawing in Document Manager.</summary>
    public sealed class ListedSheet
    {
        public string Mark = "";
        public string Name = "";
    }

    /// <summary>Checks for --create-only. No Tekla calls, so they can be tested offline.</summary>
    public static class CreateOnlyRules
    {
        /// <summary>Name each page gets from its drawing settings, in page order.</summary>
        public static readonly string[] PageNames = { "HARDWARE PLACING", "REINF. PLACING", "REINF. TABLE" };

        private static readonly string[] ConflictingFlags =
        {
            "--clean-mark", "--delete-existing", "--only-sheet", "--extract-only", "--resume", "--skip-macros",
            "--all", "--full", "--rebar-mesh", "--delete", "--delete-drawing", "--clean", "--native-mark-test", "--placing-audit", "--placing-chains", "--placing-plan", "--placing-run1", "--placing-run2", "--placing-run3", "--probe-selected", "--probe-page", "--placing-cut-test", "--placing-hidden-report", "--placing-tag-test", "--placing-dimmark-test"
        };

        /// <summary>The first option that must not be combined with --create-only, or null.</summary>
        public static string Conflict(IEnumerable<string> args)
        {
            return (args ?? new string[0]).FirstOrDefault(a => ConflictingFlags.Any(
                f => a.Equals(f, StringComparison.OrdinalIgnoreCase) || a.StartsWith(f + "=", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Page number when the sheet belongs to exactly this piece; 0 when it has none; -1 for another piece.</summary>
        public static int PageNumber(string sheetMark, string piece)
        {
            string m = (sheetMark ?? "").Trim().Trim('[', ']').Trim();
            Match match = Regex.Match(m, "^" + Regex.Escape((piece ?? "").Trim()) + @"(?:\s+-\s*(\d+))?$", RegexOptions.IgnoreCase);
            if (!match.Success) return -1;
            return match.Groups[1].Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        }

        public static List<ListedSheet> SheetsOf(IEnumerable<ListedSheet> all, string piece)
        {
            return all.Where(s => PageNumber(s.Mark, piece) >= 0).ToList();
        }

        /// <summary>
        /// Empty when the piece has exactly pages 1..pages with the right names, and every other drawing is
        /// still listed unchanged.
        /// </summary>
        public static List<string> Check(IList<ListedSheet> before, IList<ListedSheet> now, string piece, int pages)
        {
            var problems = new List<string>();
            List<ListedSheet> own = SheetsOf(now, piece);
            if (own.Count != pages)
                problems.Add(piece + " has " + Text(own.Count) + " pages, expected " + Text(pages));
            for (int page = 1; page <= pages; page++)
            {
                List<ListedSheet> match = own.Where(s => PageNumber(s.Mark, piece) == page).ToList();
                if (match.Count != 1)
                    problems.Add("page " + Text(page) + " found " + Text(match.Count) + " times, expected 1");
                else if (match[0].Name.IndexOf(PageNames[page - 1], StringComparison.OrdinalIgnoreCase) < 0)
                    problems.Add("page " + Text(page) + " is '" + match[0].Name + "', expected '" + PageNames[page - 1] + "'");
            }
            List<string> others = Others(before, piece), othersNow = Others(now, piece);
            foreach (string key in othersNow)
            {
                if (!others.Remove(key)) problems.Add("unexpected change in another drawing: " + key);
            }
            foreach (string key in others) problems.Add("another drawing is missing or changed: " + key);
            return problems;
        }

        private static List<string> Others(IEnumerable<ListedSheet> all, string piece)
        {
            return all.Where(s => PageNumber(s.Mark, piece) < 0).Select(s => s.Mark + " '" + s.Name + "'").ToList();
        }

        private static string Text(int n)
        {
            return n.ToString(CultureInfo.InvariantCulture);
        }
    }
}
