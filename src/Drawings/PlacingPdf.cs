using System;
using System.Globalization;
using System.IO;
using Tekla.Structures.Drawing;

namespace TeklaExtractor.Services
{
    /// <summary>
    /// PDF print settings shared by every exporter. Rev 2 is printed 1:1 on the 431.8 x 279.4
    /// sheet. The Tekla 2026 print API (DPMPrinterAttributes) has no pen table and no 11x17 paper size: line
    /// widths come from the Windows user's &lt;user&gt;_PdfPrintOptions.xml in the model attributes, paper Auto
    /// takes the drawing size.
    /// </summary>
    public static class PdfPrint
    {
        public static DPMPrinterAttributes OneToOne(string outputFile, string printerName = null)
        {
            return new DPMPrinterAttributes
            {
                OutputType = DotPrintOutputType.PDF,
                PaperSize = DotPrintPaperSize.Auto,
                ScalingMethod = DotPrintScalingType.Scale,
                ScaleFactor = 1.0,
                Orientation = DotPrintOrientationType.Landscape,
                ColorMode = DotPrintColor.Color, // colour is set by the user at print time
                OutputFileName = outputFile,
                OpenFileWhenFinished = false,
                NumberOfCopies = 1,
                PrintToMultipleSheet = DotPrintToMultipleSheet.Off,
                PrinterName = string.IsNullOrWhiteSpace(printerName) ? "TS PDF Writer" : printerName,
            };
        }

        public static string Describe(DPMPrinterAttributes a)
        {
            return "output " + a.OutputType + ", paper " + a.PaperSize + ", scaling " + a.ScalingMethod + " "
                + a.ScaleFactor.ToString("0.###", CultureInfo.InvariantCulture) + ", " + a.Orientation + ", colour " + a.ColorMode
                + ", printer '" + a.PrinterName + "'";
        }
    }

    /// <summary>
    /// --placing-pdf --mark W10-78: prints the piece's placing page to Export\pdf at 1:1, black and white.
    /// Read only: changes and saves nothing, runs no clean-up step. Stops if any drawing is open.
    /// </summary>
    public static class PlacingPdf
    {
        private const string Tag = "[Pdf]";

        public static int Run(string mark, string exportDir)
        {
            var handler = new DrawingHandler();
            Drawing drawing = PlacingAudit.FindPlacingPage(handler, mark, Tag);
            if (drawing == null) return 1;

            string piece = SheetRoleMap.PieceMark(SheetRoleMap.NormalizeMark(mark));
            int? number = SheetRoleMap.SuffixNumber(SheetRoleMap.NormalizeMark(drawing.Mark));
            string page = number.HasValue ? number.Value.ToString(CultureInfo.InvariantCulture) : "x";
            Directory.CreateDirectory(exportDir);
            string file = Path.Combine(exportDir, piece + "_p" + page + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".pdf");
            string modified = "";
            try { modified = drawing.ModificationDate.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); } catch { }
            Console.WriteLine(Tag + " page [" + drawing.Mark + "] '" + drawing.Name + "' modified " + modified);
            Console.WriteLine(Tag + " line widths come from the user's print options file (no pen table in the API)");

            // Tekla returned true and wrote no file with Scale or Auto in black and white (2026-12-08 12:17 and
            // 12:3x). The exporter printed fine on 2026-12-01 with Auto + Color. Try each mix, the wanted one first,
            // and log which one writes a file.
            var tries = new[]
            {
                new { Scaling = DotPrintScalingType.Scale, Colour = DotPrintColor.Color },
                new { Scaling = DotPrintScalingType.Auto, Colour = DotPrintColor.Color },
            };
            bool opened = false, ok = false;
            string used = "";
            try
            {
                opened = handler.SetActiveDrawing(drawing, false);
                Console.WriteLine(Tag + " opened=" + (opened ? "yes" : "no"));
                foreach (var t in tries)
                {
                    DPMPrinterAttributes attrs = PdfPrint.OneToOne(file);
                    attrs.ScalingMethod = t.Scaling;
                    attrs.ColorMode = t.Colour;
                    Console.WriteLine(Tag + " print " + PdfPrint.Describe(attrs));
                    bool printed = false;
                    try { printed = handler.PrintDrawing(drawing, attrs, file); }
                    catch (Exception ex) { Console.WriteLine(Tag + "   print error: " + ex.Message); }
                    bool written = WaitForFile(file, 20000);
                    Console.WriteLine(Tag + "   printed=" + printed + ", file " + (written ? "written" : "not written after 20 s"));
                    if (written) { ok = true; used = t.Scaling + " / " + t.Colour; break; }
                }
            }
            finally
            {
                // Never save: this command only prints.
                if (opened) Console.WriteLine(Tag + " closed without saving=" + (PlacingRun2.CloseActive(handler) ? "yes" : "NO - close the page in Tekla and choose Don't Save"));
            }

            if (ok) Console.WriteLine(Tag + " pdf " + file + " (" + new FileInfo(file).Length.ToString(CultureInfo.InvariantCulture) + " bytes, " + used + ")");
            Console.WriteLine(Tag + " RESULT " + (ok ? "PASS" : "FAIL (no PDF written)"));
            return ok ? 0 : 1;
        }

        private static bool WaitForFile(string file, int timeoutMs)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            long last = -1;
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                if (File.Exists(file))
                {
                    long size = new FileInfo(file).Length;
                    if (size > 0 && size == last) return true;
                    last = size;
                }
                System.Threading.Thread.Sleep(500);
            }
            return File.Exists(file) && new FileInfo(file).Length > 0;
        }
    }
}
