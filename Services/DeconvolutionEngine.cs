using MathNet.Numerics;
using MathNet.Numerics.IntegralTransforms;
using MicAnalyzer.Models;
using System.Diagnostics;
using System.Numerics;

namespace MicAnalyzer.Services;

/// <summary>
/// Computes impulse response and frequency response from measurement + reference WAVs.
/// Supports:
///   - Wiener deconvolution (regularized, works with any stimulus)
///   - Farina swept-sine (ESS) deconvolution with user-specified f1/f2
///   - Farina ESS deconvolution without a reference (inverse filter synthesized analytically)
/// </summary>
public static class DeconvolutionEngine
{
    /// <summary>
    /// Offset applied to automatic trim detection:
    /// onset +150 ms for start, outset -150 ms for end.
    /// </summary>
    private const int DetectionTrimOffsetMs = 150;

    /// <summary>
    /// Target CPU usage for parallel deconvolution by limiting worker count.
    /// </summary>
    private const double TargetCpuUtilization = 0.85;

    /// <summary>
    /// Keep some logical CPUs free so the OS/UI remain responsive.
    /// </summary>
    private const int ReservedLogicalCpusLowCore = 1;
    private const int ReservedLogicalCpusHighCore = 2;

    static DeconvolutionEngine()
    {
        int maxWorkers = GetRecommendedMaxDegreeOfParallelism();
        Control.MaxDegreeOfParallelism = maxWorkers;
        TryApplyProcessAffinityLimit(maxWorkers);
    }

    // ─── Public API ────────────────────────────────────────────────────────

    public static async Task<DeconvolutionResult> ProcessAsync(
        AngleMeasurement angle,
        DeconvolutionMethod method,
        WindowFunction window = WindowFunction.Hann,
        double wienerLambda = 1e-6,
        double farinaF1 = 20,
        double farinaF2 = 20000,
        double irWindowMs = 500,
        bool trimAuto = true,
        double trimStartMs = 0,
        double trimEndMs = 0,
        double leftWindowMs = 5,
        WindowFunction leftWindow = WindowFunction.Rectangular,
        double kaiserBeta = 6.0,
        IProgress<string>? progress = null)
    {
        return await Task.Run(() =>
        {
            // DirectFft: explicit selection, OR no reference for a method that needs one
            bool needsRef = method == DeconvolutionMethod.Wiener ||
                            method == DeconvolutionMethod.Farina;

            if (method == DeconvolutionMethod.DirectFft ||
                (needsRef && !angle.HasReference))
            {
                if (needsRef && !angle.HasReference)
                    progress?.Report(
                        $"⚠ {method} requires a reference file for {angle.AngleDegrees}° – " +
                        $"falling back to Direct FFT.");

                progress?.Report($"Loading WAV for {angle.AngleDegrees}°...");
                var data = WavLoader.Load(angle.MeasurementFilePath);

                progress?.Report(
                    $"{angle.AngleDegrees}°: {data.Info.SampleRate} Hz, " +
                    $"{data.Info.BitDepth}-bit, {data.Info.Channels}ch, " +
                    $"{data.Info.Duration.TotalSeconds:F2}s – computing FFT...");

                var (trimmedSamples, _, _) = ApplyTrim(data.Samples, data.SampleRate, null, trimAuto, trimStartMs, trimEndMs);
                return ComputeDirectFft(trimmedSamples, data.SampleRate, window, farinaF1, farinaF2,
                                        kaiserBeta, irWindowMs, leftWindowMs, leftWindow);
            }

            // Farina without reference: synthesize the inverse filter from the signal itself
            if (method == DeconvolutionMethod.FarinaNoRef)
            {
                if (angle.HasReference)
                {
                    progress?.Report(
                        $"Farina (no reference): reference found for {angle.AngleDegrees}° – using it for robust ESS deconvolution...");

                    var (meas2, refSig2, sr2) = WavLoader.LoadPair(angle.MeasurementFilePath, angle.ReferenceFilePath!);
                    var (trimMeas2, trimRef2, _) = ApplyTrim(meas2, sr2, refSig2, trimAuto, trimStartMs, trimEndMs);

                    double[] irRef = FarinaDeconvolve(trimMeas2, trimRef2, farinaF1, farinaF2);
                    progress?.Report($"Computing spectrum for {angle.AngleDegrees}°...");
                    return ComputeResult(irRef, sr2, window, irWindowMs, leftWindowMs, leftWindow, kaiserBeta, farinaF1, farinaF2);
                }

                progress?.Report(
                    $"⚠ Farina (no reference) – only valid for ESS sweep signals! " +
                    $"Loading measurement for {angle.AngleDegrees}°...");

                var data = WavLoader.Load(angle.MeasurementFilePath);

                float[] trimmedSamples;
                int startSample;

                if (trimAuto)
                {
                    trimmedSamples = data.Samples;
                    int offsetSamples = Math.Max(1, (int)Math.Round(data.SampleRate * DetectionTrimOffsetMs / 1000.0));
                    startSample = Math.Clamp(FindOnset(data.Samples, data.SampleRate) + offsetSamples, 0, Math.Max(0, data.Samples.Length - 1));
                }
                else
                {
                    var trim = ApplyTrim(data.Samples, data.SampleRate, null, false, trimStartMs, trimEndMs);
                    trimmedSamples = trim.meas;
                    startSample = trim.startSample;
                }


                // Refine sweep duration using detected active signal span.

                // 1) Detect end of the active signal (ignore trailing decay/noise).
                int offsetForOutset = Math.Max(1, (int)Math.Round(data.SampleRate * DetectionTrimOffsetMs / 1000.0));
                int detectedEndSample = FindOutset(data.Samples, data.SampleRate, startSample);
                int endSample = Math.Clamp(detectedEndSample - offsetForOutset, startSample + 1, data.Samples.Length);
                int activeSamples = endSample - startSample;
                double activeSeconds = (double)activeSamples / data.SampleRate;

                // 2) Snap detected duration to the nearest 0.5 s (common sweep generator steps).
                double expectedSeconds = Math.Round(activeSeconds * 2.0) / 2.0;

                // If snap error is too large, keep the raw detected value.
                if (Math.Abs(activeSeconds - expectedSeconds) > 0.2)
                {
                    expectedSeconds = activeSeconds;
                }

                int sweepDurationSamples = (int)(expectedSeconds * data.SampleRate);

                // Final fallback if detection fails.
                if (sweepDurationSamples <= 0) sweepDurationSamples = trimmedSamples.Length;

                // ──────────────────────────────────────────────────────────

                progress?.Report($"Deconvolving {angle.AngleDegrees}° using synthesized ESS inverse filter ({expectedSeconds:F2}s)...");

                // Call with the refined sweep duration.
                double[] ir = FarinaDeconvolveNoRef(trimmedSamples, data.SampleRate, farinaF1, farinaF2, sweepDurationSamples);

                progress?.Report($"Computing spectrum for {angle.AngleDegrees}°...");
                return ComputeResult(ir, data.SampleRate, window, irWindowMs, leftWindowMs, leftWindow, kaiserBeta, farinaF1, farinaF2);
            }

            progress?.Report($"Loading WAVs for {angle.AngleDegrees}°...");
            var (meas, refSig, sr) = WavLoader.LoadPair(angle.MeasurementFilePath, angle.ReferenceFilePath!);

            var (trimMeas, trimRef, _) = ApplyTrim(meas, sr, refSig, trimAuto, trimStartMs, trimEndMs);

            progress?.Report($"Deconvolving {angle.AngleDegrees}°...");
            double[] ir2 = method switch
            {
                DeconvolutionMethod.Wiener => WienerDeconvolve(trimMeas, trimRef, wienerLambda),
                DeconvolutionMethod.Farina => FarinaDeconvolve(trimMeas, trimRef, farinaF1, farinaF2),
                _ => throw new ArgumentOutOfRangeException(nameof(method))
            };

            progress?.Report($"Computing spectrum for {angle.AngleDegrees}°...");
            return ComputeResult(ir2, sr, window, irWindowMs, leftWindowMs, leftWindow, kaiserBeta, farinaF1, farinaF2);
        });
    }

    /// <summary>
    /// Trim measurement and optional reference to the selected time window.
    /// Auto mode uses onset/outset detection with <see cref="DetectionTrimOffsetMs"/>.
    /// Manual mode uses <paramref name="trimStartMs"/> and <paramref name="trimEndMs"/>.
    /// </summary>
    private static (float[] meas, float[] refSig, int startSample) ApplyTrim(
        float[] meas, int sr, float[]? refSig,
        bool trimAuto, double trimStartMs, double trimEndMs)
    {
        int totalSamples = meas.Length;

        int startSample, endSample;

        if (trimAuto)
        {
            int offsetSamples = Math.Max(1, (int)Math.Round(sr * DetectionTrimOffsetMs / 1000.0));

            // Prefer reference for onset detection; fall back to measurement
            var onsetSignal = refSig ?? meas;

            int rawOnset = FindOnset(onsetSignal, sr);
            startSample = Math.Clamp(rawOnset + offsetSamples, 0, Math.Max(0, totalSamples - 1));

            int rawOutset = FindOutset(meas, sr, startSample);
            endSample = Math.Clamp(rawOutset - offsetSamples, startSample + 1, totalSamples);
        }
        else
        {
            startSample = (int)Math.Round(trimStartMs * sr / 1000.0);
            startSample = Math.Clamp(startSample, 0, totalSamples - 1);

            endSample = trimEndMs > 0
                ? (int)Math.Round(trimEndMs * sr / 1000.0)
                : totalSamples;
            endSample = Math.Clamp(endSample, startSample + 1, totalSamples);
        }

        var trimmedMeas = meas[startSample..endSample];

        float[] trimmedRef;
        if (refSig != null && refSig.Length > 0)
        {
            int refStart = Math.Min(startSample, refSig.Length);
            int refEnd   = Math.Min(endSample,   refSig.Length);
            var refSlice = refSig[refStart..refEnd];

            if (refSlice.Length == trimmedMeas.Length)
            {
                trimmedRef = refSlice;
            }
            else
            {
                trimmedRef = new float[trimmedMeas.Length];
                refSlice.CopyTo(trimmedRef.AsSpan(0, Math.Min(refSlice.Length, trimmedRef.Length)));
            }
        }
        else
        {
            trimmedRef = Array.Empty<float>();
        }

        return (trimmedMeas, trimmedRef, startSample);
    }

    // ─── Direct FFT (no reference) ────────────────────────────────────────

  
    private static DeconvolutionResult ComputeDirectFft(float[] samples, int sr, WindowFunction window,
                                                         double f1, double f2, double kaiserBeta,
                                                         double irWindowMs, double leftWindowMs,
                                                         WindowFunction leftWindow)
    {
        int onset     = FindOnset(samples, sr);
        int available = samples.Length - onset;
        if (available < 2)
        {
            onset     = 0;
            available = samples.Length;
        }

        // ── Analysis window + full-length FFT ────────────────────────────
        int fftLen = NextPow2(available);
        int half   = fftLen / 2 + 1;

        var win = BuildWindowCoeffs(available, window, kaiserBeta);
        double wSum   = 0;
        double wSumSq = 0;
        foreach (double w in win) { wSum += w; wSumSq += w * w; }
        // Coherent-gain normalisation: 1/Σw  → correct absolute amplitude for
        // tonal signals (multitone / const-tone). Energy norm 1/√Σw² would only
        // be correct for noise-power measurements.
        double norm = wSum > 1e-12 ? 1.0 / wSum : 1.0;

        var cplx = new Complex[fftLen];
        for (int i = 0; i < available; i++)
            cplx[i] = new Complex(samples[onset + i] * win[i], 0);

        Fourier.Forward(cplx, FourierOptions.NoScaling);

        // ── Linear-frequency magnitude & phase ────────────────────────────
        var linFreqs    = new double[half];
        var linMagDb    = new double[half];
        var linPhaseRaw = new double[half];

        for (int k = 0; k < half; k++)
        {
            linFreqs[k] = (double)k * sr / fftLen;
            double amp  = cplx[k].Magnitude * norm;
            // One-sided spectrum: bins 1…N/2-1 each represent a conjugate pair,
            // so multiply by 2 (not √2) to recover the correct single-sided amplitude.
            if (k > 0 && k < half - 1) amp *= 2.0;
            linMagDb[k]    = amp > 1e-12 ? 20.0 * Math.Log10(amp) : -200.0;
            linPhaseRaw[k] = (cplx[k] * norm).Phase;
        }

        double[] linPhase = UnwrapPhase(linPhaseRaw);
        for (int k = 0; k < half; k++) linPhase[k] *= 180.0 / Math.PI;

        double plotF2 = sr / 2.0;
        var (logFreqs, logMag, logPhase) = ResampleToLogBins(
            linFreqs, linMagDb, linPhase, 10.0, plotF2, 2000, usePeakHold: true);

        var gd = ComputeGroupDelay(logPhase, logFreqs);

        // ── IR: extract signal block from onset and apply IR windowing ────
        // Build a raw IR from the onset-trimmed signal, then run it through
        // the same window/trim pipeline as Wiener/Farina so that irWindowMs,
        // leftWindowMs and leftWindow are consistently honoured.
        var rawIr = new double[available];
        for (int i = 0; i < available; i++)
            rawIr[i] = samples[onset + i];

        var windowed = ComputeResult(rawIr, sr, window, irWindowMs, leftWindowMs, leftWindow,
                                     kaiserBeta, 10.0, plotF2);

        // Overwrite spectrum/FR data with the analysis-window result (more accurate
        // for multitone / const-tone), but keep the properly windowed IR.
        return new DeconvolutionResult
        {
            SampleRate      = sr,
            FftSize         = fftLen,
            ImpulseResponse = windowed.ImpulseResponse,
            IrPeakOffsetMs  = windowed.IrPeakOffsetMs,
            FrequencyAxis   = logFreqs,
            Spectrum        = cplx[..half],
            MagnitudeDb     = logMag,
            PhaseDeg        = logPhase,
            GroupDelayMs    = gd,
            IsDirectFft     = true
        };
    }

    /// <summary>
    /// Find the first sample index where the signal is clearly active.
    /// Block size is derived from the actual sample rate (~10 ms blocks).
    /// Uses 10 % of global RMS as threshold.
    /// </summary>
    private static int FindOnset(ReadOnlySpan<float> signal, int sr)
    {
        if (signal.Length == 0) return 0;

        double sumSq = 0;
        foreach (float s in signal) sumSq += s * s;
        double globalRms = Math.Sqrt(sumSq / signal.Length);

        double threshold = globalRms * 0.10;
        if (threshold < 1e-9) return 0;

        // ~10 ms blocks at the actual sample rate
        int blockSize = Math.Max(1, sr / 100);
        for (int i = 0; i + blockSize <= signal.Length; i += blockSize)
        {
            double bSq = 0;
            for (int j = i; j < i + blockSize; j++) bSq += signal[j] * signal[j];
            if (Math.Sqrt(bSq / blockSize) >= threshold)
                return i;
        }

        return 0;
    }

    private static int FindOnset(ReadOnlySpan<double> signal, int sr)
    {
        if (signal.Length == 0) return 0;

        double sumSq = 0;
        foreach (double s in signal) sumSq += s * s;
        double globalRms = Math.Sqrt(sumSq / signal.Length);

        double threshold = globalRms * 0.10;
        if (threshold < 1e-9) return 0;

        int blockSize = Math.Max(1, sr / 100);
        for (int i = 0; i + blockSize <= signal.Length; i += blockSize)
        {
            double bSq = 0;
            for (int j = i; j < i + blockSize; j++) bSq += signal[j] * signal[j];
            if (Math.Sqrt(bSq / blockSize) >= threshold)
                return i;
        }

        return 0;
    }

    /// <summary>
    /// Finds the end of the active signal by scanning from the tail toward onset.
    /// Uses ~10 ms RMS blocks and a threshold of 20% of active-signal RMS.
    /// </summary>
    private static int FindOutset(ReadOnlySpan<float> signal, int sr, int onset)
    {
        if (signal.Length == 0 || onset >= signal.Length) return signal.Length;

        // Compute RMS of the active segment to derive a robust threshold.
        double sumSq = 0;
        for (int i = onset; i < signal.Length; i++) sumSq += signal[i] * signal[i];
        double rms = Math.Sqrt(sumSq / (signal.Length - onset));

        // Strong sweep ending should be clearly above room decay.
        double threshold = rms * 0.20;
        if (threshold < 1e-9) return signal.Length;

        int blockSize = Math.Max(1, sr / 100); // ~10 ms blocks
        for (int i = signal.Length - blockSize; i >= onset; i -= blockSize)
        {
            double bSq = 0;
            for (int j = i; j < i + blockSize; j++) bSq += signal[j] * signal[j];
            if (Math.Sqrt(bSq / blockSize) >= threshold)
                return i + blockSize;
        }

        return signal.Length;
    }

    private static int FindOutset(ReadOnlySpan<double> signal, int sr, int onset)
    {
        if (signal.Length == 0 || onset >= signal.Length) return signal.Length;

        double sumSq = 0;
        for (int i = onset; i < signal.Length; i++) sumSq += signal[i] * signal[i];
        double rms = Math.Sqrt(sumSq / (signal.Length - onset));

        double threshold = rms * 0.20;
        if (threshold < 1e-9) return signal.Length;

        int blockSize = Math.Max(1, sr / 100);
        for (int i = signal.Length - blockSize; i >= onset; i -= blockSize)
        {
            double bSq = 0;
            for (int j = i; j < i + blockSize; j++) bSq += signal[j] * signal[j];
            if (Math.Sqrt(bSq / blockSize) >= threshold)
                return i + blockSize;
        }

        return signal.Length;
    }

    // ─── Wiener deconvolution ─────────────────────────────────────────────

    private static double[] WienerDeconvolve(float[] y, float[] x, double lambda)
    {
        int n = NextPow2(Math.Max(y.Length, x.Length) * 2);

        var Y = ToComplex(y, n);
        var X = ToComplex(x, n);

        Fourier.Forward(Y, FourierOptions.AsymmetricScaling);
        Fourier.Forward(X, FourierOptions.AsymmetricScaling);

        // Find maximum reference spectrum power.
        double maxPow = 0.0;
        for (int i = 0; i < n; i++)
        {
            double pow = X[i].MagnitudeSquared();
            if (pow > maxPow) maxPow = pow;
        }

        // Water-level regularization keeps the spectrum stable at low-energy bins.
        double threshold = maxPow * Math.Max(lambda, 1e-12);

        var H = new Complex[n];
        for (int i = 0; i < n; i++)
        {
            var num = Complex.Conjugate(X[i]) * Y[i];
            double pow = X[i].MagnitudeSquared();

            // Clamp denominator for bins below threshold.
            double den = pow < threshold ? threshold : pow;
            H[i] = num / den;
        }

        Fourier.Inverse(H, FourierOptions.AsymmetricScaling);

        // Valid convolution length.
        int irLen = Math.Min(y.Length + x.Length - 1, n);
        var ir = new double[irLen];

        // Circular shift: move peak from index 0 to x.Length - 1 so pre-ringing
        // and post-ringing form one contiguous impulse response.
        int shift = x.Length - 1;

        for (int i = 0; i < n; i++)
        {
            int targetIdx = (i + shift) % n;
            if (targetIdx < irLen)
            {
                ir[targetIdx] = H[i].Real;
            }
        }

        return ir;
    }

    // ─── Farina (ESS) deconvolution ───────────────────────────────────────
    // See: Angelo Farina, "Simultaneous measurement of impulse response and
    //      distortion with a swept-sine technique" (2000)
    //
    // The inverse filter is the time-reversed sweep weighted by
    //   w(t) = exp(-t · ln(f2/f1) / T)
    // where T = sweep duration in seconds.
    // Its FFT convolved with the sweep FFT yields a flat spectrum with gain
    //   G = T / (2 · ln(f2/f1))
    // so we divide to obtain a unit-gain IR.
    // For a linear sweep (f2 ≈ f1) G = T/2, same formula with logRatio→0 handled below.

    private static double[] FarinaDeconvolve(float[] y, float[] x, double f1, double f2)
    {
        int refLen = x.Length;

        var inv = new float[refLen];
        bool isLog = f2 > f1 * 1.001;

        double logRatio = isLog ? Math.Log(f2 / f1) : 0.0;

        if (isLog)
        {
            for (int i = 0; i < refLen; i++)
            {
                // Time index goes from 0 at the reversed position (end of original sweep)
                double t = (double)i / refLen;
                inv[i] = x[refLen - 1 - i] * (float)Math.Exp(-t * logRatio);
            }
        }
        else
        {
            // Linear sweep: plain time-reversal
            for (int i = 0; i < refLen; i++)
                inv[i] = x[refLen - 1 - i];
        }

        // Normalize by analytical Farina gain factor G = T / (2·ln(f2/f1))
        // so the resulting IR has the same amplitude scale as Wiener deconvolution.
        // T = refLen / sampleRate, but sampleRate cancels in G/T – we only need the
        // per-sample scaling: each sample of inv is divided by refLen/(2·logRatio).
        // For a linear sweep use G = refLen/2 (logRatio → 0 limit).
        double farinaGain = isLog
            ? refLen / (2.0 * logRatio)   // = T / (2·ln(f2/f1)) in samples
            : refLen / 2.0;

        float scale = farinaGain > 1e-10 ? (float)(1.0 / farinaGain) : 1.0f;
        for (int i = 0; i < refLen; i++) inv[i] *= scale;

        int outputLen = y.Length + refLen - 1;
        int n = NextPow2(outputLen);

        var Y   = ToComplex(y,   n);
        var Inv = ToComplex(inv, n);

        Fourier.Forward(Y,   FourierOptions.AsymmetricScaling);
        Fourier.Forward(Inv, FourierOptions.AsymmetricScaling);

        for (int i = 0; i < n; i++)
            Y[i] *= Inv[i];

        Fourier.Inverse(Y, FourierOptions.AsymmetricScaling);

        var ir = new double[outputLen];
        for (int i = 0; i < outputLen; i++)
            ir[i] = Y[i].Real;

        return ir;
    }

    // ─── Farina (ESS) deconvolution – no reference ────────────────────────
    // Synthesizes the analytical ESS inverse filter from f1, f2, and the
    // measurement length. This avoids the need for a separate reference WAV
    // but is only correct when the measurement IS an ESS sweep response.
    // The synthesized sweep has the same length as the trimmed measurement so
    // the deconvolution output IR is centred around the measurement onset.

    private static double[] FarinaDeconvolveNoRef(float[] y, int sr, double f1, double f2, int sweepDurationSamples)
    {
        int measLen = y.Length;
        int sweepLen = sweepDurationSamples;

        bool isLog = f2 > f1 * 1.001;
        double logRatio = isLog ? Math.Log(f2 / f1) : 0.0;
        double T = (double)sweepLen / sr;

        double farinaGain = isLog ? sweepLen / (2.0 * logRatio) : sweepLen / 2.0;
        float scale = farinaGain > 1e-10 ? (float)(1.0 / farinaGain) : 1.0f;

        var fullInv = new float[sweepLen];
        if (isLog)
        {
            for (int i = 0; i < sweepLen; i++)
            {
                int j = sweepLen - 1 - i;
                double t = (double)j / sr;
                double phase = 2.0 * Math.PI * f1 * T / logRatio *
                               (Math.Exp(t * logRatio / T) - 1.0);
                double tNorm = (double)i / sweepLen;
                fullInv[i] = (float)(Math.Sin(phase) * Math.Exp(-tNorm * logRatio) * scale);
            }
        }
        else
        {
            for (int i = 0; i < sweepLen; i++)
            {
                int j = sweepLen - 1 - i;
                double t = (double)j / sr;
                double phase = 2.0 * Math.PI * (f1 * t + (f2 - f1) / (2.0 * T) * t * t);
                fullInv[i] = (float)(Math.Sin(phase) * scale);
            }
        }

        int fadeSamples = (int)(sr * 0.010); // 10 ms
        if (fadeSamples * 2 < sweepLen)
        {
            for (int i = 0; i < fadeSamples; i++)
            {
                double fade = 0.5 * (1.0 - Math.Cos(Math.PI * i / fadeSamples));
                fullInv[i] *= (float)fade;
                fullInv[sweepLen - 1 - i] *= (float)fade;
            }
        }

        int outputLen = measLen + sweepLen - 1;
        int n = NextPow2(outputLen);

        var Y = ToComplex(y, n);
        var Inv = ToComplex(fullInv, n);

        Fourier.Forward(Y, FourierOptions.AsymmetricScaling);
        Fourier.Forward(Inv, FourierOptions.AsymmetricScaling);

        for (int i = 0; i < n; i++)
            Y[i] *= Inv[i];

        Fourier.Inverse(Y, FourierOptions.AsymmetricScaling);

        var ir = new double[outputLen];
        for (int i = 0; i < outputLen; i++)
            ir[i] = Y[i].Real;

        return ir;
    }

    /// <summary>
    /// Computes frequency response from IR, including phase and group delay.
    /// </summary>
    private static DeconvolutionResult ComputeResult(double[] ir, int sr, WindowFunction rightWindow,
                                                      double irWindowMs, double leftWindowMs,
                                                      WindowFunction leftWindow, double kaiserBeta,
                                                      double f1, double f2)
    {
        // ── Step 1: trim IR around peak ───────────────────────────────────
        int peakIdx = FindPeakIndex(ir, sr);

        // Left side: up to leftWindowMs before peak
        int wantedPre = (int)(sr * leftWindowMs / 1000.0);
        int preSamples = Math.Min(peakIdx, Math.Max(wantedPre, 0));

        // Right side: up to irWindowMs after peak
        int maxPost     = ir.Length - peakIdx;
        int wantedPost  = (int)(sr * irWindowMs / 1000.0);
        int postSamples = Math.Min(maxPost, wantedPost);

        int windowStart = peakIdx - preSamples;
        int windowLen   = preSamples + postSamples;

        windowLen = Math.Min(windowLen, ir.Length - windowStart);
        if (windowLen < 2) windowLen = Math.Min(2, ir.Length - windowStart);
        if (windowLen < 1) windowLen = 1;

        var trimmedIr = new double[windowLen];
        Array.Copy(ir, windowStart, trimmedIr, 0, windowLen);

        var windowed = (double[])trimmedIr.Clone();

        // ── Step 2a: left window (pre-peak, rising half) ──────────────────
        if (preSamples > 1 && leftWindow != WindowFunction.Rectangular)
        {
            for (int i = 0; i < preSamples; i++)
                windowed[i] *= RisingHalfCoeff(leftWindow, i, preSamples, kaiserBeta);
        }

        // ── Step 2b: right window (post-peak, falling half) ───────────────
        if (rightWindow != WindowFunction.Rectangular)
        {
            int winLen = windowLen - preSamples;
            for (int i = 0; i < winLen; i++)
                windowed[preSamples + i] *= FallingHalfCoeff(rightWindow, i, winLen, kaiserBeta);
        }

        // ── Step 3: FFT with 4× zero-padding ─────────────────────────────
        int n    = NextPow2(windowLen * 4);
        var cplx = ToComplex(windowed, n);
        Fourier.Forward(cplx, FourierOptions.AsymmetricScaling);

        int half       = n / 2 + 1;
        double freqRes = (double)sr / n;

        // ── Step 4: linear-spaced magnitude & phase ───────────────────────
        var linFreqs    = new double[half];
        var linMagDb    = new double[half];
        var linPhaseRaw = new double[half];

        for (int k = 0; k < half; k++)
        {
            linFreqs[k]    = k * freqRes;
            double mag     = cplx[k].Magnitude;
            linMagDb[k]    = 20.0 * Math.Log10(mag + 1e-10);
            linPhaseRaw[k] = cplx[k].Phase;
        }

        // ── Step 5: unwrap phase, convert to degrees ──────────────────────
        double[] linPhase = UnwrapPhase(linPhaseRaw);
        for (int k = 0; k < half; k++) linPhase[k] *= 180.0 / Math.PI;

        // ── Step 6: resample to log-spaced 2000-bin grid ──────────────────
        double plotF1 = Math.Max(f1 * 0.5, 10.0);
        double plotF2 = Math.Min(f2 * 2.0, sr / 2.0);
        var (logFreqs, logMag, logPhase) = ResampleToLogBins(linFreqs, linMagDb, linPhase, plotF1, plotF2, 2000, usePeakHold: false);

        var gd = ComputeGroupDelay(logPhase, logFreqs);

        return new DeconvolutionResult
        {
            SampleRate      = sr,
            FftSize         = n,
            ImpulseResponse = windowed,
            IrPeakOffsetMs  = preSamples * 1000.0 / sr,
            FrequencyAxis   = logFreqs,
            Spectrum        = cplx[..half],
            MagnitudeDb     = logMag,
            PhaseDeg        = logPhase,
            GroupDelayMs    = gd
        };
    }

    /// <summary>
    /// Locate the index of the absolute peak in the impulse response.
    /// </summary>
    private static int FindPeakIndex(double[] ir, int sr)
    {
        if (ir.Length == 0) return 0;

        int    peakIdx = 0;
        double peakVal = 0;
        for (int i = 0; i < ir.Length; i++)
        {
            double a = Math.Abs(ir[i]);
            if (a > peakVal) { peakVal = a; peakIdx = i; }
        }
        return peakIdx;
    }

    // ─── Batch processing ─────────────────────────────────────────────────

    public static async Task ProcessSessionAsync(
        MeasurementSession session,
        IProgress<(int done, int total, string msg)>? progress = null,
        CancellationToken ct = default)
    {
        var angles = session.Angles.ToList();
        int total = angles.Count;
        int done = 0;

        var opts = new ParallelOptions
        {
            MaxDegreeOfParallelism = GetRecommendedMaxDegreeOfParallelism(),
            CancellationToken = ct
        };

        await Parallel.ForEachAsync(angles, opts, async (angle, tok) =>
        {
            var msg = new Progress<string>(s =>
                progress?.Report((done, total, s)));

            // Resolve effective reference: per-angle first, then session-wide global fallback.
            // We temporarily override the angle's reference path for this run without mutating
            // the model permanently, so we work on a copy.
            var effectiveAngle = angle;
            bool usingGlobalRef = false;
            if (!angle.HasReference && !string.IsNullOrEmpty(session.GlobalReferenceFilePath) &&
                System.IO.File.Exists(session.GlobalReferenceFilePath) &&
                session.Method != DeconvolutionMethod.DirectFft &&
                session.Method != DeconvolutionMethod.FarinaNoRef)
            {
                effectiveAngle = new AngleMeasurement
                {
                    AngleDegrees        = angle.AngleDegrees,
                    MeasurementFilePath = angle.MeasurementFilePath,
                    ReferenceFilePath   = session.GlobalReferenceFilePath,
                    MeasurementInfo     = angle.MeasurementInfo,
                };
                usingGlobalRef = true;
            }

            // If Auto mode, derive the IR window from the WAV header only
            // (no need to read all samples – just the duration from WaveFormat).
            double irWindowMs = session.IrWindowMs;
            if (session.IrWindowAuto)
            {
                try
                {
                    using var reader = new NAudio.Wave.WaveFileReader(angle.MeasurementFilePath);
                    double durationMs = reader.TotalTime.TotalMilliseconds;
                    irWindowMs = Math.Clamp(durationMs * 0.80, 50.0, 1000.0);
                }
                catch
                {
                    irWindowMs = session.IrWindowMs;
                }
            }

            if (usingGlobalRef)
                progress?.Report((done, total, $"{angle.AngleDegrees}° – using global reference"));

            var result = await ProcessAsync(
                effectiveAngle,
                session.Method,
                session.Window,
                session.WienerLambda,
                session.FarinaF1,
                session.FarinaF2,
                irWindowMs,
                session.TrimAuto,
                session.TrimStartMs,
                session.TrimEndMs,
                session.LeftWindowMs,
                session.LeftWindow,
                session.KaiserBeta,
                msg);

            result.RawMagnitudeDb = (double[])result.MagnitudeDb.Clone();

            string cacheFile = ResultCache.Save(result);
            result.CacheFilePath = cacheFile;
            ResultCache.FreeMemory(result);

            angle.Result = result;

            int completedCount = Interlocked.Increment(ref done);
            progress?.Report((completedCount, total, $"{angle.AngleDegrees}° done"));
        });
    }

    private static int GetRecommendedMaxDegreeOfParallelism()
    {
        int cores = Math.Max(1, Environment.ProcessorCount);
        int reserved = cores >= 6 ? ReservedLogicalCpusHighCore : ReservedLogicalCpusLowCore;
        int byReserve = cores - reserved;
        int byPercent = (int)Math.Floor(cores * TargetCpuUtilization);
        int targetWorkers = Math.Min(byReserve, byPercent);
        return Math.Clamp(targetWorkers, 1, cores);
    }

    private static int GetRecommendedAngleParallelism()
    {
        int workers = GetRecommendedMaxDegreeOfParallelism();
        return Math.Clamp(workers / 2, 1, workers);
    }

    private static void TryApplyProcessAffinityLimit(int maxWorkers)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            using var process = Process.GetCurrentProcess();
            int maxMaskBits = IntPtr.Size * 8 - 1;
            int usableWorkers = Math.Clamp(maxWorkers, 1, maxMaskBits);

            nuint mask = 0;
            for (int i = 0; i < usableWorkers; i++)
                mask |= (nuint)1 << i;

            if (mask != 0)
                process.ProcessorAffinity = (nint)mask;
        }
        catch
        {
            // Ignore affinity errors; fallback is degree-of-parallelism limits only.
        }
    }

    // ─── Helpers ──────────────────────────────────────────────────────────

    private static Complex[] ToComplex(float[] input, int n)
    {
        var c = new Complex[n];
        for (int i = 0; i < Math.Min(input.Length, n); i++)
            c[i] = new Complex(input[i], 0);
        return c;
    }

    private static Complex[] ToComplex(double[] input, int n)
    {
        var c = new Complex[n];
        for (int i = 0; i < Math.Min(input.Length, n); i++)
            c[i] = new Complex(input[i], 0);
        return c;
    }

    private static int NextPow2(int n)
    {
        int p = 1;
        while (p < n) p <<= 1;
        return p;
    }

    /// <summary>
    /// Unwrap phase array (radians) so adjacent samples differ by less than π.
    /// </summary>
    private static double[] UnwrapPhase(double[] wrapped)
    {
        var result = new double[wrapped.Length];
        if (wrapped.Length == 0) return result;
        result[0] = wrapped[0];
        const double twoPi = 2.0 * Math.PI;
        for (int i = 1; i < wrapped.Length; i++)
        {
            double delta = wrapped[i] - wrapped[i - 1];
            delta -= twoPi * Math.Floor((delta + Math.PI) / twoPi);
            result[i] = result[i - 1] + delta;
        }
        return result;
    }

    /// <summary>
    /// Resamples linearly spaced spectra to log-spaced bins.
    /// Magnitude interpolation is done in linear amplitude domain, then converted back to dB.
    /// Phase is interpolated linearly.
    /// </summary>
    private static (double[] freq, double[] mag, double[] phase) ResampleToLogBins(
    double[] linFreq, double[] linMagDb, double[] linPhase,
    double f1, double f2, int numBins, bool usePeakHold = false)
    {
        var outFreq = new double[numBins];
        var outMag = new double[numBins];
        var outPhase = new double[numBins];

        double logF1 = Math.Log(Math.Max(f1, 1e-3));
        double logF2 = Math.Log(Math.Max(f2, f1 + 1));

        // Frequency resolution of one FFT bin.
        double df = linFreq.Length > 1 ? linFreq[1] - linFreq[0] : 1.0;

        for (int i = 0; i < numBins; i++)
        {
            // Center frequency of the current log bin.
            double f = Math.Exp(logF1 + (logF2 - logF1) * i / Math.Max(numBins - 1, 1));
            outFreq[i] = f;

            // Bin boundaries for optional aggregation.
            double fLow = i == 0 ? f : Math.Exp(logF1 + (logF2 - logF1) * (i - 0.5) / Math.Max(numBins - 1, 1));
            double fHigh = i == numBins - 1 ? f : Math.Exp(logF1 + (logF2 - logF1) * (i + 0.5) / Math.Max(numBins - 1, 1));

            int idxLow = (int)(fLow / df);
            int idxHigh = (int)(fHigh / df);

            idxLow = Math.Clamp(idxLow, 0, linFreq.Length - 1);
            idxHigh = Math.Clamp(idxHigh, idxLow, linFreq.Length - 1);

            // Phase interpolation only (phase is not averaged/peak-held).
            int loPhase = Math.Clamp((int)(f / df), 0, linFreq.Length - 2);
            double tPhase = (f - linFreq[loPhase]) / df;
            outPhase[i] = linPhase[loPhase] + tPhase * (linPhase[loPhase + 1] - linPhase[loPhase]);

            // Deconvolution responses: linear interpolation.
            // Tonal direct-FFT responses: optional peak-hold for wide log bins.
            if (!usePeakHold || idxHigh - idxLow <= 1)
            {
                // Narrow bin: interpolate in linear domain and convert to dB.
                double linLo = Math.Pow(10.0, linMagDb[loPhase] / 20.0);
                double linHi = Math.Pow(10.0, linMagDb[loPhase + 1] / 20.0);
                double lin = linLo + tPhase * (linHi - linLo);
                outMag[i] = lin > 1e-12 ? 20.0 * Math.Log10(lin) : -200.0;
            }
            else
            {
                // Wide bin: peak-hold from original dB values.
                double maxDb = -200.0;
                for (int j = idxLow; j <= idxHigh; j++)
                {
                    if (linMagDb[j] > maxDb)
                    {
                        maxDb = linMagDb[j];
                    }
                }
                outMag[i] = maxDb;
            }
        }

        return (outFreq, outMag, outPhase);
    }

    /// <summary>
    /// Compute group delay from unwrapped phase (degrees) and a log-spaced frequency axis.
    /// dω is computed per-bin from actual frequency spacing (which may be non-uniform),
    /// not from a single constant step.
    /// Group delay GD(i) = -dφ/dω, converted to milliseconds.
    /// </summary>
    private static double[] ComputeGroupDelay(double[] phaseDeg, double[] freqs)
    {
        int n = phaseDeg.Length;
        var gd = new double[n];
        if (n < 2) return gd;

        for (int i = 1; i < n - 1; i++)
        {
            // Central difference in radians over actual frequency spacing
            double dPhaseRad = (phaseDeg[i + 1] - phaseDeg[i - 1]) * (Math.PI / 180.0);
            double dOmega    = 2.0 * Math.PI * (freqs[i + 1] - freqs[i - 1]);
            gd[i] = dOmega > 1e-12 ? -dPhaseRad / dOmega * 1000.0 : 0.0;
        }
        gd[0]  = gd[1];
        gd[^1] = gd[^2];
        return gd;
    }

    /// <summary>Pre-compute window coefficients array for a given block length.</summary>
    private static double[] BuildWindowCoeffs(int n, WindowFunction window, double kaiserBeta = 6.0)
    {
        var coeffs = new double[n];
        if (n < 2 || window == WindowFunction.Rectangular)
        {
            Array.Fill(coeffs, 1.0);
            return coeffs;
        }
        for (int i = 0; i < n; i++)
        {
            coeffs[i] = window switch
            {
                WindowFunction.Hann =>
                    0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (n - 1))),
                WindowFunction.Hamming =>
                    0.54 - 0.46 * Math.Cos(2.0 * Math.PI * i / (n - 1)),
                WindowFunction.Blackman =>
                    0.42 - 0.50 * Math.Cos(2.0 * Math.PI * i / (n - 1))
                         + 0.08 * Math.Cos(4.0 * Math.PI * i / (n - 1)),
                WindowFunction.BlackmanHarris =>
                    0.35875
                    - 0.48829 * Math.Cos(2.0 * Math.PI * i / (n - 1))
                    + 0.14128 * Math.Cos(4.0 * Math.PI * i / (n - 1))
                    - 0.01168 * Math.Cos(6.0 * Math.PI * i / (n - 1)),
                WindowFunction.Nuttall =>
                    0.355768
                    - 0.487396 * Math.Cos(2.0 * Math.PI * i / (n - 1))
                    + 0.144232 * Math.Cos(4.0 * Math.PI * i / (n - 1))
                    - 0.012604 * Math.Cos(6.0 * Math.PI * i / (n - 1)),
                WindowFunction.FlatTop =>
                    0.21557895
                    - 0.41663158 * Math.Cos(2.0 * Math.PI * i / (n - 1))
                    + 0.27726316 * Math.Cos(4.0 * Math.PI * i / (n - 1))
                    - 0.08357895 * Math.Cos(6.0 * Math.PI * i / (n - 1))
                    + 0.00694737 * Math.Cos(8.0 * Math.PI * i / (n - 1)),
                WindowFunction.Tukey => TukeyCoeff(i, n, kaiserBeta),
                WindowFunction.Kaiser => KaiserCoeff(i, n, kaiserBeta),
                _ => 1.0
            };
        }
        return coeffs;
    }

    /// <summary>Rising half-window coefficient: w rises 0→1 over [0, len).</summary>
    private static double RisingHalfCoeff(WindowFunction w, int i, int len, double beta)
    {
        // i goes 0 … len-1; at i=len-1 the coefficient should reach 1.0 (the peak).
        // Denominator is (len-1) so the cosine argument spans 0 → π exactly.
        int denom = Math.Max(len - 1, 1);
        return w switch
        {
            WindowFunction.Hann =>
                0.5 * (1.0 - Math.Cos(Math.PI * i / denom)),
            WindowFunction.Hamming =>
                0.54 - 0.46 * Math.Cos(Math.PI * i / denom),
            WindowFunction.Blackman =>
                0.42 - 0.50 * Math.Cos(Math.PI * i / denom)
                     + 0.08 * Math.Cos(2.0 * Math.PI * i / denom),
            WindowFunction.BlackmanHarris =>
                0.35875
                - 0.48829 * Math.Cos(Math.PI * i / denom)
                + 0.14128 * Math.Cos(2.0 * Math.PI * i / denom)
                - 0.01168 * Math.Cos(3.0 * Math.PI * i / denom),
            WindowFunction.Nuttall =>
                0.355768
                - 0.487396 * Math.Cos(Math.PI * i / denom)
                + 0.144232 * Math.Cos(2.0 * Math.PI * i / denom)
                - 0.012604 * Math.Cos(3.0 * Math.PI * i / denom),
            WindowFunction.FlatTop =>
                0.21557895
                - 0.41663158 * Math.Cos(Math.PI * i / denom)
                + 0.27726316 * Math.Cos(2.0 * Math.PI * i / denom)
                - 0.08357895 * Math.Cos(3.0 * Math.PI * i / denom)
                + 0.00694737 * Math.Cos(4.0 * Math.PI * i / denom),
            WindowFunction.Tukey  => TukeyCoeff(i, (len - 1) * 2, beta),
            WindowFunction.Kaiser => KaiserCoeff(i, (len - 1) * 2, beta),
            _ => 1.0
        };
    }

    /// <summary>Falling half-window coefficient: w falls 1→0 over [0, len).</summary>
    private static double FallingHalfCoeff(WindowFunction w, int i, int len, double beta)
    {
        // Falling half is the mirror of the rising half: w_fall(i) = w_rise(len-1-i)
        return RisingHalfCoeff(w, len - 1 - i, len, beta);
    }

    /// <summary>Tukey (tapered cosine) coefficient. alpha = taper ratio (0=rectangular, 1=Hann).</summary>
    private static double TukeyCoeff(int i, int n, double alpha)
    {
        alpha = Math.Clamp(alpha, 0.0, 1.0);
        if (alpha == 0.0) return 1.0;
        double halfTaper = alpha * (n - 1) / 2.0;
        if (i < halfTaper)
            return 0.5 * (1.0 - Math.Cos(Math.PI * i / halfTaper));
        if (i > (n - 1) - halfTaper)
            return 0.5 * (1.0 - Math.Cos(Math.PI * ((n - 1) - i) / halfTaper));
        return 1.0;
    }

    /// <summary>Kaiser coefficient. beta controls side-lobe attenuation.</summary>
    private static double KaiserCoeff(int i, int n, double beta)
    {
        double r = 2.0 * i / (n - 1) - 1.0;   // -1 to +1
        return BesselI0(beta * Math.Sqrt(1.0 - r * r)) / BesselI0(beta);
    }

    /// <summary>Modified Bessel function of the first kind, order zero.</summary>
    private static double BesselI0(double x)
    {
        double sum = 1.0, term = 1.0;
        double xHalf = x / 2.0;
        for (int k = 1; k <= 30; k++)
        {
            term *= xHalf / k;
            sum  += term * term;
        }
        return sum;
    }
}

internal static class ComplexExtensions
{
    public static double MagnitudeSquared(this Complex c) => c.Real * c.Real + c.Imaginary * c.Imaginary;
}
