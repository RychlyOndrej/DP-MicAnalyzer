using MicAnalyzer.Services;

namespace MicAnalyzer.Models;

public class DeconvolutionResult
{
    public int SampleRate { get; set; }

    public double[] ImpulseResponse { get; set; } = Array.Empty<double>();
    public double[] FrequencyAxis   { get; set; } = Array.Empty<double>();
    public System.Numerics.Complex[] Spectrum { get; set; } = Array.Empty<System.Numerics.Complex>();

    /// <summary>Currently displayed magnitude (dB) – may be smoothed.</summary>
    public double[] MagnitudeDb { get; set; } = Array.Empty<double>();

    /// <summary>Original unsmoothed FFT magnitude (dB) – never overwritten after first save.</summary>
    public double[] RawMagnitudeDb { get; set; } = Array.Empty<double>();

    public double[] PhaseDeg     { get; set; } = Array.Empty<double>();
    public double[] GroupDelayMs { get; set; } = Array.Empty<double>();

    public bool IsDirectFft { get; set; }

    /// <summary>FFT size used during processing (number of complex points).</summary>
    public int FftSize { get; set; }

    /// <summary>
    /// Time offset in ms from the start of <see cref="ImpulseResponse"/> to the IR peak.
    /// The peak is at sample index = IrPeakOffsetMs * SampleRate / 1000.
    /// </summary>
    public double IrPeakOffsetMs { get; set; } = 0;

    /// <summary>Octave fraction that produced the current <see cref="MagnitudeDb"/> (0 = unsmoothed).</summary>
    public double AppliedSmoothing { get; set; } = 0;

    public string? CacheFilePath { get; set; }

    // ── Lazy-loading ──────────────────────────────────────────────────────

    private readonly object _loadLock = new();

    public void EnsureLoaded()
    {
        // Fast path: already loaded (no lock needed for the read)
        if (FrequencyAxis.Length > 0) return;
        if (CacheFilePath == null) return;

        // Slow path: acquire lock and check again (double-checked locking)
        lock (_loadLock)
        {
            if (FrequencyAxis.Length > 0) return;

            var loaded = ResultCache.Load(CacheFilePath);
            if (loaded == null) return;

            ImpulseResponse  = loaded.ImpulseResponse;
            FrequencyAxis    = loaded.FrequencyAxis;
            MagnitudeDb      = loaded.MagnitudeDb;
            RawMagnitudeDb   = loaded.RawMagnitudeDb;
            PhaseDeg         = loaded.PhaseDeg;
            GroupDelayMs     = loaded.GroupDelayMs;
            Spectrum         = loaded.Spectrum;
            AppliedSmoothing = loaded.AppliedSmoothing;
            IrPeakOffsetMs   = loaded.IrPeakOffsetMs;
        }
    }

    // ── Smoothing ─────────────────────────────────────────────────────────

    public void ApplySmoothing(double octaveFraction)
    {
        EnsureLoaded();
        if (FrequencyAxis.Length == 0) return;

        MagnitudeDb      = octaveFraction > 0 ? ComputeSmoothed(octaveFraction) : (double[])RawMagnitudeDb.Clone();
        AppliedSmoothing = octaveFraction;

        if (CacheFilePath != null)
        {
            ResultCache.Update(this);
            ResultCache.FreeMemory(this);
        }
    }

    // ── Interpolation ─────────────────────────────────────────────────────

    /// <summary>
    /// Returns the magnitude in dB at the given frequency, interpolated in the
    /// linear amplitude domain (not dB) to preserve peak heights.
    /// </summary>
    public double GetMagnitudeDbAt(double hz)
    {
        EnsureLoaded();
        if (FrequencyAxis.Length == 0) return double.NaN;
        if (hz <= FrequencyAxis[0])  return MagnitudeDb[0];
        if (hz >= FrequencyAxis[^1]) return MagnitudeDb[^1];

        int lo = Array.BinarySearch(FrequencyAxis, hz);
        if (lo >= 0) return MagnitudeDb[lo];
        lo = ~lo - 1;
        int hi = lo + 1;

        double t = (hz - FrequencyAxis[lo]) / (FrequencyAxis[hi] - FrequencyAxis[lo]);

        // Interpolate in linear amplitude domain – consistent with the rest of the pipeline
        double linLo = Math.Pow(10.0, MagnitudeDb[lo] / 20.0);
        double linHi = Math.Pow(10.0, MagnitudeDb[hi] / 20.0);
        double lin   = linLo + t * (linHi - linLo);
        return lin > 1e-12 ? 20.0 * Math.Log10(lin) : -200.0;
    }

    // ── Core smoothing algorithm ──────────────────────────────────────────

    private double[] ComputeSmoothed(double octaveFraction)
    {
        int n = RawMagnitudeDb.Length;
        var result = new double[n];

        double halfWidth = octaveFraction / 2.0;

        var power = new double[n];
        for (int i = 0; i < n; i++)
            power[i] = Math.Pow(10.0, RawMagnitudeDb[i] / 10.0);

        var log2Freq = new double[n];
        for (int i = 0; i < n; i++)
            log2Freq[i] = FrequencyAxis[i] > 0 ? Math.Log2(FrequencyAxis[i]) : double.NegativeInfinity;

        double freqFactorLo = Math.Pow(2.0, -halfWidth);
        double freqFactorHi = Math.Pow(2.0, +halfWidth);
        double invHalfWidth = halfWidth > 0 ? 1.0 / halfWidth : 0.0;

        int lo = 0, hi = 0;

        for (int i = 0; i < n; i++)
        {
            double fc = FrequencyAxis[i];
            if (fc <= 0) { result[i] = RawMagnitudeDb[i]; continue; }

            double fLo = fc * freqFactorLo;
            double fHi = fc * freqFactorHi;

            while (hi < n - 1 && FrequencyAxis[hi + 1] <= fHi) hi++;
            while (lo < hi && FrequencyAxis[lo] < fLo) lo++;
            if (lo > hi) lo = hi;

            double log2fc = log2Freq[i];
            double weightedSum = 0.0, weightTotal = 0.0;

            for (int j = lo; j <= hi; j++)
            {
                if (FrequencyAxis[j] <= 0) continue;

                double logDist = Math.Abs(log2Freq[j] - log2fc) * invHalfWidth;
                if (logDist > 1.0) continue;

                double w = 0.5 * (1.0 + Math.Cos(Math.PI * logDist));
                weightedSum += power[j] * w;
                weightTotal += w;
            }

            double avgPower = weightTotal > 1e-12 ? weightedSum / weightTotal : power[i];
            result[i] = avgPower > 1e-20 ? 10.0 * Math.Log10(avgPower) : -200.0;
        }

        return result;
    }
}
