// CastUnitBomScanner.cs - Live 3D Model BOM Scan Engine
// Reads the 3D model's Assembly (CastUnit) for the active drawing
// and builds a dictionary of hardware/embed/secondary mark -> quantity + centre points.
// Runs in under 50 ms. Use as a lazy singleton per drawing.

using System;
using System.Collections;
using System.Collections.Generic;
using Tekla.Structures.Drawing;
using Tekla.Structures.Geometry3d;
using TSModel = Tekla.Structures.Model;

namespace TeklaExtractor.Services
{
    public sealed class CastUnitBomScanner
    {
        public sealed class BomEntry
        {
            public string Mark { get; set; }
            public int Quantity { get; set; }
            public string Family { get; set; } // lifter, bracing, coupler, grout, embed, secondary
            public List<Point> Centres { get; set; } = new List<Point>();
        }

        private readonly TSModel.Model _model;

        public CastUnitBomScanner(TSModel.Model model)
        {
            _model = model;
        }

        /// <summary>
        /// Returns mark -> BomEntry for all secondaries in the active CastUnitDrawing.
        /// </summary>
        public IReadOnlyDictionary<string, BomEntry> GetManifest()
        {
            var dh = new DrawingHandler();
            var drawing = dh.GetActiveDrawing() as CastUnitDrawing
                ?? throw new InvalidOperationException("No active CastUnitDrawing found.");

            var asmId = drawing.CastUnitIdentifier
                ?? throw new InvalidOperationException("Drawing has no CastUnitIdentifier.");

            var asm = new TSModel.Assembly { Identifier = asmId };
            if (!asm.Select())
                throw new InvalidOperationException($"Assembly id={asmId.ID} not found in model.");

            var result = new Dictionary<string, BomEntry>(StringComparer.OrdinalIgnoreCase);

            ArrayList secondaries = asm.GetSecondaries();
            if (secondaries != null)
            {
                foreach (object item in secondaries)
                {
                    if (!(item is TSModel.Part part)) continue;

                    // Resolve mark - try ASSEMBLY_POS first, fall back to AssemblyNumber
                    string mark = "";
                    try { part.GetReportProperty("ASSEMBLY_POS", ref mark); } catch { }
                    if (string.IsNullOrWhiteSpace(mark))
                    {
                        try { part.GetUserProperty("ASSEMBLY_POS", ref mark); } catch { }
                    }
                    if (string.IsNullOrWhiteSpace(mark))
                    {
                        try
                        {
                            mark = (part.AssemblyNumber?.Prefix ?? "") +
                                   (part.AssemblyNumber?.StartNumber.ToString() ?? "");
                        }
                        catch { }
                    }

                    if (string.IsNullOrWhiteSpace(mark)) continue;
                    mark = mark.Trim();

                    if (!result.TryGetValue(mark, out var entry))
                    {
                        entry = new BomEntry { Mark = mark, Family = ResolveFamily(mark) };
                        result[mark] = entry;
                    }
                    entry.Quantity++;

                    // Geometric centre from solid bounding box
                    try
                    {
                        var solid = part.GetSolid();
                        if (solid?.MinimumPoint != null && solid.MaximumPoint != null)
                        {
                            entry.Centres.Add(new Point(
                                (solid.MinimumPoint.X + solid.MaximumPoint.X) / 2.0,
                                (solid.MinimumPoint.Y + solid.MaximumPoint.Y) / 2.0,
                                (solid.MinimumPoint.Z + solid.MaximumPoint.Z) / 2.0));
                        }
                    }
                    catch { }
                }
            }

            return result;
        }

        private static string ResolveFamily(string mark)
        {
            string m = (mark ?? "").ToUpperInvariant();
            if (m.Contains("P-205") || m.Contains("LIFT")) return "lifter";
            if (m.Contains("P-300") || m.Contains("BRAC")) return "bracing";
            if (m.Contains("SP15") || m.Contains("SP25") || m.Contains("SP30")) return "coupler";
            if (m.Contains("GT76") || m.Contains("GT75") || m.Contains("GT100")) return "grout";
            if (m.Contains("P-616") || m.Contains("P-602") || m.Contains("EMBED")) return "embed";
            return "secondary";
        }
    }
}
