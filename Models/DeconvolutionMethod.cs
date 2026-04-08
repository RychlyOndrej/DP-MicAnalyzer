namespace MicAnalyzer.Models;

public enum DeconvolutionMethod
{
    Wiener,
    Farina,
    /// <summary>
    /// Farina ESS deconvolution without a reference recording.
    /// The inverse filter is synthesized analytically from f1/f2 and the measurement length.
    /// Only valid for ESS (exponential swept-sine) signals.
    /// </summary>
    FarinaNoRef,
    DirectFft
}
