using MicAnalyzer.Models;
using System.IO;
using System.Text.Json;

namespace MicAnalyzer.Services;

/// <summary>
/// Persists user preferences (last-used session defaults + display ranges) to
/// %APPDATA%\MicAnalyzer\settings.json so they survive app restarts.
/// </summary>
public class AppSettings
{
    private static readonly string SettingsPath =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MicAnalyzer", "settings.json");

    private static readonly JsonSerializerOptions JsonOpts =
        new() { WriteIndented = true };

    // ?? Session defaults ???????????????????????????????????????????????????
    public DeconvolutionMethod LastMethod      { get; set; } = DeconvolutionMethod.Wiener;
    public WindowFunction      LastWindow      { get; set; } = WindowFunction.Hann;
    public double              LastWienerLambda { get; set; } = 1e-6;
    public double              LastFarinaF1    { get; set; } = 20;
    public double              LastFarinaF2    { get; set; } = 20000;
    public bool                LastIrWindowAuto { get; set; } = true;
    public double              LastIrWindowMs  { get; set; } = 500;
    public double              LastLeftWindowMs { get; set; } = 5;
    public WindowFunction      LastLeftWindow   { get; set; } = WindowFunction.Rectangular;
    public double              LastKaiserBeta   { get; set; } = 6.0;

    // ?? Display defaults ???????????????????????????????????????????????????
    public double     FreqMin      { get; set; } = 20;
    public double     FreqMax      { get; set; } = 20000;
    public double     DbMin        { get; set; } = -60;
    public double     DbMax        { get; set; } = 20;
    public YAxisMode  YAxisMode    { get; set; } = YAxisMode.dBFS;
    public FrequencyAxisScale FrequencyAxisScale { get; set; } = FrequencyAxisScale.Log;
    /// <summary>Offset added to dBFS to convert to dB SPL (mic sensitivity calibration).</summary>
    public double     SplOffsetDb  { get; set; } = 94.0;
    public PolarZeroPosition PolarZeroPosition { get; set; } = PolarZeroPosition.Top;

    // ?? Singleton ??????????????????????????????????????????????????????????
    private static AppSettings? _instance;
    public static AppSettings Instance => _instance ??= Load();

    // ?? Load / Save ????????????????????????????????????????????????????????

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch { /* ignore corrupt file */ }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { /* ignore */ }
    }

    /// <summary>Apply current session defaults to a freshly created <see cref="MeasurementSession"/>.</summary>
    public void ApplyTo(MeasurementSession session)
    {
        session.Window        = LastWindow;
        session.WienerLambda  = LastWienerLambda;
        session.FarinaF1      = LastFarinaF1;
        session.FarinaF2      = LastFarinaF2;
        session.IrWindowAuto  = LastIrWindowAuto;
        session.IrWindowMs    = LastIrWindowMs;
        session.LeftWindowMs  = LastLeftWindowMs;
        session.LeftWindow    = LastLeftWindow;
        session.KaiserBeta    = LastKaiserBeta;
    }

    /// <summary>Update the stored session defaults from a <see cref="MeasurementSession"/> (call after processing).</summary>
    public void UpdateFrom(MeasurementSession session)
    {
        // Never persist DirectFft as the saved method – it is a per-session fallback
        // for files without a reference, not a user preference.
        if (session.Method != DeconvolutionMethod.DirectFft)
            LastMethod = session.Method;

        LastWindow        = session.Window;
        LastWienerLambda  = session.WienerLambda;
        LastFarinaF1      = session.FarinaF1;
        LastFarinaF2      = session.FarinaF2;
        LastIrWindowAuto  = session.IrWindowAuto;
        LastIrWindowMs    = session.IrWindowMs;
        LastLeftWindowMs  = session.LeftWindowMs;
        LastLeftWindow    = session.LeftWindow;
        LastKaiserBeta    = session.KaiserBeta;
        Save();
    }
}
