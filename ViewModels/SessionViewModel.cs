using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicAnalyzer.Models;
using MicAnalyzer.Services;
using MicAnalyzer.Views;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;

namespace MicAnalyzer.ViewModels;

// ─────────────────────────────────────────────────────────────────────────────
// SessionViewModel – wraps one MeasurementSession with UI state
// ─────────────────────────────────────────────────────────────────────────────

public partial class SessionViewModel : ObservableObject
{
    public MeasurementSession Session { get; }

    [ObservableProperty] private string _name;
    [ObservableProperty] private bool _isProcessing;
    [ObservableProperty] private bool _isProcessed;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private DeconvolutionMethod _method;
    [ObservableProperty] private WindowFunction _window;
    [ObservableProperty] private double _wienerLambda;
    [ObservableProperty] private double _farinaF1;
    [ObservableProperty] private double _farinaF2;
    [ObservableProperty] private double _irWindowMs;
    [ObservableProperty] private bool _irWindowAuto;
    [ObservableProperty] private bool _trimAuto = true;
    [ObservableProperty] private double _trimStartMs = 0;
    [ObservableProperty] private double _trimEndMs = 0;
    [ObservableProperty] private string _statusMessage = string.Empty;
    /// <summary>True when settings changed after the last successful process run.</summary>
    [ObservableProperty] private bool _settingsDirty;
    /// <summary>Polar-only rotation offset in degrees. Does not affect any other view.</summary>
    [ObservableProperty] private double _polarRotationDeg = 0;

    /// <summary>
    /// Per-session vertical display offset in dB applied on top of the global SPL offset.
    /// Use this to align or compare sessions without reprocessing.
    /// </summary>
    [ObservableProperty] private double _displayOffsetDb = 0;

    /// <summary>UI input frequency used to add a polar marker for this session.</summary>
    [ObservableProperty] private double _polarMarkerInputHz = 1000;

    [ObservableProperty] private int _colorIndex;
    [ObservableProperty] private double _lineThickness = 1.5;
    [ObservableProperty] private SessionLinePattern _linePattern = SessionLinePattern.Solid;
    [ObservableProperty] private double _leftWindowMs = 5;
    [ObservableProperty] private WindowFunction _leftWindow = WindowFunction.Rectangular;
    [ObservableProperty] private double _kaiserBeta = 6.0;

    /// <summary>
    /// Path to the global (session-wide) reference WAV.
    /// Used for angles that have no per-angle reference file.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlobalReferenceFileName))]
    [NotifyPropertyChangedFor(nameof(HasGlobalReference))]
    private string? _globalReferencePath;

    /// <summary>File name portion of the global reference, or empty when not set.</summary>
    public string GlobalReferenceFileName =>
        string.IsNullOrEmpty(_globalReferencePath)
            ? string.Empty
            : Path.GetFileName(_globalReferencePath);

    /// <summary>True when a global reference WAV has been assigned.</summary>
    public bool HasGlobalReference => !string.IsNullOrEmpty(_globalReferencePath);

    /// <summary>
    /// Exponent n in λ = 10^n. Range -9 … -1 (maps to 1e-9 … 0.1).
    /// Default for WienerLambda = 1e-6 → exponent = -6.
    /// </summary>
    public int WienerLambdaExponent
    {
        get => _wienerLambdaExponent;
        set
        {
            int clamped = Math.Clamp(value, -9, -1);
            if (_wienerLambdaExponent == clamped) return;
            _wienerLambdaExponent = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(WienerLambdaLabel));
            WienerLambda = Math.Pow(10, clamped);
        }
    }
    private int _wienerLambdaExponent;

    /// <summary>Human-readable label shown next to the slider, e.g. "10⁻⁶".</summary>
    public string WienerLambdaLabel
    {
        get
        {
            // Build a superscript string for the exponent
            string exp = _wienerLambdaExponent.ToString();
            string superscript = string.Concat(exp.Select(c => c switch
            {
                '-' => '⁻',
                '0' => '⁰', '1' => '¹', '2' => '²', '3' => '³',
                '4' => '⁴', '5' => '⁵', '6' => '⁶', '7' => '⁷',
                '8' => '⁸', '9' => '⁹',
                _   => c
            }));
            return $"10{superscript}";
        }
    }

    /// <summary>
    /// True when at least one angle has no per-angle reference file.
    /// The global reference section is only useful in that case.
    /// </summary>
    public bool AnyAngleMissingReference => Session.Angles.Any(a => !a.HasReference);

    // Derived display color
    public string ColorKey => $"Session{Session.ColorIndex}Brush";

    public ObservableCollection<AngleMeasurementViewModel> Angles { get; } = new();

    public SessionViewModel(MeasurementSession session)
    {
        Session = session;
        _name = session.Name;
        _method = session.Method;
        _window = session.Window;
        _wienerLambda = session.WienerLambda;
        _farinaF1 = session.FarinaF1;
        _farinaF2 = session.FarinaF2;
        _irWindowMs = session.IrWindowMs;
        _irWindowAuto = session.IrWindowAuto;
        _trimAuto = session.TrimAuto;
        _trimStartMs = session.TrimStartMs;
        _trimEndMs = session.TrimEndMs;
        _colorIndex = session.ColorIndex;
        _lineThickness = session.LineThickness;
        _linePattern = session.LinePattern;
        _leftWindowMs = session.LeftWindowMs;
        _leftWindow = session.LeftWindow;
        _kaiserBeta = session.KaiserBeta;
        _globalReferencePath = session.GlobalReferenceFilePath;
        _wienerLambdaExponent = Math.Clamp((int)Math.Round(Math.Log10(Math.Max(session.WienerLambda, 1e-10))), -9, -1);

        foreach (var a in session.Angles)
            Angles.Add(new AngleMeasurementViewModel(a));

        // Pre-select only a sparse subset so the initial render is fast.
        // Deselect everything first, then select angles at ~30° steps.
        AutoSelectAngles();
    }

    partial void OnColorIndexChanged(int value)
    {
        Session.ColorIndex = value;
        OnPropertyChanged(nameof(ColorKey));
        ApplyColor();
    }

    partial void OnLineThicknessChanged(double value) => Session.LineThickness = value;
    partial void OnLinePatternChanged(SessionLinePattern value) => Session.LinePattern = value;

    partial void OnLeftWindowMsChanged(double value)
    {
        Session.LeftWindowMs = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnLeftWindowChanged(WindowFunction value)
    {
        Session.LeftWindow = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnKaiserBetaChanged(double value)
    {
        Session.KaiserBeta = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnGlobalReferencePathChanged(string? value)
    {
        Session.GlobalReferenceFilePath = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnNameChanged(string value) => Session.Name = value;

    partial void OnMethodChanged(DeconvolutionMethod value)
    {
        Session.Method = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnWindowChanged(WindowFunction value)
    {
        Session.Window = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnWienerLambdaChanged(double value)
    {
        Session.WienerLambda = value;
        // Keep the exponent in sync without triggering a loop
        int exp = (int)Math.Round(Math.Log10(Math.Max(value, 1e-10)));
        if (exp != _wienerLambdaExponent)
        {
            _wienerLambdaExponent = Math.Clamp(exp, -9, -1);
            OnPropertyChanged(nameof(WienerLambdaExponent));
            OnPropertyChanged(nameof(WienerLambdaLabel));
        }
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnFarinaF1Changed(double value)
    {
        Session.FarinaF1 = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnFarinaF2Changed(double value)
    {
        Session.FarinaF2 = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnIrWindowAutoChanged(bool value)
    {
        Session.IrWindowAuto = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnIrWindowMsChanged(double value)
    {
        Session.IrWindowMs = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnTrimAutoChanged(bool value)
    {
        Session.TrimAuto = value;
        if (IsProcessed) SettingsDirty = true;
    }

    partial void OnTrimStartMsChanged(double value)
    {
        Session.TrimStartMs = value;
        if (IsProcessed && !TrimAuto) SettingsDirty = true;
    }

    partial void OnTrimEndMsChanged(double value)
    {
        Session.TrimEndMs = value;
        if (IsProcessed && !TrimAuto) SettingsDirty = true;
    }

    public async Task ProcessAsync(CancellationToken ct = default)
    {
        IsProcessing = true;
        IsProcessed  = false;
        Progress     = 0;

        var prog = new Progress<(int done, int total, string msg)>(p =>
        {
            Progress     = p.total > 0 ? (double)p.done / p.total * 100.0 : 0;
            ProgressText = p.msg;
        });

        try
        {
            await DeconvolutionEngine.ProcessSessionAsync(Session, prog, ct);
            IsProcessed   = true;
            SettingsDirty = false;
            AppSettings.Instance.UpdateFrom(Session);

            // Notify angle view-models that their Result is now available
            foreach (var a in Angles)
                a.NotifyResultAvailable();

            int withRef    = Session.Angles.Count(a => a.HasReference);
            int withGlobal = string.IsNullOrEmpty(Session.GlobalReferenceFilePath)
                ? 0
                : Session.Angles.Count(a => !a.HasReference);
            int withoutRef = Session.Angles.Count - withRef - withGlobal;

            StatusMessage = (withGlobal == 0 && withoutRef == 0)
                ? $"Done – {Angles.Count} angles"
                : withoutRef == 0
                    ? $"Done – {withRef} per-angle ref, {withGlobal} global ref"
                    : $"Done – {withRef} deconvolved, {withGlobal} global ref, {withoutRef} direct FFT";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Cancelled";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsProcessing = false;
        }
    }

    [RelayCommand]
    private void SelectAllAngles()
    {
        foreach (var a in Angles) a.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNoAngles()
    {
        foreach (var a in Angles) a.IsSelected = false;
    }

    /// <summary>
    /// Selects up to two angles distributed as evenly as possible across the full range.
    /// </summary>
    [RelayCommand]
    private void SelectSomeAngles()
    {
        const int maxCount = 2;

        foreach (var a in Angles) a.IsSelected = false;

        if (Angles.Count == 0)
            return;

        if (Angles.Count <= maxCount)
        {
            foreach (var a in Angles) a.IsSelected = true;
            return;
        }

        // Pick indices evenly spread across the sorted angle list
        var sorted = Angles.OrderBy(a => a.Angle).ToList();
        for (int i = 0; i < maxCount; i++)
        {
            int index = (int)Math.Round((double)i * (sorted.Count - 1) / (maxCount - 1));
            sorted[index].IsSelected = true;
        }
    }

    /// <summary>
    /// Selects a sparse subset of angles for the initial view.
    /// If there are 7 or fewer angles, all stay selected.
    /// </summary>
    private void AutoSelectAngles()
    {
        if (Angles.Count <= 7)
            return;

        foreach (var a in Angles) a.IsSelected = false;

        var targets = Enumerable.Range(0, 12).Select(i => (double)(i * 30)).ToHashSet();
        var sorted  = Angles.OrderBy(a => a.Angle).ToList();

        foreach (double t in targets)
        {
            var best = sorted.MinBy(a => Math.Abs(a.Angle % 360 - t));
            if (best != null) best.IsSelected = true;
        }
    }

    /// <summary>Raised when the user requests an immediate reprocess from the settings dialog.</summary>
    public event Func<Task>? ReprocessRequested;

    [RelayCommand]
    private void OpenSettings()
    {
        var win = new SessionSettingsWindow(this, async () =>
        {
            if (ReprocessRequested != null)
                await ReprocessRequested.Invoke();
        })
        {
            Owner = Application.Current.MainWindow
        };
        win.ShowDialog();
    }

    [RelayCommand]
    private void OpenInfo()
    {
        var win = new SessionInfoWindow(this)
        {
            Owner = Application.Current.MainWindow
        };
        win.Show();
    }

    /// <summary>
    /// Fires PropertyChanged for ColorIndex so all views immediately repaint
    /// with the newly selected color – no reprocessing needed.
    /// </summary>
    [RelayCommand]
    private void ApplyColor() => OnPropertyChanged(nameof(ColorIndex));
}

// ─────────────────────────────────────────────────────────────────────────────
// AngleMeasurementViewModel
// ─────────────────────────────────────────────────────────────────────────────

public partial class AngleMeasurementViewModel : ObservableObject
{
    public AngleMeasurement Model { get; }
    [ObservableProperty] private bool _isSelected = true;

    public double Angle => Model.AngleDegrees;
    public string Label => $"{Model.AngleDegrees:F0}°";

    /// <summary>True once <see cref="AngleMeasurement.Result"/> has been set after processing.</summary>
    public bool HasResult => Model.Result != null;

    /// <summary>
    /// One-line FFT info: size and frequency resolution.
    /// Returns empty string when not yet processed.
    /// </summary>
    public string FftInfo
    {
        get
        {
            var r = Model.Result;
            if (r == null || r.FftSize == 0) return string.Empty;
            double freqRes = r.SampleRate > 0 ? (double)r.SampleRate / r.FftSize : 0;
            return $"FFT {r.FftSize:N0}  ·  {freqRes:F3} Hz/bin";
        }
    }

    /// <summary>
    /// One-line summary of the measurement WAV metadata shown as a tooltip
    /// and in the expanded angle row: e.g. "44100 Hz · 24-bit · mono · 2.50 s"
    /// </summary>
    public string WavInfoSummary
    {
        get
        {
            Model.EnsureWavInfo();
            var i = Model.MeasurementInfo;
            if (i == null) return string.Empty;

            string channels = i.Channels == 1 ? "mono" : i.Channels == 2 ? "stereo" : $"{i.Channels}ch";
            return $"{i.SampleRate / 1000.0:G5} kHz  ·  {i.BitDepth}-bit  ·  {channels}  ·  {i.Duration.TotalSeconds:F2} s";
        }
    }

    /// <summary>
    /// Full file name of the measurement WAV (without directory).
    /// </summary>
    public string FileName => Path.GetFileName(Model.MeasurementFilePath);

    /// <summary>True when a per-angle reference WAV is available.</summary>
    public bool HasReference => Model.HasReference;

    /// <summary>
    /// File name of the reference WAV for this angle, or empty string when none.
    /// </summary>
    public string ReferenceFileName =>
        string.IsNullOrEmpty(Model.ReferenceFilePath)
            ? string.Empty
            : Path.GetFileName(Model.ReferenceFilePath);

    /// <summary>
    /// One-line WAV metadata summary for the reference file, or empty string when none.
    /// </summary>
    public string ReferenceWavInfoSummary
    {
        get
        {
            if (string.IsNullOrEmpty(Model.ReferenceFilePath)) return string.Empty;
            if (!File.Exists(Model.ReferenceFilePath))         return "(file not found)";
            try
            {
                using var reader = new NAudio.Wave.WaveFileReader(Model.ReferenceFilePath);
                var fmt = reader.WaveFormat;
                string ch = fmt.Channels == 1 ? "mono" : fmt.Channels == 2 ? "stereo" : $"{fmt.Channels}ch";
                return $"{fmt.SampleRate / 1000.0:G5} kHz  ·  {fmt.BitsPerSample}-bit  ·  {ch}  ·  {reader.TotalTime.TotalSeconds:F2} s";
            }
            catch { return "(unreadable)"; }
        }
    }

    public AngleMeasurementViewModel(AngleMeasurement model)
    {
        Model = model;
        model.EnsureWavInfo();
    }

    /// <summary>
    /// Called by <see cref="SessionViewModel"/> after processing to notify
    /// bindings that <see cref="HasResult"/> has changed.
    /// </summary>
    public void NotifyResultAvailable()
    {
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(FftInfo));
    }
}
