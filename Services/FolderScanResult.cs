namespace MicAnalyzer.Services;

/// <summary>Result of scanning a measurement folder.</summary>
public sealed class FolderScanResult
{
    /// <summary>Measurement files that have a matching reference WAV.</summary>
    public List<(string measurement, string reference, double angle)> Paired { get; init; } = [];

    /// <summary>
    /// Measurement files for which no reference could be found.
    /// These can only be processed with direct FFT (no deconvolution).
    /// </summary>
    public List<(string measurement, double angle)> Unpaired { get; init; } = [];

    public bool HasPaired   => Paired.Count   > 0;
    public bool HasUnpaired => Unpaired.Count > 0;
}
