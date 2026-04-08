using ClosedXML.Excel;
using MicAnalyzer.Helpers;
using MicAnalyzer.Models;
using MicAnalyzer.ViewModels;
using ScottPlot;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MicAnalyzer.Views;

public partial class SpectrogramView : UserControl
{
    private enum SpectrogramValueScale
    {
        Normalized,
        Db
    }

    // ── Colormap catalog ───────────────────────────────────────────────────
    private static readonly (string Name, IColormap Map)[] Colormaps =
    [
        ("Viridis",   new ScottPlot.Colormaps.Viridis()),
        ("Plasma",    new ScottPlot.Colormaps.Plasma()),
        ("Inferno",   new ScottPlot.Colormaps.Inferno()),
        ("Magma",     new ScottPlot.Colormaps.Magma()),
        ("Turbo",     new ScottPlot.Colormaps.Turbo()),
        ("Jet",       new ScottPlot.Colormaps.Jet()),
        ("Grayscale", new ScottPlot.Colormaps.Grayscale()),
        ("Blues",     new ScottPlot.Colormaps.Blues()),
        ("Rain",      new ScottPlot.Colormaps.Rain()),
    ];

    // ── STFT parameters ─────────────────────────────────────────────────────
    private const int DefaultFftSize = 2048;
    private const int DefaultHopSize = 256;
    private const int DetectionTrimOffsetMs = 150;

    private MainViewModel? _vm;
    private double _floorDb = -80.0;
    private ScottPlot.Panels.ColorBar? _colorBar;

    // Watches currently selected session for trim-setting changes.
    private SessionViewModel? _watchedSession;
    private bool _autoScaleOnFreqAxisModeChange;
    private bool? _lastLogFrequencyAxis;

    public SpectrogramView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    // ── Initialization ──────────────────────────────────────────────────────

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _vm = DataContext as MainViewModel;
        if (_vm == null) return;

        ColormapCombo.ItemsSource   = Colormaps.Select(c => c.Name).ToArray();
        ColormapCombo.SelectedIndex = 0;
        FreqScaleCombo.SelectedIndex = 0;
        ValueScaleCombo.SelectedIndex = 0;
        FftSizeCombo.SelectedIndex = 1; // 2048
        HopSizeCombo.SelectedIndex = 2; // 256

        SetupPlot();
        DarkPlotMenu.Apply(SpectroPlot);

        _vm.Sessions.CollectionChanged += (_, _) => RefreshSessionCombo();
        RefreshSessionCombo();

        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.SelectedSession))
                SyncSelectedSession();
        };
    }

    private void SetupPlot()
    {
        var plt = SpectroPlot.Plot;
        plt.FigureBackground.Color = new ScottPlot.Color(10, 10, 25);
        plt.DataBackground.Color   = new ScottPlot.Color(15, 15, 35);

        var axisColor = ScottPlot.Color.FromHex("#9BA4B5");
        plt.Axes.Bottom.Label.Text               = "Time (ms)";
        plt.Axes.Left.Label.Text                 = "Frequency (Hz)";
        plt.Axes.Bottom.Label.ForeColor          = axisColor;
        plt.Axes.Left.Label.ForeColor            = axisColor;
        plt.Axes.Bottom.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Left.TickLabelStyle.ForeColor   = axisColor;
        plt.Grid.MajorLineColor  = ScottPlot.Color.FromHex("#2A2A4A");
        plt.Grid.MajorLineWidth  = 1f;
        plt.Axes.Left.MinorTickStyle.Length = 0;

        SpectroPlot.Refresh();
    }

    // ── Session / angle combo synchronization ───────────────────────────────

    private void RefreshSessionCombo()
    {
        SessionCombo.ItemsSource = null;
        SessionCombo.ItemsSource = _vm!.Sessions;
        SyncSelectedSession();
    }

    private void SyncSelectedSession()
    {
        if (_vm?.SelectedSession != null && _vm.Sessions.Contains(_vm.SelectedSession))
            SessionCombo.SelectedItem = _vm.SelectedSession;
        else if (_vm?.Sessions.Count > 0)
            SessionCombo.SelectedIndex = 0;
    }

    private void SessionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var session = SessionCombo.SelectedItem as SessionViewModel;

        // Unsubscribe from previously watched session.
        if (_watchedSession != null)
            _watchedSession.PropertyChanged -= OnSessionTrimChanged;

        _watchedSession = session;

        // Subscribe so trim markers update live.
        if (_watchedSession != null)
            _watchedSession.PropertyChanged += OnSessionTrimChanged;

        if (session == null) return;
        AngleCombo.ItemsSource   = session.Angles;
        AngleCombo.SelectedIndex = session.Angles.Count > 0 ? 0 : -1;
    }

    private void OnSessionTrimChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionViewModel.TrimStartMs)
                           or nameof(SessionViewModel.TrimEndMs)
                           or nameof(SessionViewModel.TrimAuto))
        {
            DrawSpectrogram();
        }
    }

    private void AngleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => DrawSpectrogram();
    private void ColormapCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => DrawSpectrogram();
    private void FftSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => DrawSpectrogram();
    private void HopSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => DrawSpectrogram();

    private void ValueScaleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => DrawSpectrogram();

    private void FreqScaleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _autoScaleOnFreqAxisModeChange = true;
        DrawSpectrogram();
    }

    // ── dB floor controls ───────────────────────────────────────────────────

    private void FloorBox_LostFocus(object sender, RoutedEventArgs e) => ApplyFloor();
    private void FloorBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) ApplyFloor();
    }

    private void ApplyFloor()
    {
        if (double.TryParse(FloorBox.Text, out double v))
        {
            _floorDb = Math.Min(v, -1.0);
            DrawSpectrogram();
        }
    }

    // ── Core rendering ──────────────────────────────────────────────────────

    private void DrawSpectrogram()
    {
        var angleVm = AngleCombo.SelectedItem as AngleMeasurementViewModel;
        if (angleVm?.Model == null) return;

        string wavPath = angleVm.Model.MeasurementFilePath;
        if (!System.IO.File.Exists(wavPath)) return;

        var wavData = MicAnalyzer.Services.WavLoader.Load(wavPath);
        int sr  = wavData.SampleRate;
        var raw = Array.ConvertAll(wavData.Samples, s => (double)s);

        int fftSize = SelectedFftSize();
        int hopSize = SelectedHopSize(fftSize);

        int numBins   = fftSize / 2 + 1;
        int numFrames = (raw.Length - fftSize) / hopSize + 1;
        if (numFrames < 2) return;

        double[,] intensity = ComputeStft(raw, sr, fftSize, hopSize, numFrames, numBins,
            out double[] timeAxis, out double[] freqAxis);

        var valueScale = SelectedValueScale();
        if (valueScale == SpectrogramValueScale.Db)
            intensity = ConvertNormalizedToDb(intensity);

        bool useLogFrequencyAxis = IsLogFrequencyAxis();
        bool modeChanged = !_lastLogFrequencyAxis.HasValue || _lastLogFrequencyAxis.Value != useLogFrequencyAxis;
        _lastLogFrequencyAxis = useLogFrequencyAxis;

        double[,] displayIntensity = intensity;
        double[] displayFreqAxis = freqAxis;
        if (useLogFrequencyAxis)
            (displayIntensity, displayFreqAxis) = RemapToLogFrequencyGrid(intensity, freqAxis);

        var plt = SpectroPlot.Plot;

        // Remove old colorbar panel before Clear() (it is an axis panel, not a plottable).
        if (_colorBar != null)
        {
            plt.Axes.Remove(_colorBar);
            _colorBar = null;
        }

        plt.Clear();

        // Re-apply styles after Clear()
        plt.Grid.MajorLineColor = ScottPlot.Color.FromHex("#2A2A4A");
        plt.Grid.MajorLineWidth = 1f;
        var axisColor = ScottPlot.Color.FromHex("#9BA4B5");
        plt.Axes.Bottom.Label.ForeColor          = axisColor;
        plt.Axes.Left.Label.ForeColor            = axisColor;
        plt.Axes.Bottom.TickLabelStyle.ForeColor = axisColor;
        plt.Axes.Left.TickLabelStyle.ForeColor   = axisColor;
        plt.Axes.Left.MinorTickStyle.Length      = 0;
        plt.Axes.Bottom.Label.Text               = "Time (ms)";
        plt.Axes.Left.Label.Text                 = "Frequency (Hz)";

        var heatmap = plt.Add.Heatmap(displayIntensity);
        heatmap.Colormap       = SelectedColormap();
        heatmap.FlipVertically = true;

        if (useLogFrequencyAxis)
        {
            double yMin = Math.Log10(displayFreqAxis[0]);
            double yMax = Math.Log10(displayFreqAxis[^1]);

            heatmap.Extent = new CoordinateRect(
                left:   timeAxis[0],
                right:  timeAxis[^1],
                bottom: yMin,
                top:    yMax);

            ApplyLogFrequencyTicks(plt, yMin, yMax);
        }
        else
        {
            heatmap.Extent = new CoordinateRect(
                left:   timeAxis[0],
                right:  timeAxis[^1],
                bottom: displayFreqAxis[0],
                top:    displayFreqAxis[^1]);

            plt.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
        }

        if (modeChanged || _autoScaleOnFreqAxisModeChange)
        {
            plt.Axes.AutoScale();
            _autoScaleOnFreqAxisModeChange = false;
        }

        _colorBar = plt.Add.ColorBar(heatmap);
        var colorBarTextColor = ScottPlot.Color.FromHex("#FFFFFF");
        _colorBar.Axis.TickLabelStyle.ForeColor = colorBarTextColor;
        _colorBar.LabelStyle.ForeColor = colorBarTextColor;
        _colorBar.Label = valueScale == SpectrogramValueScale.Db ? "Level (dB)" : "Normalized";

        // ── Trim markers ──────────────────────────────────────────────────
        var session = SessionCombo.SelectedItem as SessionViewModel;
        if (session != null)
            AddTrimMarkers(plt, session, raw, sr, timeAxis[^1]);

        SpectroPlot.Refresh();
    }

    /// <summary>
    /// Draws vertical trim markers.
    /// Auto mode mirrors processing: onset +150 ms and outset -150 ms.
    /// Manual mode uses <see cref="SessionViewModel.TrimStartMs"/> and <see cref="SessionViewModel.TrimEndMs"/>.
    /// </summary>
    private void AddTrimMarkers(Plot plt, SessionViewModel session,
        double[] rawSignal, int sr, double totalMs)
    {
        double startMs, endMs;

        if (session.TrimAuto)
        {
            // Mirror engine logic: prefer reference for onset detection.
            var angleVm = AngleCombo.SelectedItem as AngleMeasurementViewModel;
            double[] onsetSignal = rawSignal; // measurement fallback

            if (angleVm?.Model?.HasReference == true &&
                System.IO.File.Exists(angleVm.Model.ReferenceFilePath!))
            {
                try
                {
                    var refData = MicAnalyzer.Services.WavLoader.Load(angleVm.Model.ReferenceFilePath!);
                    onsetSignal = Array.ConvertAll(refData.Samples, s => (double)s);
                }
                catch { /* keep measurement signal */ }
            }

            int offsetSamples = Math.Max(1, (int)Math.Round(sr * DetectionTrimOffsetMs / 1000.0));
            int startSample = Math.Clamp(FindOnset(onsetSignal, sr) + offsetSamples, 0, Math.Max(0, rawSignal.Length - 1));
            int endDetected = FindOutset(rawSignal, sr, startSample);
            int endSample = Math.Clamp(endDetected - offsetSamples, startSample + 1, rawSignal.Length);

            startMs = startSample * 1000.0 / sr;
            endMs   = endSample * 1000.0 / sr;
        }
        else
        {
            startMs = session.TrimStartMs;
            endMs   = session.TrimEndMs > 0 ? session.TrimEndMs : totalMs;
        }

        var startColor = ScottPlot.Color.FromHex("#00E5FF");  // cyan
        var endColor   = ScottPlot.Color.FromHex("#FF4081");  // pink-red

        // Start marker
        var startLine = plt.Add.VerticalLine(startMs);
        startLine.Color     = startColor;
        startLine.LineWidth = 2f;
        startLine.LinePattern = LinePattern.Dashed;
        startLine.LegendText = $"Start {startMs:F0} ms";

        // End marker
        var endLine = plt.Add.VerticalLine(endMs);
        endLine.Color     = endColor;
        endLine.LineWidth = 2f;
        endLine.LinePattern = LinePattern.Dashed;
        endLine.LegendText = $"End {endMs:F0} ms";
    }

    // ── STFT ────────────────────────────────────────────────────────────────

    private double[,] ComputeStft(
        double[] signal, int sr, int fftSize, int hopSize, int numFrames, int numBins,
        out double[] timeAxis, out double[] freqAxis)
    {
        double[] window = new double[fftSize];
        for (int i = 0; i < fftSize; i++)
            window[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (fftSize - 1)));

        var intensity = new double[numBins, numFrames];
        timeAxis = new double[numFrames];
        freqAxis = new double[numBins];

        for (int b = 0; b < numBins; b++)
            freqAxis[b] = b * (sr / 2.0) / (numBins - 1);

        var complex = new System.Numerics.Complex[fftSize];

        for (int f = 0; f < numFrames; f++)
        {
            int offset = f * hopSize;
            timeAxis[f] = offset * 1000.0 / sr;

            for (int i = 0; i < fftSize; i++)
            {
                double sample = (offset + i < signal.Length) ? signal[offset + i] : 0.0;
                complex[i] = new System.Numerics.Complex(sample * window[i], 0.0);
            }

            MathNet.Numerics.IntegralTransforms.Fourier.Forward(
                complex, MathNet.Numerics.IntegralTransforms.FourierOptions.Default);

            for (int b = 0; b < numBins; b++)
            {
                double mag = complex[b].Magnitude;
                double db  = mag > 1e-12 ? 20.0 * Math.Log10(mag) : _floorDb;
                intensity[b, f] = Math.Clamp((db - _floorDb) / (-_floorDb), 0.0, 1.0);
            }
        }

        return intensity;
    }

    // ── Onset / outset detection (mirrors DeconvolutionEngine) ─────────────

    /// <summary>
    /// Finds the first sample where a ~10 ms RMS block exceeds 10% of global RMS.
    /// </summary>
    private static int FindOnset(double[] signal, int sr)
    {
        if (signal.Length == 0) return 0;

        double sumSq = 0;
        foreach (double s in signal) sumSq += s * s;
        double globalRms = Math.Sqrt(sumSq / signal.Length);
        double threshold = globalRms * 0.10;
        if (threshold < 1e-9) return 0;

        int blockSize = Math.Max(1, sr / 100);
        for (int i = 0; i + blockSize <= signal.Length; i += blockSize)
        {
            double bSq = 0;
            for (int j = i; j < i + blockSize; j++) bSq += signal[j] * signal[j];
            if (Math.Sqrt(bSq / blockSize) >= threshold) return i;
        }

        return 0;
    }

    /// <summary>
    /// Finds the end of active signal by scanning backward using ~10 ms RMS blocks.
    /// </summary>
    private static int FindOutset(double[] signal, int sr, int onset)
    {
        if (signal.Length == 0 || onset >= signal.Length) return signal.Length;

        double sumSq = 0;
        for (int i = onset; i < signal.Length; i++) sumSq += signal[i] * signal[i];
        double rms = Math.Sqrt(sumSq / (signal.Length - onset));

        double threshold = rms * 0.20;
        if (threshold < 1e-9) return signal.Length;

        int blockSize = Math.Max(1, sr / 100);
        for (int i = signal.Length - blockSize; i >= onset; i -= blockSize)
        {
            double bSq = 0;
            for (int j = i; j < i + blockSize; j++) bSq += signal[j] * signal[j];
            if (Math.Sqrt(bSq / blockSize) >= threshold)
                return i + blockSize;
        }

        return signal.Length;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private IColormap SelectedColormap()
    {
        int idx = ColormapCombo.SelectedIndex;
        return (idx >= 0 && idx < Colormaps.Length) ? Colormaps[idx].Map : Colormaps[0].Map;
    }

    private bool IsLogFrequencyAxis()
    {
        return (FreqScaleCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Log";
    }

    private SpectrogramValueScale SelectedValueScale()
    {
        return (ValueScaleCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Db"
            ? SpectrogramValueScale.Db
            : SpectrogramValueScale.Normalized;
    }

    private int SelectedFftSize()
    {
        if (int.TryParse((FftSizeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int fftSize) && fftSize >= 256)
            return fftSize;

        return DefaultFftSize;
    }

    private int SelectedHopSize(int fftSize)
    {
        int maxHop = Math.Max(1, fftSize / 2);
        if (int.TryParse((HopSizeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int hopSize))
            return Math.Clamp(hopSize, 1, maxHop);

        return Math.Clamp(DefaultHopSize, 1, maxHop);
    }

    private double[,] ConvertNormalizedToDb(double[,] normalizedIntensity)
    {
        int bins = normalizedIntensity.GetLength(0);
        int frames = normalizedIntensity.GetLength(1);
        var dbIntensity = new double[bins, frames];

        for (int b = 0; b < bins; b++)
        {
            for (int f = 0; f < frames; f++)
            {
                double norm = Math.Clamp(normalizedIntensity[b, f], 0.0, 1.0);
                dbIntensity[b, f] = _floorDb + norm * (-_floorDb);
            }
        }

        return dbIntensity;
    }

    private static (double[,] mapped, double[] freqs) RemapToLogFrequencyGrid(double[,] src, double[] linearFreqs)
    {
        int srcBins = src.GetLength(0);
        int frames = src.GetLength(1);
        int dstBins = srcBins;

        double minHz = Math.Max(10.0, linearFreqs.FirstOrDefault(f => f > 0));
        double maxHz = linearFreqs[^1];
        if (maxHz <= minHz)
            return (src, linearFreqs);

        double logMin = Math.Log10(minHz);
        double logMax = Math.Log10(maxHz);

        var mapped = new double[dstBins, frames];
        var outFreqs = new double[dstBins];

        for (int b = 0; b < dstBins; b++)
        {
            double t = dstBins > 1 ? (double)b / (dstBins - 1) : 0.0;
            double hz = Math.Pow(10.0, logMin + t * (logMax - logMin));
            outFreqs[b] = hz;

            for (int f = 0; f < frames; f++)
                mapped[b, f] = InterpolateIntensity(src, linearFreqs, hz, f);
        }

        return (mapped, outFreqs);
    }

    private static double InterpolateIntensity(double[,] src, double[] linearFreqs, double hz, int frame)
    {
        int bins = linearFreqs.Length;
        if (bins == 0) return 0;
        if (hz <= linearFreqs[0]) return src[0, frame];
        if (hz >= linearFreqs[^1]) return src[bins - 1, frame];

        double df = bins > 1 ? linearFreqs[1] - linearFreqs[0] : 1.0;
        int lo = (int)(hz / Math.Max(df, 1e-12));
        lo = Math.Clamp(lo, 0, bins - 2);
        int hi = lo + 1;

        double fLo = linearFreqs[lo];
        double fHi = linearFreqs[hi];
        double t = fHi > fLo ? (hz - fLo) / (fHi - fLo) : 0.0;

        return src[lo, frame] + t * (src[hi, frame] - src[lo, frame]);
    }

    private static void ApplyLogFrequencyTicks(Plot plt, double yMin, double yMax)
    {
        double[] hzTicks = [10, 20, 30, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 40000, 60000];

        var positions = new List<double>();
        var labels = new List<string>();

        foreach (double hz in hzTicks)
        {
            double pos = Math.Log10(hz);
            if (pos < yMin - 1e-9 || pos > yMax + 1e-9)
                continue;

            positions.Add(pos);
            labels.Add(hz >= 1000 ? $"{hz / 1000:G}k" : $"{hz:G}");
        }

        if (positions.Count > 0)
            plt.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericManual(positions.ToArray(), labels.ToArray());
        else
            plt.Axes.Left.TickGenerator = new ScottPlot.TickGenerators.NumericAutomatic();
    }

    // ── Export ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Exports currently rendered spectrogram data into an Excel workbook.
    /// </summary>
    public void ExportDataToExcel(string filePath, string metadata)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Output file path is required.", nameof(filePath));

        var angleVm = AngleCombo.SelectedItem as AngleMeasurementViewModel;
        if (angleVm?.Model == null)
            throw new InvalidOperationException("No angle is selected for spectrogram export.");

        string wavPath = angleVm.Model.MeasurementFilePath;
        if (!System.IO.File.Exists(wavPath))
            throw new InvalidOperationException("Selected measurement file does not exist.");

        var wavData = MicAnalyzer.Services.WavLoader.Load(wavPath);
        int sr = wavData.SampleRate;
        var raw = Array.ConvertAll(wavData.Samples, s => (double)s);

        int fftSize = SelectedFftSize();
        int hopSize = SelectedHopSize(fftSize);

        int numBins = fftSize / 2 + 1;
        int numFrames = (raw.Length - fftSize) / hopSize + 1;
        if (numFrames < 2)
            throw new InvalidOperationException("Not enough data for spectrogram export.");

        double[,] intensity = ComputeStft(raw, sr, fftSize, hopSize, numFrames, numBins,
            out double[] timeAxis, out double[] freqAxis);

        if (SelectedValueScale() == SpectrogramValueScale.Db)
            intensity = ConvertNormalizedToDb(intensity);

        if (IsLogFrequencyAxis())
            (intensity, freqAxis) = RemapToLogFrequencyGrid(intensity, freqAxis);

        using var wb = new XLWorkbook();
        FrequencyResponseView.ApplyWorkbookMetadata(wb, metadata);

        int sheetIndex = 1;
        int row = 2;
        var ws = wb.Worksheets.Add($"Spectrogram_{sheetIndex}");
        WriteSpectrogramHeaders(ws);

        const int maxExcelRows = 1_048_000;

        for (int b = 0; b < freqAxis.Length; b++)
        {
            for (int f = 0; f < timeAxis.Length; f++)
            {
                if (row > maxExcelRows)
                {
                    sheetIndex++;
                    ws = wb.Worksheets.Add($"Spectrogram_{sheetIndex}");
                    WriteSpectrogramHeaders(ws);
                    row = 2;
                }

                ws.Cell(row, 1).Value = timeAxis[f];
                ws.Cell(row, 2).Value = freqAxis[b];
                ws.Cell(row, 3).Value = intensity[b, f];
                row++;
            }
        }

        wb.SaveAs(filePath);
    }

    private static void WriteSpectrogramHeaders(IXLWorksheet ws)
    {
        ws.Cell(1, 1).Value = "TimeMs";
        ws.Cell(1, 2).Value = "FrequencyHz";
        ws.Cell(1, 3).Value = "Intensity";
    }

    public void ExportChart(ExportSettings s)
    {
        var plt = SpectroPlot.Plot;
        var savedFig  = plt.FigureBackground.Color;
        var savedData = plt.DataBackground.Color;

        FrequencyResponseView.ApplyExportBackground(plt, s.Background);
        FrequencyResponseView.SavePlotToFile(plt, s);

        plt.FigureBackground.Color = savedFig;
        plt.DataBackground.Color   = savedData;
        SpectroPlot.Refresh();
    }
}
