namespace MicAnalyzer.Models;

/// <summary>
/// Window function applied to the time-domain block before FFT.
/// Affects spectral leakage vs. amplitude accuracy trade-off.
/// </summary>
public enum WindowFunction
{
    /// <summary>No windowing (rectangular). Best frequency resolution, worst leakage.</summary>
    Rectangular,

    /// <summary>Hann (von Hann). Good all-round choice – matches REW default.</summary>
    Hann,

    /// <summary>Hamming. Slightly narrower main lobe than Hann.</summary>
    Hamming,

    /// <summary>Blackman. Lower side-lobes than Hann, wider main lobe.</summary>
    Blackman,

    /// <summary>Blackman-Harris. Very low side-lobes, wider main lobe.</summary>
    BlackmanHarris,

    /// <summary>Nuttall. Even lower side-lobes than Blackman-Harris.</summary>
    Nuttall,

    /// <summary>Flat-top. Best amplitude accuracy for sine waves, poor frequency resolution.</summary>
    FlatTop,

    /// <summary>Tukey (tapered cosine). Flat centre with cosine-tapered edges. Parameter: KaiserBeta used as taper ratio ? (0–1).</summary>
    Tukey,

    /// <summary>Kaiser. Adjustable trade-off between main-lobe width and side-lobe level via KaiserBeta (?).</summary>
    Kaiser,
}
