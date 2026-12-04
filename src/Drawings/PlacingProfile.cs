using System;
using System.IO;
using Newtonsoft.Json;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// Per-project settings for the placing page, from config/placing_profile.&lt;name&gt;.json. A new model gets a new
    /// profile, not new code. Missing file or values: the current Paisley constants, with a REVIEW line.
    /// </summary>
    public sealed class PlacingProfile
    {
        public sealed class FrameMargins
        {
            public double Left = 31.2, Right = 31.2, Bottom = 24.2, Top = 24.2, ColumnFromRight = 84.4, TitleTop = 67.2;
        }

        public sealed class TitleFields
        {
            public string DrawnBy = "", Engineer = "", Date = "";
        }

        public string LayoutName = "";
        public FrameMargins Frame = new FrameMargins();
        public TitleFields Title = new TitleFields();

        /// <summary>Where the profile came from, or why the defaults are used.</summary>
        [JsonIgnore] public string Source = "";
        [JsonIgnore] public bool FromFile;

        public SheetFrame SheetFrame(double sheetWidth, double sheetHeight)
        {
            return TeklaExtractor.Services.SheetFrame.FromMargins(sheetWidth, sheetHeight, Frame.Left, Frame.Right, Frame.Bottom, Frame.Top, Frame.ColumnFromRight, Frame.TitleTop);
        }

        /// <summary>Looks in config/ next to the exe, in the current folder, then up from the exe (the repo).</summary>
        public static PlacingProfile Load(string name)
        {
            string file = "placing_profile." + (string.IsNullOrWhiteSpace(name) ? "paisley" : name.Trim()) + ".json";
            foreach (string dir in Candidates())
            {
                string path = Path.Combine(dir, "config", file);
                if (!File.Exists(path)) continue;
                PlacingProfile p = JsonConvert.DeserializeObject<PlacingProfile>(File.ReadAllText(path)) ?? new PlacingProfile();
                if (p.Frame == null) p.Frame = new FrameMargins();
                if (p.Title == null) p.Title = new TitleFields();
                p.Source = path;
                p.FromFile = true;
                return p;
            }
            return new PlacingProfile { Source = file + " not found, built-in frame used" };
        }

        private static System.Collections.Generic.IEnumerable<string> Candidates()
        {
            yield return AppDomain.CurrentDomain.BaseDirectory;
            yield return Directory.GetCurrentDirectory();
            DirectoryInfo d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < 6 && d != null; i++, d = d.Parent) yield return d.FullName;
        }
    }
}
