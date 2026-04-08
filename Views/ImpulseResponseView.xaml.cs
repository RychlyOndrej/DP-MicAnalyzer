using ClosedXML.Excel;
using MicAnalyzer.Helpers;
using MicAnalyzer.Models;
using MicAnalyzer.Services;
using MicAnalyzer.ViewModels;
using ScottPlot;
using System.Windows;
using System.Windows.Controls;

namespace MicAnalyzer.Views;

public partial class ImpulseResponseView : UserControl
{
    private MainViewModel? _vm;
    private DispatcherDebounce? _debounce;

    public ImpulseResponseView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm = DataContext as MainViewModel;
        if (_vm == null) return;

        _debounce = new DispatcherDebounce(TimeSpan.FromMilliseconds(60), DoRefresh);

        SetupPlot();

        _vm.Sessions.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (SessionViewModel s in args.NewItems)
                    WatchSession(s);
            _debounce.Request();
        };

        foreach (var s in _vm.Sessions)
            WatchSession(s);
    }

    private void WatchSession(SessionViewModel s)
    {
        s.PropertyChanged += (_, _) => _debounce!.Request();
        foreach (var a in s.Angles)
            a.PropertyChanged += (_, _) => _debounce!.Request();
        s.Angles.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (AngleMeasurementViewModel a in args.NewItems)
                    a.PropertyChanged += (_, _) => _debounce!.Request();
            _debounce!.Request();
        };
    }

    private void SetupPlot()
    {
        var plt = IrPlot.Plot;
        plt.FigureBackground.Color = new ScottPlot.Color(10, 10, 25);
        plt.DataBackground.Color   = new ScottPlot.Color(15, 15, 35);
        plt.Axes.Bottom.Label.Text = "Time (ms)";
        plt.Axes.Left.Label.Text   = "Amplitude";
        var axisColor = ScottPlot.Color.FromHex("#9BA4B5");
        plt.Axes.Bottom.Label.ForeColor          = axisColor;
        plt.Axes.Left.Label.ForeColor            = axisColor;
        plt.Axes.Bottom.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Left.TickLabelStyle.ForeColor   = axisColor;
        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2A2A4A");
        DarkPlotMenu.Apply(IrPlot);
        IrPlot.Refresh();
    }

    private void DoRefresh()
    {
        if (_vm == null) return;

        var plt = IrPlot.Plot;
        plt.Clear();

        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2A2A4A");
        plt.Grid.MajorLineWidth = 1f;
        plt.Grid.MinorLineColor = ScottPlot.Color.FromHex("#1C1C30");
        plt.Grid.MinorLineWidth = 0.5f;
        plt.Axes.Left.MinorTickStyle.Length  = 0;
        plt.Axes.Right.MinorTickStyle.Length = 0;

        foreach (var session in _vm.Sessions)
        {
            if (!session.IsVisible || !session.IsProcessed) continue;
            var baseColor = SessionPalette.GetScottPlot(session.Session.ColorIndex);

            foreach (var a in session.Angles)
            {
                if (!a.IsSelected || a.Model.Result == null) continue;

                a.Model.Result.EnsureLoaded();
                var result   = a.Model.Result;
                var ir       = result.ImpulseResponse;
                int sr       = result.SampleRate;
                double peakMs = result.IrPeakOffsetMs;

                int samples = ir.Length;
                var xs = new double[samples];
                var ys = new double[samples];
                for (int i = 0; i < samples; i++)
                {
                    xs[i] = i * 1000.0 / sr - peakMs;
                    ys[i] = ir[i];
                }

                double alpha = session.Angles.Count > 10 ? 0.5 : 0.85;
                var scatter = plt.Add.Scatter(xs, ys);
                scatter.LineStyle.Color       = baseColor.WithAlpha((byte)(alpha * 255));
                scatter.LineStyle.Width       = (float)session.LineThickness;
                scatter.LineStyle.Pattern     = SessionPalette.ToScottPlot(session.LinePattern);
                scatter.MarkerStyle.IsVisible = false;
                scatter.LegendText            = $"{session.Name} {a.Label}";
            }
        }

        IrPlot.Refresh();
    }

    // ── Export ──────────────────────────────────────────────────────────────
    /// <summary>
    /// Exports currently rendered impulse-response curves into an Excel workbook.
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
            var ws = wb.Worksheets.Add("ImpulseResponse");

            ws.Cell(1, 1).Value = "Session";
            ws.Cell(1, 2).Value = "AngleDeg";
            ws.Cell(1, 3).Value = "TimeMs";
            ws.Cell(1, 4).Value = "Amplitude";

            int row = 2;

            foreach (var session in _vm.Sessions)
            {
                if (!session.IsVisible || !session.IsProcessed) continue;

                foreach (var angleVm in session.Angles)
                {
                    if (!angleVm.IsSelected || angleVm.Model.Result == null) continue;

                    var result = angleVm.Model.Result;
                    result.EnsureLoaded();
                    touchedResults.Add(result);

                    var ir = result.ImpulseResponse;
                    int sr = result.SampleRate;
                    double peakMs = result.IrPeakOffsetMs;

                    for (int i = 0; i < ir.Length; i++)
                    {
                        ws.Cell(row, 1).Value = session.Name;
                        ws.Cell(row, 2).Value = angleVm.Angle;
                        ws.Cell(row, 3).Value = i * 1000.0 / sr - peakMs;
                        ws.Cell(row, 4).Value = ir[i];
                        row++;
                    }
                }
            }

            if (row == 2)
                throw new InvalidOperationException("No visible processed curves are available for export.");

            ws.Columns(1, 4).AdjustToContents();
            wb.SaveAs(filePath);
        }
        finally
        {
            foreach (var result in touchedResults)
                ResultCache.FreeMemoryIfCached(result);
        }
    }

    public void ExportChart(ExportSettings s)
    {
        var plt = IrPlot.Plot;

        var savedFig    = plt.FigureBackground.Color;
        var savedData   = plt.DataBackground.Color;
        var savedAxisFg = plt.Axes.Left.Label.ForeColor;
        var savedTickFg = plt.Axes.Left.TickLabelStyle.ForeColor;
        var savedGrid   = plt.Grid.MajorLineColor;

        FrequencyResponseView.ApplyExportBackground(plt, s.Background);
        FrequencyResponseView.SavePlotToFile(plt, s);

        plt.FigureBackground.Color = savedFig;
        plt.DataBackground.Color   = savedData;
        if (s.Background == ExportBackground.White)
        {
            plt.Axes.Bottom.Label.ForeColor          = savedAxisFg;
            plt.Axes.Left.Label.ForeColor            = savedAxisFg;
            plt.Axes.Bottom.TickLabelStyle.ForeColor = savedTickFg;
            plt.Axes.Left.TickLabelStyle.ForeColor   = savedTickFg;
            plt.Grid.MajorLineColor                   = savedGrid;
        }
        IrPlot.Refresh();
    }
}
