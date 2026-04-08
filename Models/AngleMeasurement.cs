using MicAnalyzer.Services;
using System.IO;

namespace MicAnalyzer.Models;

/// <summary>
/// Represents a single WAV measurement at a specific angle,
/// optionally paired with a reference WAV for deconvolution.
/// When no reference is available only direct FFT analysis is possible.
/// </summary>
public class AngleMeasurement
{
    public double AngleDegrees { get; set; }
    public string MeasurementFilePath { get; set; } = string.Empty;

    /// <summary>
    /// Path to the reference WAV. Null when no reference was found.
    /// Without a reference, sweep deconvolution is impossible – only direct FFT is used.
    /// </summary>
    public string? ReferenceFilePath { get; set; }

    /// <summary>True when a reference WAV is available for deconvolution.</summary>
    public bool HasReference => !string.IsNullOrEmpty(ReferenceFilePath);

    /// <summary>
    /// WAV metadata read from the file header (sample rate, bit depth, channels, duration).
    /// Populated lazily by <see cref="EnsureWavInfo"/>.
    /// </summary>
    public WavInfo? MeasurementInfo { get; set; }

    /// <summary>Computed after processing.</summary>
    public DeconvolutionResult? Result { get; set; }

    /// <summary>
    /// Read WAV header metadata if not already loaded.
    /// Uses a lightweight header-only read (no sample data).
    /// </summary>
    public void EnsureWavInfo()
    {
        if (MeasurementInfo != null) return;
        if (!File.Exists(MeasurementFilePath)) return;
        try
        {
            using var reader = new NAudio.Wave.WaveFileReader(MeasurementFilePath);
            var fmt = reader.WaveFormat;
            MeasurementInfo = new WavInfo(
                fmt.SampleRate,
                fmt.BitsPerSample,
                fmt.Channels,
                reader.TotalTime);
        }
        catch { /* ignore unreadable files */ }
    }

    public override string ToString() => $"{AngleDegrees:F0}°";
}
