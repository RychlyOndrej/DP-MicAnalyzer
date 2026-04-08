using System.Collections.ObjectModel;

namespace MicAnalyzer.Models;

/// <summary>
/// Represents one measurement session loaded from a folder with multiple angles.
/// </summary>
public class MeasurementSession
{
    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; set; } = "Session";
    public string FolderPath { get; set; } = string.Empty;

    /// <summary>Session color index (0..15) for consistent coloring across views.</summary>
    public int ColorIndex { get; set; }

    /// <summary>Line thickness in pixels used when drawing curves in chart views.</summary>
    public double LineThickness { get; set; } = 1.5;

    /// <summary>Line dash pattern used when drawing curves in chart views.</summary>
    public SessionLinePattern LinePattern { get; set; } = SessionLinePattern.Solid;

    public DeconvolutionMethod Method { get; set; } = DeconvolutionMethod.Wiener;

    /// <summary>
    /// Optional path to a single reference WAV used for angles without per-angle references.
    /// Typically this is the shared playback recording from the same capture setup.
    /// Time alignment is approximate and compensated via onset detection.
    /// </summary>
    public string? GlobalReferenceFilePath { get; set; }

    /// <summary>Window function applied before FFT. Hann matches REW default.</summary>
    public WindowFunction Window { get; set; } = WindowFunction.Hann;

    // Farina parameters
    public double FarinaF1 { get; set; } = 20;
    public double FarinaF2 { get; set; } = 20000;

    // Wiener regularization
    public double WienerLambda { get; set; } = 1e-6;

    /// <summary>
    /// When true the IR window is chosen automatically based on the recording length.
    /// When false <see cref="IrWindowMs"/> is used as-is.
    /// </summary>
    public bool IrWindowAuto { get; set; } = true;

    /// <summary>Length of the right IR window after the peak (ms).</summary>
    public double IrWindowMs { get; set; } = 500;

    /// <summary>
    /// Length of the left IR window before the peak (ms).
    /// 0 = no pre-peak region included. Rectangular = flat (no taper), same as original behaviour.
    /// </summary>
    public double LeftWindowMs { get; set; } = 5;

    /// <summary>Window function applied to the left (pre-peak) side of the IR. Rectangular = no taper.</summary>
    public WindowFunction LeftWindow { get; set; } = WindowFunction.Rectangular;

    /// <summary>
    /// Shape parameter used by parametric windows:
    /// for Kaiser it is ? (typical 4–10, default 6),
    /// for Tukey it is ? in range 0–1 (0 = rectangular, 1 = Hann).
    /// </summary>
    public double KaiserBeta { get; set; } = 6.0;

    /// <summary>
    /// When true, trim window is detected automatically from signal activity.
    /// When false, <see cref="TrimStartMs"/> and <see cref="TrimEndMs"/> are used.
    /// </summary>
    public bool TrimAuto { get; set; } = true;

    /// <summary>Trim start in ms from the beginning of the file (used when <see cref="TrimAuto"/> is false).</summary>
    public double TrimStartMs { get; set; } = 0;

    /// <summary>
    /// Trim end in ms from the beginning of the file (used when <see cref="TrimAuto"/> is false).
    /// 0 or negative means "use entire file from TrimStartMs onward".
    /// </summary>
    public double TrimEndMs { get; set; } = 0;

    public ObservableCollection<AngleMeasurement> Angles { get; } = new();

    public bool IsProcessed => Angles.Any(a => a.Result != null);

    // Metadata
    public DateTime LoadedAt { get; set; }
    public string? Notes { get; set; }
}
