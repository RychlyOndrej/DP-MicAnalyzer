using ClosedXML.Excel;
using MicAnalyzer.Helpers;
using MicAnalyzer.Models;
using MicAnalyzer.Services;
using MicAnalyzer.ViewModels;
using ScottPlot;
using System.Windows;
using System.Windows.Controls;

namespace MicAnalyzer.Views;

public partial class PhaseView : UserControl
{
    private MainViewModel? _vm;
    private DispatcherDebounce? _debounce;

    public PhaseView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm = DataContext as MainViewModel;
        if (_vm == null) return;

        _debounce = new DispatcherDebounce(TimeSpan.FromMilliseconds(60), DoRefresh);

        SetupPlot(PhasePlot.Plot, "Phase (°)");
        SetupPlot(GdPlot.Plot, "Group Delay (ms)");

        DarkPlotMenu.Apply(PhasePlot);
        DarkPlotMenu.Apply(GdPlot);

        _vm.Sessions.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (SessionViewModel s in args.NewItems)
                    WatchSession(s);
            _debounce.Request();
        };

        _vm.PropertyChanged += (_, a) =>
        {
            if (a.PropertyName is nameof(MainViewModel.FreqMin)
                or nameof(MainViewModel.FreqMax)
                or nameof(MainViewModel.SmoothingOctaves))
                _debounce.Request();
        };

        foreach (var s in _vm.Sessions)
            WatchSession(s);
    }

    private void WatchSession(SessionViewModel s)
    {
        s.PropertyChanged += (_, _) => _debounce!.Request();

        void WatchAngle(AngleMeasurementViewModel a) =>
            a.PropertyChanged += (_, _) => _debounce!.Request();

        foreach (var a in s.Angles) WatchAngle(a);
        s.Angles.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (AngleMeasurementViewModel a in args.NewItems)
                    WatchAngle(a);
            _debounce!.Request();
        };
    }

    private static void SetupPlot(Plot plt, string yLabel)
    {
        plt.FigureBackground.Color = new ScottPlot.Color(10, 10, 25);
        plt.DataBackground.Color   = new ScottPlot.Color(15, 15, 35);
        plt.Axes.Bottom.Label.Text = "Frequency (Hz)";
        plt.Axes.Left.Label.Text   = yLabel;
        var axisColor = ScottPlot.Color.FromHex("#9BA4B5");
        plt.Axes.Bottom.Label.ForeColor          = axisColor;
        plt.Axes.Left.Label.ForeColor            = axisColor;
        plt.Axes.Bottom.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Left.TickLabelStyle.ForeColor   = axisColor;
        ApplyGridStyle(plt);
    }

    private static void ApplyGridStyle(Plot plt)
    {
        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2A2A4A");
        plt.Grid.MajorLineWidth = 1f;
        plt.Grid.MinorLineColor = ScottPlot.Color.FromHex("#1C1C30");
        plt.Grid.MinorLineWidth = 0.5f;
        plt.Axes.Left.MinorTickStyle.Length  = 0;
        plt.Axes.Right.MinorTickStyle.Length = 0;
    }

    private void DoRefresh()
    {
        if (_vm == null) return;

        PhasePlot.Plot.Clear();
        GdPlot.Plot.Clear();

        ApplyGridStyle(PhasePlot.Plot);
        ApplyGridStyle(GdPlot.Plot);

        foreach (var session in _vm.Sessions)
        {
            if (!session.IsVisible || !session.IsProcessed) continue;
            var baseColor = SessionPalette.GetScottPlot(session.Session.ColorIndex);

            foreach (var a in session.Angles)
            {
                if (!a.IsSelected || a.Model.Result == null) continue;

                var result = a.Model.Result;
                result.EnsureLoaded();
                var freqs = result.FrequencyAxis;

                // PhaseDeg: unwrapped phase in degrees, computed in DeconvolutionEngine
                var (xs, phaseDeg) = Filter(freqs, result.PhaseDeg, _vm.FreqMin, _vm.FreqMax);
                var (_, gdYs)      = Filter(freqs, result.GroupDelayMs, _vm.FreqMin, _vm.FreqMax);

                if (xs.Length == 0) continue;

                double[] logXs = new double[xs.Length];
                for (int i = 0; i < xs.Length; i++)
                    logXs[i] = Math.Log10(Math.Max(xs[i], 1e-3));

                var c = baseColor.WithAlpha((byte)(0.75 * 255));

                var ps = PhasePlot.Plot.Add.Scatter(logXs, phaseDeg);
                ps.LineStyle.Color       = c;
                ps.LineStyle.Width       = (float)session.LineThickness;
                ps.LineStyle.Pattern     = SessionPalette.ToScottPlot(session.LinePattern);
                ps.MarkerStyle.IsVisible = false;
                ps.LegendText            = $"{session.Name} {a.Label}";

                var gs = GdPlot.Plot.Add.Scatter(logXs, gdYs);
                gs.LineStyle.Color       = c;
                gs.LineStyle.Width       = (float)session.LineThickness;
                gs.LineStyle.Pattern     = SessionPalette.ToScottPlot(session.LinePattern);
                gs.MarkerStyle.IsVisible = false;
            }
        }

        var tickPositions = new[]
        {
            Math.Log10(20), Math.Log10(100),
            Math.Log10(1000), Math.Log10(10000), Math.Log10(20000)
        };
        var tickLabels = new[] { "20", "100", "1k", "10k", "20k" };
        double logXMin = Math.Log10(Math.Max(_vm.FreqMin, 1));
        double logXMax = Math.Log10(Math.Max(_vm.FreqMax, 2));

        foreach (var plt in new[] { PhasePlot.Plot, GdPlot.Plot })
        {
            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(tickPositions, tickLabels);
            plt.Axes.SetLimitsX(logXMin, logXMax);
        }

        PhasePlot.Refresh();
        GdPlot.Refresh();
    }

    private static (double[] xs, double[] ys) Filter(
        double[] freqs, double[] vals, double min, double max)
    {
        var xs = new List<double>();
        var ys = new List<double>();
        for (int i = 0; i < freqs.Length; i++)
            if (freqs[i] >= min && freqs[i] <= max) { xs.Add(freqs[i]); ys.Add(vals[i]); }
        return (xs.ToArray(), ys.ToArray());
    }

    // ── Export ──────────────────────────────────────────────────────────────
    /// <summary>
    /// Exports currently rendered phase and group-delay data into an Excel workbook.
    /// </summary>
    public void ExportDataToExcel(string filePath, string metadata)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Output file path is required.", nameof(filePath));
        if (_vm == null)
            throw new InvalidOperationException("View model is not available.");

        var touchedResults = new HashSet<DeconvolutionResult>();

        try
        {
            using var wb = new XLWorkbook();
            FrequencyResponseView.ApplyWorkbookMetadata(wb, metadata);
            var phaseWs = wb.Worksheets.Add("Phase");
            var gdWs = wb.Worksheets.Add("GroupDelay");

            phaseWs.Cell(1, 1).Value = "Session";
            phaseWs.Cell(1, 2).Value = "AngleDeg";
            phaseWs.Cell(1, 3).Value = "FrequencyHz";
            phaseWs.Cell(1, 4).Value = "PhaseDeg";

            gdWs.Cell(1, 1).Value = "Session";
            gdWs.Cell(1, 2).Value = "AngleDeg";
            gdWs.Cell(1, 3).Value = "FrequencyHz";
            gdWs.Cell(1, 4).Value = "GroupDelayMs";

            int phaseRow = 2;
            int gdRow = 2;

            foreach (var session in _vm.Sessions)
            {
                if (!session.IsVisible || !session.IsProcessed) continue;

                foreach (var angleVm in session.Angles)
                {
                    if (!angleVm.IsSelected || angleVm.Model.Result == null) continue;

                    var result = angleVm.Model.Result;
                    result.EnsureLoaded();
                    touchedResults.Add(result);
                    var freqs = result.FrequencyAxis;

                    var (xs, phaseDeg) = Filter(freqs, result.PhaseDeg, _vm.FreqMin, _vm.FreqMax);
                    var (_, gdYs) = Filter(freqs, result.GroupDelayMs, _vm.FreqMin, _vm.FreqMax);

                    for (int i = 0; i < xs.Length; i++)
                    {
                        phaseWs.Cell(phaseRow, 1).Value = session.Name;
                        phaseWs.Cell(phaseRow, 2).Value = angleVm.Angle;
                        phaseWs.Cell(phaseRow, 3).Value = xs[i];
                        phaseWs.Cell(phaseRow, 4).Value = phaseDeg[i];
                        phaseRow++;

                        gdWs.Cell(gdRow, 1).Value = session.Name;
                        gdWs.Cell(gdRow, 2).Value = angleVm.Angle;
                        gdWs.Cell(gdRow, 3).Value = xs[i];
                        gdWs.Cell(gdRow, 4).Value = gdYs[i];
                        gdRow++;
                    }
                }
            }

            if (phaseRow == 2)
                throw new InvalidOperationException("No visible processed curves are available for export.");

            phaseWs.Columns(1, 4).AdjustToContents();
            gdWs.Columns(1, 4).AdjustToContents();
            wb.SaveAs(filePath);
        }
        finally
        {
            foreach (var result in touchedResults)
                ResultCache.FreeMemoryIfCached(result);
        }
    }

    /// <summary>
    /// Exports Phase and Group Delay plots stitched side-by-side into one file.
    /// Uses ScottPlot 5 RenderInMemory API.
    /// </summary>
    public void ExportChart(ExportSettings s)
    {
        // SVG: export each plot as separate file (phase.svg / groupdelay.svg)
        if (s.Format == ExportFormat.Svg)
        {
            string basePath = System.IO.Path.ChangeExtension(s.FilePath, null);
            string phaseSvg = FrequencyResponseView.AddSvgMetadata(
                PhasePlot.Plot.GetSvgXml(s.Width / 2, s.Height), s.Metadata);
            string gdSvg = FrequencyResponseView.AddSvgMetadata(
                GdPlot.Plot.GetSvgXml(s.Width / 2, s.Height), s.Metadata);

            System.IO.File.WriteAllText(basePath + "_phase.svg", phaseSvg, System.Text.Encoding.UTF8);
            System.IO.File.WriteAllText(basePath + "_groupdelay.svg", gdSvg, System.Text.Encoding.UTF8);
            PhasePlot.Refresh();
            GdPlot.Refresh();
            return;
        }

        int halfW = s.Width / 2;

        var phaseBytes = RenderPlotBytes(PhasePlot.Plot, s, halfW,           s.Height);
        var gdBytes    = RenderPlotBytes(GdPlot.Plot,    s, s.Width - halfW, s.Height);

        using var phaseImg = SkiaSharp.SKImage.FromEncodedData(phaseBytes);
        using var gdImg    = SkiaSharp.SKImage.FromEncodedData(gdBytes);

        var info = new SkiaSharp.SKImageInfo(s.Width, s.Height, SkiaSharp.SKColorType.Bgra8888);
        using var surface = SkiaSharp.SKSurface.Create(info);
        var canvas = surface.Canvas;

        if (s.Background == ExportBackground.White)
            canvas.Clear(SkiaSharp.SKColors.White);
        else if (s.Background != ExportBackground.Transparent)
            canvas.Clear(new SkiaSharp.SKColor(10, 10, 25));

        canvas.DrawImage(phaseImg, 0,     0);
        canvas.DrawImage(gdImg,    halfW, 0);

        using var snapshot = surface.Snapshot();
        SkiaSharp.SKEncodedImageFormat skFmt = s.Format == ExportFormat.Jpeg
            ? SkiaSharp.SKEncodedImageFormat.Jpeg
            : SkiaSharp.SKEncodedImageFormat.Png;
        using var data = snapshot.Encode(skFmt, s.Quality);
        FrequencyResponseView.SaveEncodedImageToFile(data.ToArray(), s);

        PhasePlot.Refresh();
        GdPlot.Refresh();
    }

    private static byte[] RenderPlotBytes(ScottPlot.Plot plt, ExportSettings s, int w, int h)
    {
        var savedFig  = plt.FigureBackground.Color;
        var savedData = plt.DataBackground.Color;
        var savedAxis = plt.Axes.Left.Label.ForeColor;
        var savedTick = plt.Axes.Left.TickLabelStyle.ForeColor;
        var savedGrid = plt.Grid.MajorLineColor;

        FrequencyResponseView.ApplyExportBackground(plt, s.Background);
        var readabilitySnap = FrequencyResponseView.ApplyExportReadability(plt, s);

        var info = new SkiaSharp.SKImageInfo(w, h,
            SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        using var surface = SkiaSharp.SKSurface.Create(info);
        plt.Render(surface);
        using var snapshot = surface.Snapshot();

        SkiaSharp.SKEncodedImageFormat skFmt = s.Format == ExportFormat.Jpeg
            ? SkiaSharp.SKEncodedImageFormat.Jpeg
            : SkiaSharp.SKEncodedImageFormat.Png;
        using var data = snapshot.Encode(skFmt, s.Quality);
        var bytes = data.ToArray();

        FrequencyResponseView.RestoreExportReadability(plt, readabilitySnap);

        plt.FigureBackground.Color = savedFig;
        plt.DataBackground.Color   = savedData;
        if (s.Background == ExportBackground.White)
        {
            plt.Axes.Bottom.Label.ForeColor          = savedAxis;
            plt.Axes.Left.Label.ForeColor            = savedAxis;
            plt.Axes.Bottom.TickLabelStyle.ForeColor = savedTick;
            plt.Axes.Left.TickLabelStyle.ForeColor   = savedTick;
            plt.Grid.MajorLineColor                   = savedGrid;
        }

        return bytes;
    }
}
