using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicAnalyzer.Helpers;
using MicAnalyzer.Models;
using MicAnalyzer.Services;
using MicAnalyzer.Views;
using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using System.IO;

namespace MicAnalyzer.ViewModels;

public partial class MainViewModel : ObservableObject
{
    public const int MaxSessions = 5;

    // ── Sessions ────────────────────────────────────────────────────────────
    public ObservableCollection<SessionViewModel> Sessions { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSessions))]
    [NotifyPropertyChangedFor(nameof(CanAddSession))]
    private SessionViewModel? _selectedSession;

    partial void OnSelectedSessionChanged(SessionViewModel? oldValue, SessionViewModel? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null) newValue.IsSelected = true;
    }

    public bool HasSessions => Sessions.Count > 0;
    public bool CanAddSession => Sessions.Count < MaxSessions;

    // ── Global display options ───────────────────────────────────────────────
    [ObservableProperty] private double _freqMin;
    [ObservableProperty] private double _freqMax;
    [ObservableProperty] private double _dbMin;
    [ObservableProperty] private double _dbMax;

    [ObservableProperty]
    private FrequencyAxisScale _frequencyAxisScale;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YAxisLabel))]
    private YAxisMode _yAxisMode;

    /// <summary>
    /// Offset in dB added to dBFS values when <see cref="YAxisMode"/> is dBSPL.
    /// Represents the microphone sensitivity / calibration level (e.g. 94 dB SPL @ 1 Pa).
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YAxisLabel))]
    private double _splOffsetDb;

    /// <summary>Where 0° is drawn in the polar chart (top/right/bottom/left).</summary>
    [ObservableProperty]
    private PolarZeroPosition _polarZeroPosition;

    public string YAxisLabel => _yAxisMode == YAxisMode.dBSPL ? "Level (dB SPL)" : "Level (dBFS)";

    public MainViewModel()
    {
        var s = AppSettings.Instance;
        _freqMin     = s.FreqMin;
        _freqMax     = s.FreqMax;
        _dbMin       = s.DbMin;
        _dbMax       = s.DbMax;
        _frequencyAxisScale = s.FrequencyAxisScale;
        _yAxisMode   = s.YAxisMode;
        _splOffsetDb = s.SplOffsetDb;
        _polarZeroPosition = s.PolarZeroPosition;
    }

    partial void OnFreqMinChanged(double value)    { AppSettings.Instance.FreqMin     = value; AppSettings.Instance.Save(); }
    partial void OnFreqMaxChanged(double value)    { AppSettings.Instance.FreqMax     = value; AppSettings.Instance.Save(); }
    partial void OnDbMinChanged(double value)      { AppSettings.Instance.DbMin       = value; AppSettings.Instance.Save(); }
    partial void OnDbMaxChanged(double value)      { AppSettings.Instance.DbMax       = value; AppSettings.Instance.Save(); }
    partial void OnFrequencyAxisScaleChanged(FrequencyAxisScale value) { AppSettings.Instance.FrequencyAxisScale = value; AppSettings.Instance.Save(); }
    partial void OnYAxisModeChanged(YAxisMode value)  { AppSettings.Instance.YAxisMode   = value; AppSettings.Instance.Save(); }
    partial void OnSplOffsetDbChanged(double value)   { AppSettings.Instance.SplOffsetDb = value; AppSettings.Instance.Save(); }
    partial void OnPolarZeroPositionChanged(PolarZeroPosition value) { AppSettings.Instance.PolarZeroPosition = value; AppSettings.Instance.Save(); }

    // ── Smoothing ────────────────────────────────────────────────────────────
    /// <summary>Pending smoothing value shown in the UI – not yet applied.</summary>
    [ObservableProperty] private double _smoothingOctavesPending = 0;
    /// <summary>Currently applied smoothing (octave fraction). 0 = no smoothing.</summary>
    [ObservableProperty] private double _smoothingOctaves = 0;

    [RelayCommand]
    private async Task ApplySmoothingAsync()
    {
        if (Sessions.Count == 0 || !Sessions.Any(s => s.IsProcessed)) return;

        double oct = SmoothingOctavesPending;
        SmoothingOctaves = oct;
        IsBusy = true;
        StatusText = oct > 0
            ? $"Applying {FormatOctave(oct)} smoothing..."
            : "Removing smoothing...";

        var angles = Sessions
            .Where(s => s.IsProcessed)
            .SelectMany(s => s.Session.Angles)
            .Where(a => a.Result != null)
            .ToList();

        await Task.Run(() =>
        {
            var opts = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1)
            };
            Parallel.ForEach(angles, opts, angle => angle.Result!.ApplySmoothing(oct));
        });

        IsBusy = false;
        StatusText = oct > 0
            ? $"Smoothing {FormatOctave(oct)} applied"
            : "Smoothing removed";

        // Notify views that smoothed data changed.
        // SmoothingOctaves was already set above; fire it again so
        // FrequencyResponseView, PhaseView, etc. pick up the new MagnitudeDb arrays.
        OnPropertyChanged(nameof(SmoothingOctaves));
    }

    private static string FormatOctave(double oct) => oct switch
    {
        <= 0      => "None",
        < 0.021   => "1/48 oct",
        < 0.043   => "1/24 oct",
        < 0.09    => "1/12 oct",
        < 0.18    => "1/6 oct",
        < 0.4     => "1/3 oct",
        _         => "1/1 oct",
    };

    // ── Polar options ───────────────────────────────────────────────────────
    /// <summary>Up to 10 frequencies shown in polar/FR views.</summary>
    public ObservableCollection<PolarFrequency> PolarFrequencies { get; } = new();

    [ObservableProperty] private double _currentPolarFreqHz = 1000;

    /// <summary>When true, a translucent fill is drawn under the main-frequency polar line.</summary>
    [ObservableProperty] private bool _showPolarFill = true;

    /// <summary>dB step between polar grid rings (1..6).</summary>
    [ObservableProperty] private double _polarGridStepDb = 3.0;

    /// <summary>Grid brightness 0–100. Drives the alpha channel of grid/spoke/outer pens.</summary>
    [ObservableProperty] private double _polarGridBrightness = 40;

    /// <summary>Relative grid line thickness multiplier 0.5–3.0.</summary>
    [ObservableProperty] private double _polarGridThickness = 1.0;

    /// <summary>Grid line color 0–100: 0 = black, 50 = mid-grey, 100 = white.</summary>
    [ObservableProperty] private double _polarGridColor = 50;

    /// <summary>When true, Polar view renders only the currently selected session.</summary>
    [ObservableProperty] private bool _polarOnlySelectedSession;

    /// <summary>
    /// When true and Polar normalization is enabled, normalize against the loudest value
    /// across all rendered sessions for each frequency.
    /// </summary>
    [ObservableProperty] private bool _polarNormalizeGlobalPeak;

    // ── Status ──────────────────────────────────────────────────────────────
    [ObservableProperty] private string _statusText = "Ready – add a measurement folder to begin";
    [ObservableProperty] private bool _isBusy;

    private CancellationTokenSource? _cts;

    /// <summary>
    /// Replaces the current CTS with a fresh one and disposes the old one.
    /// Always use this instead of assigning _cts directly.
    /// </summary>
    private CancellationToken ResetCts()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    // ── Session management ──────────────────────────────────────────────────

    private string EnsureUniqueSessionName(string desiredName, SessionViewModel? except = null)
    {
        string baseName = string.IsNullOrWhiteSpace(desiredName) ? "Session" : desiredName.Trim();

        bool IsTaken(string name) => Sessions.Any(s => !ReferenceEquals(s, except) &&
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        if (!IsTaken(baseName))
            return baseName;

        int i = 2;
        while (true)
        {
            string candidate = $"{baseName} ({i})";
            if (!IsTaken(candidate))
                return candidate;
            i++;
        }
    }

    private int GetNextSessionColorIndex()
    {
        var used = Sessions.Select(s => s.Session.ColorIndex).ToHashSet();
        for (int i = 0; i < SessionPalette.Wpf.Length; i++)
        {
            if (!used.Contains(i))
                return i;
        }

        return Sessions.Count;
    }

    [RelayCommand(CanExecute = nameof(CanAddSession))]
    private async Task AddSessionAsync()
    {
        var dlg = new OpenFileDialog
        {
            Title           = "Select a WAV file in the measurement folder",
            Filter          = "WAV files|*.wav|All files|*.*",
            CheckFileExists = true,
            CheckPathExists = true,
            ValidateNames   = true,
            Multiselect     = false,
        };

        if (dlg.ShowDialog() != true) return;

        // Accept either a file path (extract its directory) or a bare folder path.
        string selected = dlg.FileName;
        string folder = Directory.Exists(selected)
            ? selected
            : Path.GetDirectoryName(selected) ?? string.Empty;

        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;

        var rawScan = AngleParser.ScanFolder(folder);

        var previewVm  = new ScanPreviewViewModel(folder, rawScan);
        var previewWin = new ScanPreviewWindow(previewVm)
        {
            Owner = Application.Current.MainWindow
        };
        previewWin.ShowDialog();

        if (!previewVm.Confirmed) return;

        var scan = previewVm.BuildResult();

        if (!scan.HasPaired && !scan.HasUnpaired) return;

        var session = new MeasurementSession
        {
            Name       = EnsureUniqueSessionName(Path.GetFileName(folder)),
            FolderPath = folder,
            ColorIndex = GetNextSessionColorIndex(),
            LoadedAt   = DateTime.Now,
        };

        AppSettings.Instance.ApplyTo(session);
        session.Method = scan.HasPaired
            ? DeconvolutionMethod.Wiener
            : DeconvolutionMethod.DirectFft;

        foreach (var p in scan.Paired)
        {
            session.Angles.Add(new AngleMeasurement
            {
                AngleDegrees        = p.angle,
                MeasurementFilePath = p.measurement,
                ReferenceFilePath   = p.reference
            });
        }

        foreach (var u in scan.Unpaired)
        {
            session.Angles.Add(new AngleMeasurement
            {
                AngleDegrees        = u.angle,
                MeasurementFilePath = u.measurement,
                ReferenceFilePath   = null
            });
        }

        var vm = new SessionViewModel(session);
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SessionViewModel.Name))
            {
                string unique = EnsureUniqueSessionName(vm.Name, vm);
                if (!string.Equals(unique, vm.Name, StringComparison.Ordinal))
                {
                    vm.Name = unique;
                    return;
                }

                UpdatePolarFrequencySessionName(vm);
            }
        };

        vm.ReprocessRequested += async () =>
        {
            _cts = new CancellationTokenSource();
            IsBusy = true;
            StatusText = $"Processing '{vm.Name}'...";
            await vm.ProcessAsync(_cts.Token);
            IsBusy = false;
            StatusText = vm.StatusMessage;
            OnPropertyChanged(nameof(SelectedSession));
        };

        Sessions.Add(vm);
        SelectedSession = vm;

        int total = scan.Paired.Count + scan.Unpaired.Count;
        StatusText = $"Loaded '{session.Name}' – {total} file(s)" +
                     (scan.HasUnpaired ? $" ({scan.Unpaired.Count} without reference)" : string.Empty);

        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(CanAddSession));
        AddSessionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void RemoveSession(SessionViewModel? vm)
    {
        if (vm == null) return;
        Sessions.Remove(vm);
        if (SelectedSession == vm)
            SelectedSession = Sessions.FirstOrDefault();

        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(CanAddSession));
        AddSessionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SelectSession(SessionViewModel? vm)
    {
        if (ReferenceEquals(SelectedSession, vm))
        {
            SelectedSession = null;
            return;
        }

        SelectedSession = vm;
    }

    [RelayCommand]
    private void ClearSelectedSession() => SelectedSession = null;

    [RelayCommand]
    private async Task ProcessSelectedAsync()
    {
        if (SelectedSession == null) return;
        var ct = ResetCts();
        IsBusy = true;
        StatusText = $"Processing '{SelectedSession.Name}'...";

        await SelectedSession.ProcessAsync(ct);

        IsBusy = false;
        StatusText = SelectedSession.StatusMessage;
        OnPropertyChanged(nameof(SelectedSession));
    }

    [RelayCommand]
    private async Task ProcessAllAsync()
    {
        if (Sessions.Count == 0) return;
        var ct = ResetCts();
        IsBusy = true;

        foreach (var s in Sessions)
        {
            if (ct.IsCancellationRequested) break;
            StatusText = $"Processing '{s.Name}'...";
            await s.ProcessAsync(ct);
        }

        IsBusy = false;
        StatusText = "All sessions processed";
    }

    [RelayCommand]
    private void CancelProcessing()
    {
        _cts?.Cancel();
    }

    // ── Polar frequency management ──────────────────────────────────────────

    [RelayCommand]
    private void AddPolarFrequency()
    {
        var targetSessions = Sessions
            .Where(s => s.IsProcessed)
            .ToList();

        if (targetSessions.Count == 0 || PolarFrequencies.Count >= 10)
            return;

        foreach (var session in targetSessions)
        {
            if (PolarFrequencies.Count >= 10)
                break;

            PolarFrequencies.Add(new PolarFrequency
            {
                Hz = CurrentPolarFreqHz,
                SessionId = session.Session.Id,
                SessionName = session.Name
            });
        }
    }

    [RelayCommand]
    private void AddPolarFrequencyToSession(SessionViewModel? session)
    {
        if (session == null) return;
        if (PolarFrequencies.Count >= 10) return;

        PolarFrequencies.Add(new PolarFrequency
        {
            Hz = session.PolarMarkerInputHz,
            SessionId = session.Session.Id,
            SessionName = session.Name
        });
    }

    [RelayCommand]
    private void RemovePolarFrequency(PolarFrequency? pf)
    {
        if (pf is { } item) PolarFrequencies.Remove(item);
    }

    [RelayCommand]
    private void ClearPolarFrequencies() => PolarFrequencies.Clear();

    private void UpdatePolarFrequencySessionName(SessionViewModel session)
    {
        ArgumentNullException.ThrowIfNull(session);

        Guid sessionId = session.Session.Id;
        foreach (var marker in PolarFrequencies.Where(pf => pf.SessionId == sessionId))
            marker.SessionName = session.Name;
    }
}

// ─────────────────────────────────────────────────────────────────────────────
public enum PolarLineStyle { Solid, Dashed, Dotted }

// ─────────────────────────────────────────────────────────────────────────────
public partial class PolarFrequency : ObservableObject
{
    // The 10 marker colors mirrored from PolarView.MarkerColors
    internal static readonly System.Windows.Media.Color[] Palette =
    [
        System.Windows.Media.Color.FromRgb(255, 215,   0),  //  0  Gold
        System.Windows.Media.Color.FromRgb(255, 107, 107),  //  1  Coral
        System.Windows.Media.Color.FromRgb(152, 255, 152),  //  2  Light Green
        System.Windows.Media.Color.FromRgb(221, 160, 221),  //  3  Plum
        System.Windows.Media.Color.FromRgb(135, 206, 235),  //  4  Sky Blue
        System.Windows.Media.Color.FromRgb(255, 165,   0),  //  5  Orange
        System.Windows.Media.Color.FromRgb(144, 238, 144),  //  6  Lime Green
        System.Windows.Media.Color.FromRgb(255,  20, 147),  //  7  Deep Pink
        System.Windows.Media.Color.FromRgb( 64, 224, 208),  //  8  Turquoise
        System.Windows.Media.Color.FromRgb(255, 255, 102),  //  9  Yellow
        System.Windows.Media.Color.FromRgb(100, 149, 237),  // 10  Cornflower Blue
        System.Windows.Media.Color.FromRgb(255, 127,  80),  // 11  Coral Orange
        System.Windows.Media.Color.FromRgb(186,  85, 211),  // 12  Medium Orchid
        System.Windows.Media.Color.FromRgb(  0, 255, 127),  // 13  Spring Green
        System.Windows.Media.Color.FromRgb(255, 182, 193),  // 14  Light Pink
        System.Windows.Media.Color.FromRgb(  0, 206, 209),  // 15  Dark Turquoise
    ];

    private static int _nextColorIndex = 0;

    [ObservableProperty] private double _hz = 1000;
    [ObservableProperty] private bool _isVisible = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeLabel))]
    private Guid? _sessionId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScopeLabel))]
    private string _sessionName = "All sessions";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Color))]
    private int _colorIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LineStyleLabel))]
    private PolarLineStyle _lineStyle = PolarLineStyle.Solid;

    [ObservableProperty]
    private double _lineThickness = 2.0;

    partial void OnLineThicknessChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.5, 6.0);
        if (Math.Abs(clamped - value) > 1e-6)
            LineThickness = clamped;
    }

    /// <summary>The display color for this frequency marker.</summary>
    public System.Windows.Media.Color Color => Palette[_colorIndex % Palette.Length];

    /// <summary>Short label shown on the line settings button.</summary>
    public string LineStyleLabel => _lineStyle switch
    {
        PolarLineStyle.Dashed => "Dashed",
        PolarLineStyle.Dotted => "Dotted",
        _                     => "Solid",
    };

    public string Label => $"{Hz:F0} Hz";

    public string ScopeLabel => SessionId == null ? "All" : SessionName;

    public PolarFrequency()
    {
        _colorIndex = _nextColorIndex % Palette.Length;
        _nextColorIndex++;
    }
}
