using ClosedXML.Excel;
using MicAnalyzer.Helpers;
using MicAnalyzer.Models;
using MicAnalyzer.Services;
using MicAnalyzer.ViewModels;
using ScottPlot;
using ScottPlot.WPF;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MicAnalyzer.Views;

public partial class FrequencyResponseView : UserControl
{
    private MainViewModel? _vm;
    private DispatcherDebounce? _debounce;

    private ScottPlot.Plottables.Crosshair? _crosshair;

    private record FreqCacheKey(
        int ResultId,
        int FreqAxisLen,
        double AppliedSmoothing,
        double FreqMin,
        double FreqMax,
        FrequencyAxisScale AxisScale,
        YAxisMode YAxisMode,
        double SplOffset,
        double DisplayOffset);

    private readonly Dictionary<FreqCacheKey, (double[] xs, double[] ys)> _freqCache = new();

    private bool _axisInitialised;
    private bool _autoScaleOnAxisModeChange;

    public FrequencyResponseView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm = DataContext as MainViewModel;
        if (_vm == null) return;

        _debounce = new DispatcherDebounce(TimeSpan.FromMilliseconds(80), DoRefreshPlot);

        SetupPlot();

        _vm.Sessions.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (SessionViewModel s in args.NewItems)
                    WatchSession(s);
            _freqCache.Clear();
            _debounce.Request();
        };

        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.SmoothingOctaves)
                or nameof(MainViewModel.FreqMin) or nameof(MainViewModel.FreqMax)
                or nameof(MainViewModel.DbMin) or nameof(MainViewModel.DbMax)
                or nameof(MainViewModel.FrequencyAxisScale)
                or nameof(MainViewModel.YAxisMode) or nameof(MainViewModel.SplOffsetDb))
            {
                _freqCache.Clear();
                if (args.PropertyName is nameof(MainViewModel.FreqMin) or nameof(MainViewModel.FreqMax)
                    or nameof(MainViewModel.DbMin) or nameof(MainViewModel.DbMax)
                    or nameof(MainViewModel.FrequencyAxisScale)
                    or nameof(MainViewModel.YAxisMode) or nameof(MainViewModel.SplOffsetDb))
                    _axisInitialised = false;

                if (args.PropertyName == nameof(MainViewModel.FrequencyAxisScale))
                    _autoScaleOnAxisModeChange = true;

                _debounce.Request();
            }
        };

        _vm.PolarFrequencies.CollectionChanged += (_, _) => _debounce.Request();

        foreach (var s in _vm.Sessions)
            WatchSession(s);
    }

    private void SetupPlot()
    {
        var plt = FreqPlot.Plot;

        plt.FigureBackground.Color = new ScottPlot.Color(13, 13, 22);
        plt.DataBackground.Color   = new ScottPlot.Color(10, 10, 20);

        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2A2A4A");
        plt.Grid.MajorLineWidth = 1f;
        plt.Grid.MinorLineWidth = 0f;

        plt.Axes.Left.MinorTickStyle.Length  = 0;
        plt.Axes.Right.MinorTickStyle.Length = 0;

        var axisColor = ScottPlot.Color.FromHex("#9BA4B5");

        plt.Axes.Bottom.Label.Text      = "Frequency (Hz)";
        plt.Axes.Bottom.Label.ForeColor = axisColor;
        plt.Axes.Bottom.Label.FontSize  = 12;
        plt.Axes.Left.Label.Text        = "Level (dB)";
        plt.Axes.Left.Label.ForeColor   = axisColor;
        plt.Axes.Left.Label.FontSize    = 12;

        plt.Axes.Bottom.FrameLineStyle.Color = axisColor;
        plt.Axes.Bottom.FrameLineStyle.Width = 1;
        plt.Axes.Bottom.MajorTickStyle.Color = axisColor;
        plt.Axes.Bottom.MajorTickStyle.Length = 5;
        plt.Axes.Bottom.MinorTickStyle.Color = axisColor;
        plt.Axes.Bottom.MinorTickStyle.Length = 3;
        plt.Axes.Bottom.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Bottom.TickLabelStyle.FontSize  = 11;

        plt.Axes.Left.FrameLineStyle.Color = axisColor;
        plt.Axes.Left.FrameLineStyle.Width = 1;
        plt.Axes.Left.MajorTickStyle.Color = axisColor;
        plt.Axes.Left.MajorTickStyle.Length = 5;
        plt.Axes.Left.MinorTickStyle.Length    = 0;
        plt.Axes.Left.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Left.TickLabelStyle.FontSize  = 11;

        FreqPlot.MouseMove  += FreqPlot_MouseMove;
        FreqPlot.MouseLeave += FreqPlot_MouseLeave;
        FreqPlot.MouseUp    += FreqPlot_MouseUp;
        FreqPlot.MouseWheel += FreqPlot_MouseWheel;

        DarkPlotMenu.Apply(FreqPlot);
        FreqPlot.Refresh();
    }

    private void FreqPlot_MouseMove(object sender, MouseEventArgs e)
    {
        if (_crosshair == null) return;

        var pixel = FreqPlot.GetPlotPixelPosition(e);
        var coords = FreqPlot.Plot.GetCoordinates(pixel.X, pixel.Y);

        _crosshair.IsVisible = true;
        _crosshair.X = coords.X;
        _crosshair.Y = coords.Y;

        bool useLog = _vm?.FrequencyAxisScale != FrequencyAxisScale.Linear;
        double hz = useLog ? Math.Pow(10, coords.X) : coords.X;
        _crosshair.VerticalLine.LabelText = FormatHz(hz);

        string yUnit = _vm?.YAxisMode == YAxisMode.dBSPL ? "dB SPL" : "dBFS";
        _crosshair.HorizontalLine.LabelText = $"{coords.Y:F1} {yUnit}";

        FreqPlot.Refresh();
    }

    private void FreqPlot_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_crosshair == null) return;
        _crosshair.IsVisible = false;
        FreqPlot.Refresh();
    }

    private void FreqPlot_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_vm?.FrequencyAxisScale != FrequencyAxisScale.Log) return;
        UpdateDynamicLogTicksFromCurrentView();
        FreqPlot.Refresh();
    }

    private void FreqPlot_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_vm == null) return;

        var plt = FreqPlot.Plot;
        var limits = plt.Axes.GetLimits();

        double xMin = Math.Min(limits.Left, limits.Right);
        double xMax = Math.Max(limits.Left, limits.Right);
        double yMin = Math.Min(limits.Bottom, limits.Top);
        double yMax = Math.Max(limits.Bottom, limits.Top);

        var pixel = FreqPlot.GetPlotPixelPosition(e);
        var mouse = plt.GetCoordinates(pixel.X, pixel.Y);

        // More aggressive zoom than ScottPlot default and with a smaller minimum span.
        double zoomFactor = e.Delta > 0 ? 0.75 : 1.35;

        double newXMin = mouse.X - (mouse.X - xMin) * zoomFactor;
        double newXMax = mouse.X + (xMax - mouse.X) * zoomFactor;

        const double maxHz = 60000.0;

        if (_vm.FrequencyAxisScale == FrequencyAxisScale.Log)
        {
            // Log axis values are log10(Hz): allow very deep zoom while keeping finite span.
            const double minSpan = 1e-3;
            if ((newXMax - newXMin) < minSpan)
            {
                double mid = (newXMin + newXMax) * 0.5;
                newXMin = mid - minSpan * 0.5;
                newXMax = mid + minSpan * 0.5;
            }

            // Prevent invalid values that would map below 1 Hz on log axis.
            const double minLogHz = 0.0;
            if (newXMin < minLogHz)
            {
                double shift = minLogHz - newXMin;
                newXMin += shift;
                newXMax += shift;
            }

            // Clamp upper visible frequency to 60 kHz.
            double maxLogHz = Math.Log10(maxHz);
            if (newXMax > maxLogHz)
            {
                double shift = newXMax - maxLogHz;
                newXMin -= shift;
                newXMax -= shift;
                if (newXMin < minLogHz)
                {
                    newXMin = minLogHz;
                    newXMax = Math.Max(newXMin + minSpan, Math.Min(maxLogHz, newXMax));
                }
            }
        }
        else
        {
            const double minSpan = 1.0;
            if ((newXMax - newXMin) < minSpan)
            {
                double mid = (newXMin + newXMax) * 0.5;
                newXMin = mid - minSpan * 0.5;
                newXMax = mid + minSpan * 0.5;
            }

            if (newXMin < 0)
            {
                double shift = -newXMin;
                newXMin += shift;
                newXMax += shift;
            }

            // Clamp upper visible frequency to 60 kHz.
            if (newXMax > maxHz)
            {
                double shift = newXMax - maxHz;
                newXMin -= shift;
                newXMax -= shift;
                if (newXMin < 0)
                {
                    newXMin = 0;
                    newXMax = Math.Max(newXMin + minSpan, Math.Min(maxHz, newXMax));
                }
            }
        }

        plt.Axes.SetLimits(newXMin, newXMax, yMin, yMax);

        if (_vm.FrequencyAxisScale == FrequencyAxisScale.Log)
            ApplyDynamicLogTicks(plt, newXMin, newXMax);

        e.Handled = true;
        FreqPlot.Refresh();
    }

    private void UpdateDynamicLogTicksFromCurrentView()
    {
        var limits = FreqPlot.Plot.Axes.GetLimits();
        double xMin = Math.Min(limits.Left, limits.Right);
        double xMax = Math.Max(limits.Left, limits.Right);
        ApplyDynamicLogTicks(FreqPlot.Plot, xMin, xMax);
    }

    private static void ApplyDynamicLogTicks(Plot plt, double xMin, double xMax)
    {
        var (positions, labels) = BuildDynamicLogTicks(xMin, xMax);
        if (positions.Length > 0)
            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericManual(positions, labels);
        else
            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();

        plt.Axes.Bottom.MajorTickStyle.Length = 5;
        plt.Axes.Bottom.MinorTickStyle.Length = 3;
    }

    private static (double[] positions, string[] labels) BuildDynamicLogTicks(double xMin, double xMax)
    {
        if (xMax <= xMin) return ([], []);

        double span = xMax - xMin;
        int[] labeledMultipliers = span switch
        {
            > 2.5 => [1],
            > 1.2 => [1, 2, 5],
            _     => [1, 2, 3, 4, 5, 6, 7, 8, 9],
        };

        int decadeMin = (int)Math.Floor(xMin) - 1;
        int decadeMax = (int)Math.Ceiling(xMax) + 1;

        var positions = new List<double>();
        var labels = new List<string>();

        for (int decade = decadeMin; decade <= decadeMax; decade++)
        {
            double baseHz = Math.Pow(10, decade);
            for (int m = 1; m <= 9; m++)
            {
                double hz = m * baseHz;
                if (hz <= 0 || double.IsInfinity(hz) || double.IsNaN(hz))
                    continue;

                double x = Math.Log10(hz);
                if (x < xMin - 1e-9 || x > xMax + 1e-9)
                    continue;

                positions.Add(x);
                labels.Add(Contains(labeledMultipliers, m) ? FormatTickHz(hz) : string.Empty);
            }
        }

        return (positions.ToArray(), labels.ToArray());
    }

    private static bool Contains(int[] values, int item)
    {
        for (int i = 0; i < values.Length; i++)
            if (values[i] == item) return true;
        return false;
    }

    private static string FormatTickHz(double hz)
    {
        if (hz >= 1_000_000)
        {
            double mhz = hz / 1_000_000.0;
            return mhz >= 100 ? $"{mhz:0}M" : mhz >= 10 ? $"{mhz:0.#}M" : $"{mhz:0.##}M";
        }

        if (hz >= 1_000)
        {
            double khz = hz / 1_000.0;
            return khz >= 100 ? $"{khz:0}k" : khz >= 10 ? $"{khz:0.#}k" : $"{khz:0.##}k";
        }

        return hz >= 10 ? $"{hz:0}" : $"{hz:0.##}";
    }

    internal static double ResolveReadabilityScale(ExportSettings s)
    {
        if (s.ReadabilityScaleOverride is double manual)
            return Math.Clamp(manual, 0.50, 3.00);

        return s.Readability switch
        {
            ExportReadability.Compact => 0.90,
            ExportReadability.Normal  => 1.00,
            ExportReadability.Large   => 1.65,
            _ => Math.Max(s.Width, s.Height) switch
            {
                <= 1280 => 1.00,
                <= 1920 => 1.00,
                <= 2560 => 1.30,
                <= 3200 => 1.50,
                <= 3840 => 1.75,
                _       => 2.00,
            }
        };
    }

    internal readonly record struct PlotReadabilitySnapshot(
        float BottomLabelFontSize,
        float LeftLabelFontSize,
        float BottomTickFontSize,
        float LeftTickFontSize,
        float? LegendFontSize,
        float BottomMajorTickLength,
        float BottomMinorTickLength,
        float LeftMajorTickLength,
        float RightMajorTickLength);

    internal static PlotReadabilitySnapshot ApplyExportReadability(ScottPlot.Plot plt, ExportSettings s)
    {
        var snap = new PlotReadabilitySnapshot(
            plt.Axes.Bottom.Label.FontSize,
            plt.Axes.Left.Label.FontSize,
            plt.Axes.Bottom.TickLabelStyle.FontSize,
            plt.Axes.Left.TickLabelStyle.FontSize,
            plt.Legend.FontSize,
            plt.Axes.Bottom.MajorTickStyle.Length,
            plt.Axes.Bottom.MinorTickStyle.Length,
            plt.Axes.Left.MajorTickStyle.Length,
            plt.Axes.Right.MajorTickStyle.Length);

        float scale = (float)ResolveReadabilityScale(s);

        plt.Axes.Bottom.Label.FontSize          = snap.BottomLabelFontSize * scale;
        plt.Axes.Left.Label.FontSize            = snap.LeftLabelFontSize * scale;
        plt.Axes.Bottom.TickLabelStyle.FontSize = snap.BottomTickFontSize * scale;
        plt.Axes.Left.TickLabelStyle.FontSize   = snap.LeftTickFontSize * scale;
        plt.Legend.FontSize                     = (snap.LegendFontSize ?? 11f) * scale;
        plt.Axes.Bottom.MajorTickStyle.Length   = snap.BottomMajorTickLength * scale;
        plt.Axes.Bottom.MinorTickStyle.Length   = snap.BottomMinorTickLength * scale;
        plt.Axes.Left.MajorTickStyle.Length     = snap.LeftMajorTickLength * scale;
        plt.Axes.Right.MajorTickStyle.Length    = snap.RightMajorTickLength * scale;

        return snap;
    }

    internal static void RestoreExportReadability(ScottPlot.Plot plt, PlotReadabilitySnapshot snap)
    {
        plt.Axes.Bottom.Label.FontSize          = snap.BottomLabelFontSize;
        plt.Axes.Left.Label.FontSize            = snap.LeftLabelFontSize;
        plt.Axes.Bottom.TickLabelStyle.FontSize = snap.BottomTickFontSize;
        plt.Axes.Left.TickLabelStyle.FontSize   = snap.LeftTickFontSize;
        plt.Legend.FontSize                     = snap.LegendFontSize;
        plt.Axes.Bottom.MajorTickStyle.Length   = snap.BottomMajorTickLength;
        plt.Axes.Bottom.MinorTickStyle.Length   = snap.BottomMinorTickLength;
        plt.Axes.Left.MajorTickStyle.Length     = snap.LeftMajorTickLength;
        plt.Axes.Right.MajorTickStyle.Length    = snap.RightMajorTickLength;
    }

    private static string FormatHz(double hz) => hz switch
    {
        >= 1000 => $"{hz / 1000:F2} kHz",
        _       => $"{hz:F1} Hz"
    };

    private static string FormatSmoothing(double oct) => oct switch
    {
        <= 0     => string.Empty,
        < 0.021  => "1/48 oct",
        < 0.043  => "1/24 oct",
        < 0.09   => "1/12 oct",
        < 0.18   => "1/6 oct",
        < 0.4    => "1/3 oct",
        _        => "1/1 oct",
    };

    private void WatchSession(SessionViewModel s)
    {
        s.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(SessionViewModel.IsProcessed)
                or nameof(SessionViewModel.IsVisible)
                or nameof(SessionViewModel.DisplayOffsetDb)
                or nameof(SessionViewModel.ColorIndex)
                or nameof(SessionViewModel.LineThickness)
                or nameof(SessionViewModel.LinePattern))
            {
                _freqCache.Clear();
                _debounce!.Request();
            }
        };

        // Watch existing angles and any added later
        void WatchAngle(AngleMeasurementViewModel a) =>
            a.PropertyChanged += (_, _) => { _freqCache.Clear(); _debounce!.Request(); };

        foreach (var a in s.Angles)
            WatchAngle(a);

        s.Angles.CollectionChanged += (_, args) =>
        {
            if (args.NewItems != null)
                foreach (AngleMeasurementViewModel a in args.NewItems)
                    WatchAngle(a);
            _freqCache.Clear();
            _debounce!.Request();
        };
    }

    public void RefreshPlot()
    {
        _freqCache.Clear();
        _debounce?.Request();
    }

    private void DoRefreshPlot()
    {
        if (_vm == null) return;

        var plt = FreqPlot.Plot;
        plt.Clear();

        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2A2A4A");
        plt.Grid.MajorLineWidth = 1f;
        plt.Grid.MinorLineWidth = 0f;

        var axisColor = ScottPlot.Color.FromHex("#9BA4B5");
        plt.Axes.Bottom.Label.ForeColor          = axisColor;
        plt.Axes.Bottom.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Left.Label.ForeColor            = axisColor;
        plt.Axes.Left.TickLabelStyle.ForeColor   = axisColor;
        plt.Axes.Left.MinorTickStyle.Length      = 0;
        plt.Axes.Left.Label.Text                 = _vm.YAxisLabel;

        bool useLog = _vm.FrequencyAxisScale == FrequencyAxisScale.Log;

        double dataNyquist = 0;
        foreach (var session in _vm.Sessions)
        {
            if (!session.IsProcessed) continue;
            foreach (var a in session.Angles)
            {
                if (a.Model.Result == null) continue;
                a.Model.Result.EnsureLoaded();
                double[] fa = a.Model.Result.FrequencyAxis;
                if (fa.Length > 0 && fa[^1] > dataNyquist)
                    dataNyquist = fa[^1];
            }
        }

        double effectiveFreqMax = dataNyquist > 0
            ? Math.Min(_vm.FreqMax, dataNyquist)
            : _vm.FreqMax;

        double effectiveFreqMin = useLog
            ? Math.Max(_vm.FreqMin, 1.0)
            : Math.Max(_vm.FreqMin, 0.0);

        if (effectiveFreqMax <= effectiveFreqMin)
            effectiveFreqMax = effectiveFreqMin + (useLog ? 1.0 : 10.0);

        bool anyCurve = false;
        foreach (var session in _vm.Sessions)
        {
            if (!session.IsVisible || !session.IsProcessed) continue;

            var baseColor = SessionPalette.GetScottPlot(session.Session.ColorIndex);

            foreach (var angleVm in session.Angles)
            {
                if (!angleVm.IsSelected) continue;
                var result = angleVm.Model.Result;
                if (result == null) continue;

                var cacheKey = new FreqCacheKey(
                    RuntimeHelpers.GetHashCode(result),
                    result.FrequencyAxis.Length,
                    result.AppliedSmoothing,
                    effectiveFreqMin,
                    effectiveFreqMax,
                    _vm.FrequencyAxisScale,
                    _vm.YAxisMode,
                    _vm.SplOffsetDb,
                    session.DisplayOffsetDb);

                if (!_freqCache.TryGetValue(cacheKey, out var cached))
                {
                    result.EnsureLoaded();
                    cached = useLog
                        ? ResampleLogGrid(result.FrequencyAxis, result.MagnitudeDb, effectiveFreqMin, effectiveFreqMax, points: 2000)
                        : ResampleLinearGrid(result.FrequencyAxis, result.MagnitudeDb, effectiveFreqMin, effectiveFreqMax, points: 2000);

                    double totalOffset = (_vm.YAxisMode == YAxisMode.dBSPL ? _vm.SplOffsetDb : 0.0)
                                       + session.DisplayOffsetDb;
                    if (totalOffset != 0.0 && cached.ys.Length > 0)
                    {
                        var shiftedYs = new double[cached.ys.Length];
                        for (int i = 0; i < cached.ys.Length; i++)
                            shiftedYs[i] = cached.ys[i] + totalOffset;
                        cached = (cached.xs, shiftedYs);
                    }

                    if (result.FrequencyAxis.Length > 0)
                        _freqCache[cacheKey] = cached;
                }

                if (cached.xs.Length == 0) continue;

                int total = session.Angles.Count(a => a.IsSelected);
                byte alpha = total > 12 ? (byte)120 : total > 6 ? (byte)170 : (byte)220;

                var scatter = plt.Add.Scatter(cached.xs, cached.ys);
                scatter.LineStyle.Color       = baseColor.WithAlpha(alpha);
                scatter.LineStyle.Width       = (float)session.LineThickness;
                scatter.LineStyle.Pattern     = SessionPalette.ToScottPlot(session.LinePattern);
                scatter.MarkerStyle.IsVisible = false;

                string offsetLabel = session.DisplayOffsetDb != 0
                    ? $" ({session.DisplayOffsetDb:+0.#;-0.#} dB)"
                    : string.Empty;
                string smoothLabel = result.AppliedSmoothing > 0
                    ? $" [{FormatSmoothing(result.AppliedSmoothing)}]"
                    : string.Empty;
                scatter.LegendText = $"{session.Name} {angleVm.Label}{offsetLabel}{smoothLabel}";
                anyCurve = true;
            }
        }

        // ── Frequency marker lines ────────────────────────────────────────────
        var markerColors = new[]
        {
            ScottPlot.Color.FromHex("#FFD700"),
            ScottPlot.Color.FromHex("#FF6B6B"),
            ScottPlot.Color.FromHex("#98FF98"),
            ScottPlot.Color.FromHex("#DDA0DD"),
            ScottPlot.Color.FromHex("#87CEEB"),
        };
        int ci = 0;
        foreach (var pf in _vm.PolarFrequencies)
        {
            if (!pf.IsVisible) continue;
            double markerX = useLog ? Math.Log10(Math.Max(pf.Hz, 1)) : Math.Max(pf.Hz, 0);
            var vline = plt.Add.VerticalLine(markerX);
            vline.LineStyle.Color   = markerColors[ci % markerColors.Length];
            vline.LineStyle.Width   = 1;
            vline.LineStyle.Pattern = ScottPlot.LinePattern.Dashed;
            vline.LegendText        = $"{pf.Hz:F0} Hz";
            ci++;
        }

        double xMin = useLog
            ? Math.Log10(Math.Max(effectiveFreqMin, 1.0))
            : effectiveFreqMin;
        double xMax = useLog
            ? Math.Log10(Math.Max(effectiveFreqMax, effectiveFreqMin + 1.0))
            : effectiveFreqMax;

        if (_autoScaleOnAxisModeChange)
        {
            plt.Axes.AutoScale();
            _axisInitialised = true;
            _autoScaleOnAxisModeChange = false;

            var lim = plt.Axes.GetLimits();
            xMin = Math.Min(lim.Left, lim.Right);
            xMax = Math.Max(lim.Left, lim.Right);
        }
        else if (!_axisInitialised)
        {
            plt.Axes.SetLimitsX(xMin, xMax);
            plt.Axes.SetLimitsY(_vm.DbMin, _vm.DbMax);
            _axisInitialised = true;
        }

        if (useLog)
        {
            double tickMin;
            double tickMax;
            if (_axisInitialised)
            {
                var lim = plt.Axes.GetLimits();
                tickMin = Math.Min(lim.Left, lim.Right);
                tickMax = Math.Max(lim.Left, lim.Right);
            }
            else
            {
                tickMin = xMin;
                tickMax = xMax;
            }

            ApplyDynamicLogTicks(plt, tickMin, tickMax);
        }
        else
        {
            plt.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
            plt.Axes.Bottom.MajorTickStyle.Length = 5;
            plt.Axes.Bottom.MinorTickStyle.Length = 3;
        }

        // ── Legend ────────────────────────────────────────────────────────────
        if (anyCurve)
        {
            plt.Legend.IsVisible       = true;
            plt.Legend.Alignment       = ScottPlot.Alignment.UpperRight;
            plt.Legend.BackgroundColor = ScottPlot.Color.FromHex("#1A1A2E").WithAlpha(220);
            plt.Legend.FontColor       = ScottPlot.Color.FromHex("#EAEAEA");
            plt.Legend.OutlineColor    = ScottPlot.Color.FromHex("#2A2A4A");
            plt.Legend.FontSize        = 11;
        }
        else
        {
            plt.Legend.IsVisible = false;
        }

        RecreateCrosshair();

        FreqPlot.Refresh();
    }

    /// <summary>
    /// Recreates crosshair after plot clear and restores previous position/visibility.
    /// </summary>
    private void RecreateCrosshair()
    {
        var plt = FreqPlot.Plot;
        bool wasVisible = _crosshair?.IsVisible ?? false;
        double cx = _crosshair?.X ?? 0;
        double cy = _crosshair?.Y ?? 0;

        _crosshair = plt.Add.Crosshair(cx, cy);
        _crosshair.IsVisible = wasVisible;
        _crosshair.LineColor   = ScottPlot.Color.FromHex("#FFFFFF").WithAlpha(160);
        _crosshair.LineWidth   = 1;
        _crosshair.LinePattern = ScottPlot.LinePattern.Dashed;
        _crosshair.VerticalLine.LabelStyle.ForeColor         = ScottPlot.Color.FromHex("#FFFFFF");
        _crosshair.HorizontalLine.LabelStyle.ForeColor       = ScottPlot.Color.FromHex("#FFFFFF");
        _crosshair.VerticalLine.LabelStyle.BackgroundColor   = ScottPlot.Color.FromHex("#1A1A2E");
        _crosshair.HorizontalLine.LabelStyle.BackgroundColor = ScottPlot.Color.FromHex("#1A1A2E");
    }

    /// <summary>
    /// Resamples spectrum onto a log-uniform grid.
    /// </summary>
    private static (double[] xs, double[] ys) ResampleLogGrid(
        double[] freqs, double[] magDb,
        double minHz, double maxHz, int points = 2000)
    {
        if (freqs.Length == 0) return ([], []);

        double logMin = Math.Log10(Math.Max(minHz, 1.0));
        double logMax = Math.Log10(Math.Max(maxHz, 2.0));

        var xs = new double[points];
        var ys = new double[points];

        for (int i = 0; i < points; i++)
        {
            double t     = (double)i / (points - 1);
            double logHz = logMin + t * (logMax - logMin);
            double hz    = Math.Pow(10, logHz);

            xs[i] = logHz;
            ys[i] = InterpolateDb(freqs, magDb, hz);
        }

        return (xs, ys);
    }

    /// <summary>
    /// Resamples spectrum onto a linear-frequency grid.
    /// </summary>
    private static (double[] xs, double[] ys) ResampleLinearGrid(
        double[] freqs, double[] magDb,
        double minHz, double maxHz, int points = 2000)
    {
        if (freqs.Length == 0) return ([], []);

        var xs = new double[points];
        var ys = new double[points];

        for (int i = 0; i < points; i++)
        {
            double t = (double)i / (points - 1);
            double hz = minHz + t * (maxHz - minHz);

            xs[i] = hz;
            ys[i] = InterpolateDb(freqs, magDb, hz);
        }

        return (xs, ys);
    }

    /// <summary>
    /// Interpolates magnitude at the target frequency in linear amplitude domain.
    /// </summary>
    private static double InterpolateDb(double[] freqs, double[] magDb, double hz)
    {
        if (freqs.Length == 0) return -200.0;
        if (hz <= freqs[0])  return magDb[0];
        if (hz >= freqs[^1]) return magDb[^1];

        int lo = Array.BinarySearch(freqs, hz);
        if (lo >= 0) return magDb[lo];
        lo = ~lo - 1;
        int hi = lo + 1;

        double t = (hz - freqs[lo]) / (freqs[hi] - freqs[lo]);

        double linLo = Math.Pow(10.0, magDb[lo] / 20.0);
        double linHi = Math.Pow(10.0, magDb[hi] / 20.0);
        double lin   = linLo + t * (linHi - linLo);

        return lin > 1e-12 ? 20.0 * Math.Log10(lin) : -200.0;
    }

    // ── Export ──────────────────────────────────────────────────────────────
    /// <summary>
    /// Exports currently rendered frequency-response data into an Excel workbook.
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
            bool useLog = _vm.FrequencyAxisScale == FrequencyAxisScale.Log;

            double dataNyquist = 0;
            foreach (var session in _vm.Sessions)
            {
                if (!session.IsProcessed) continue;
                foreach (var angle in session.Angles)
                {
                    if (angle.Model.Result == null) continue;
                    angle.Model.Result.EnsureLoaded();
                    touchedResults.Add(angle.Model.Result);
                    double[] fa = angle.Model.Result.FrequencyAxis;
                    if (fa.Length > 0 && fa[^1] > dataNyquist)
                        dataNyquist = fa[^1];
                }
            }

            double effectiveFreqMax = dataNyquist > 0
                ? Math.Min(_vm.FreqMax, dataNyquist)
                : _vm.FreqMax;

            double effectiveFreqMin = useLog
                ? Math.Max(_vm.FreqMin, 1.0)
                : Math.Max(_vm.FreqMin, 0.0);

            if (effectiveFreqMax <= effectiveFreqMin)
                effectiveFreqMax = effectiveFreqMin + (useLog ? 1.0 : 10.0);

            using var wb = new XLWorkbook();
            ApplyWorkbookMetadata(wb, metadata);
            var ws = wb.Worksheets.Add("FrequencyResponse");

            ws.Cell(1, 1).Value = "Session";
            ws.Cell(1, 2).Value = "AngleDeg";
            ws.Cell(1, 3).Value = "FrequencyHz";
            ws.Cell(1, 4).Value = _vm.YAxisMode == YAxisMode.dBSPL ? "LevelDbSPL" : "LevelDbFS";
            ws.Cell(1, 5).Value = "SmoothingOct";

            int row = 2;
            foreach (var session in _vm.Sessions)
            {
                if (!session.IsVisible || !session.IsProcessed) continue;

                foreach (var angleVm in session.Angles)
                {
                    if (!angleVm.IsSelected) continue;
                    var result = angleVm.Model.Result;
                    if (result == null) continue;

                    result.EnsureLoaded();
                    touchedResults.Add(result);
                    var curve = useLog
                        ? ResampleLogGrid(result.FrequencyAxis, result.MagnitudeDb, effectiveFreqMin, effectiveFreqMax, points: 2000)
                        : ResampleLinearGrid(result.FrequencyAxis, result.MagnitudeDb, effectiveFreqMin, effectiveFreqMax, points: 2000);

                    double totalOffset = (_vm.YAxisMode == YAxisMode.dBSPL ? _vm.SplOffsetDb : 0.0)
                                       + session.DisplayOffsetDb;

                    for (int i = 0; i < curve.xs.Length; i++)
                    {
                        double hz = useLog ? Math.Pow(10, curve.xs[i]) : curve.xs[i];
                        ws.Cell(row, 1).Value = session.Name;
                        ws.Cell(row, 2).Value = angleVm.Angle;
                        ws.Cell(row, 3).Value = hz;
                        ws.Cell(row, 4).Value = curve.ys[i] + totalOffset;
                        ws.Cell(row, 5).Value = result.AppliedSmoothing;
                        row++;
                    }
                }
            }

            if (row == 2)
                throw new InvalidOperationException("No visible processed curves are available for export.");

            ws.Columns(1, 5).AdjustToContents();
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
        var plt = FreqPlot.Plot;

        var savedFig  = plt.FigureBackground.Color;
        var savedData = plt.DataBackground.Color;
        var savedAxisFg    = plt.Axes.Left.Label.ForeColor;
        var savedTickFg    = plt.Axes.Left.TickLabelStyle.ForeColor;
        var savedGridMajor = plt.Grid.MajorLineColor;

        ApplyExportBackground(plt, s.Background);

        SavePlotToFile(plt, s);

        // Restore
        plt.FigureBackground.Color = savedFig;
        plt.DataBackground.Color   = savedData;
        if (s.Background == ExportBackground.White)
        {
            plt.Axes.Bottom.Label.ForeColor          = savedAxisFg;
            plt.Axes.Left.Label.ForeColor            = savedAxisFg;
            plt.Axes.Bottom.TickLabelStyle.ForeColor = savedTickFg;
            plt.Axes.Left.TickLabelStyle.ForeColor   = savedTickFg;
            plt.Grid.MajorLineColor                   = savedGridMajor;
        }
        FreqPlot.Refresh();
    }

    internal static void ApplyExportBackground(ScottPlot.Plot plt, ExportBackground bg)
    {
        switch (bg)
        {
            case ExportBackground.White:
                plt.FigureBackground.Color = ScottPlot.Color.FromHex("#FFFFFF");
                plt.DataBackground.Color   = ScottPlot.Color.FromHex("#F8F8F8");
                var dark = ScottPlot.Color.FromHex("#333333");
                var grid = ScottPlot.Color.FromHex("#CCCCCC");
                plt.Axes.Bottom.Label.ForeColor          = dark;
                plt.Axes.Left.Label.ForeColor            = dark;
                plt.Axes.Bottom.TickLabelStyle.ForeColor = dark;
                plt.Axes.Left.TickLabelStyle.ForeColor   = dark;
                plt.Grid.MajorLineColor                   = grid;
                break;
            case ExportBackground.Transparent:
                plt.FigureBackground.Color = new ScottPlot.Color(0, 0, 0, 0);
                plt.DataBackground.Color   = new ScottPlot.Color(0, 0, 0, 0);
                break;
        }
    }

    internal static string AddSvgMetadata(string svg, string metadata)
    {
        if (string.IsNullOrWhiteSpace(svg) || string.IsNullOrWhiteSpace(metadata))
            return svg;

        string escaped = SecurityElement.Escape(metadata) ?? string.Empty;
        string metaNode = $"<metadata>{escaped}</metadata>";

        int insertIndex = svg.IndexOf('>');
        if (insertIndex < 0)
            return svg;

        return svg.Insert(insertIndex + 1, Environment.NewLine + metaNode + Environment.NewLine);
    }

    internal static void SaveEncodedImageToFile(byte[] encodedBytes, ExportSettings s)
    {
        if (s.Format == ExportFormat.Svg)
        {
            File.WriteAllBytes(s.FilePath, encodedBytes);
            return;
        }

        BitmapFrame frame;
        using (var ms = new MemoryStream(encodedBytes))
        {
            BitmapDecoder decoder = s.Format == ExportFormat.Jpeg
                ? new JpegBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                : new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            frame = decoder.Frames[0];
        }

        BitmapMetadata? metadata = null;
        if (!string.IsNullOrWhiteSpace(s.Metadata))
        {
            if (s.Format == ExportFormat.Jpeg)
            {
                metadata = new BitmapMetadata("jpg")
                {
                    Title = "MicAnalyzer Export",
                    Subject = "Measurement export",
                    Comment = s.Metadata,
                    DateTaken = DateTime.Now.ToString("O")
                };
            }
            else
            {
                metadata = new BitmapMetadata("png");
                metadata.SetQuery("/tEXt/Software", "MicAnalyzer");
                metadata.SetQuery("/tEXt/Comment", s.Metadata);
            }
        }

        var outFrame = metadata == null
            ? frame
            : BitmapFrame.Create(frame, frame.Thumbnail, metadata, frame.ColorContexts);

        BitmapEncoder encoder = s.Format == ExportFormat.Jpeg
            ? new JpegBitmapEncoder { QualityLevel = s.Quality }
            : new PngBitmapEncoder();
        encoder.Frames.Add(outFrame);

        using var fs = File.Open(s.FilePath, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(fs);
    }

    internal static void ApplyWorkbookMetadata(XLWorkbook wb, string metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
            return;

        wb.Properties.Author = "MicAnalyzer";
        wb.Properties.Title = "MicAnalyzer Export";
        wb.Properties.Subject = "Measurement export";
        wb.Properties.Comments = metadata;
    }

    internal static void SavePlotToFile(ScottPlot.Plot plt, ExportSettings s)
    {
        if (s.Format == ExportFormat.Svg)
        {
            var styleSnap = ApplyExportReadability(plt, s);
            try
            {
                string svg = plt.GetSvgXml(s.Width, s.Height);
                svg = AddSvgMetadata(svg, s.Metadata);
                System.IO.File.WriteAllText(s.FilePath, svg, System.Text.Encoding.UTF8);
                return;
            }
            finally
            {
                RestoreExportReadability(plt, styleSnap);
            }
        }

        var info = new SkiaSharp.SKImageInfo(s.Width, s.Height,
            SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);

        var snap = ApplyExportReadability(plt, s);
        try
        {
            using var surface = SkiaSharp.SKSurface.Create(info);
            plt.Render(surface);
            using var snapshot = surface.Snapshot();

            SkiaSharp.SKEncodedImageFormat skFmt = s.Format == ExportFormat.Jpeg
                ? SkiaSharp.SKEncodedImageFormat.Jpeg
                : SkiaSharp.SKEncodedImageFormat.Png;

            using var data = snapshot.Encode(skFmt, s.Quality);
            SaveEncodedImageToFile(data.ToArray(), s);
        }
        finally
        {
            RestoreExportReadability(plt, snap);
        }
    }
}
