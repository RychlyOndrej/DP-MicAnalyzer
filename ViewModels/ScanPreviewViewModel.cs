using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicAnalyzer.Services;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.IO;

namespace MicAnalyzer.ViewModels;

/// <summary>
/// Represents one row in the scan preview table.
/// </summary>
public partial class ScanPreviewItem : ObservableObject
{
    [ObservableProperty] private bool    _include = true;
    [ObservableProperty] private double  _angle;
    [ObservableProperty] private string  _role;
    [ObservableProperty] private string  _refFileName;
    [ObservableProperty] private string? _refFullPath;

    public string FileName { get; }
    public string FullPath { get; }

    /// <summary>
    /// One-line WAV metadata string, e.g. "44.1 kHz · 24-bit · mono · 2.50 s".
    /// Read from file header only.
    /// </summary>
    public string WavInfoSummary { get; }

    public ScanPreviewItem(string fullPath, double angle, string? refFullPath)
    {
        FullPath     = fullPath;
        FileName     = Path.GetFileName(fullPath);
        _refFullPath = refFullPath;
        _angle       = angle;
        _role        = refFullPath != null ? "Paired" : "No ref";
        _refFileName = refFullPath != null ? Path.GetFileName(refFullPath) : "(none)";
        WavInfoSummary = ReadWavInfoSummary(fullPath);
    }

    private static string ReadWavInfoSummary(string path)
    {
        try
        {
            using var reader = new NAudio.Wave.WaveFileReader(path);
            var fmt = reader.WaveFormat;
            string channels = fmt.Channels == 1 ? "mono"
                            : fmt.Channels == 2 ? "stereo"
                            : $"{fmt.Channels}ch";
            return $"{fmt.SampleRate / 1000.0:G5} kHz  ·  {fmt.BitsPerSample}-bit  ·  {channels}  ·  {reader.TotalTime.TotalSeconds:F2} s";
        }
        catch
        {
            return string.Empty;
        }
    }

    partial void OnRefFullPathChanged(string? value)
    {
        Role        = value != null ? "Paired"                      : "No ref";
        RefFileName = value != null ? Path.GetFileName(value) : "(none)";
    }

    [RelayCommand]
    private void BrowseRef()
    {
        var dlg = new OpenFileDialog
        {
            Title           = $"Select reference WAV for {FileName}",
            Filter          = "WAV files|*.wav",
            CheckFileExists = true,
        };
        if (RefFullPath != null)
            dlg.InitialDirectory = Path.GetDirectoryName(RefFullPath);

        if (dlg.ShowDialog() == true)
            RefFullPath = dlg.FileName;
    }

    [RelayCommand]
    private void ClearRef() => RefFullPath = null;
}

/// <summary>
/// ViewModel for the scan preview and confirmation dialog.
/// </summary>
public partial class ScanPreviewViewModel : ObservableObject
{
    public string FolderName { get; }
    private readonly string _folderPath;

    public ObservableCollection<ScanPreviewItem> Items { get; } = new();

    [ObservableProperty] private string _warningText      = string.Empty;
    [ObservableProperty] private bool   _confirmed        = false;
    [ObservableProperty] private bool   _emptyStateVisible = true;

    public ScanPreviewViewModel(string folder, FolderScanResult scan)
    {
        _folderPath = folder;
        FolderName  = Path.GetFileName(folder);

        var all = scan.Paired
            .Select(p => new ScanPreviewItem(p.measurement, p.angle, p.reference))
            .Concat(scan.Unpaired
                .Select(u => new ScanPreviewItem(u.measurement, u.angle, null)))
            .OrderBy(i => i.Angle);

        foreach (var item in all)
            TrackItem(item);

        Items.CollectionChanged += (_, _) => RefreshState();
        RefreshState();
    }

    private void TrackItem(ScanPreviewItem item)
    {
        item.PropertyChanged += (_, _) => RefreshState();
        Items.Add(item);
    }

    private void RefreshState()
    {
        EmptyStateVisible = Items.Count == 0;
        int noRef = Items.Count(i => i.Include && i.RefFullPath == null);
        WarningText = noRef > 0
            ? $"{noRef} file(s) have no reference - they will use Direct FFT only."
            : string.Empty;
    }

    [RelayCommand]
    private void SelectAll()  { foreach (var i in Items) i.Include = true;  }

    [RelayCommand]
    private void SelectNone() { foreach (var i in Items) i.Include = false; }

    [RelayCommand]
    private void AddMeasurement()
    {
        var measDlg = new OpenFileDialog
        {
            Title            = "Select measurement WAV",
            Filter           = "WAV files|*.wav",
            CheckFileExists  = true,
            InitialDirectory = _folderPath,
        };
        if (measDlg.ShowDialog() != true) return;

        string measPath   = measDlg.FileName;
        string measFolder = Path.GetDirectoryName(measPath) ?? _folderPath;
        double angle      = AngleParser.TryParse(measPath) ?? 0.0;

        var refDlg = new OpenFileDialog
        {
            Title            = "Select reference WAV (optional - Cancel to skip)",
            Filter           = "WAV files|*.wav",
            CheckFileExists  = true,
            InitialDirectory = measFolder,
        };
        string? refPath = refDlg.ShowDialog() == true ? refDlg.FileName : null;

        TrackItem(new ScanPreviewItem(measPath, angle, refPath));
    }

    [RelayCommand]
    private void Confirm() => Confirmed = true;

    public FolderScanResult BuildResult()
    {
        var paired   = new List<(string measurement, string reference, double angle)>();
        var unpaired = new List<(string measurement, double angle)>();

        foreach (var item in Items)
        {
            if (!item.Include) continue;
            if (item.RefFullPath != null)
                paired.Add((item.FullPath, item.RefFullPath, item.Angle));
            else
                unpaired.Add((item.FullPath, item.Angle));
        }

        return new FolderScanResult { Paired = paired, Unpaired = unpaired };
    }
}
