using MicAnalyzer.Models;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace MicAnalyzer.Services;

/// <summary>
/// Persists <see cref="DeconvolutionResult"/> to two binary temp files.
///
/// *.bin stores frequently updated data (including smoothed magnitudes).
/// *.spec stores complex spectrum data written once.
/// </summary>
public static class ResultCache
{
    private static readonly string CacheDir =
        Path.Combine(Path.GetTempPath(), "MicAnalyzer");

    static ResultCache()
    {
        Directory.CreateDirectory(CacheDir);
    }

    public static string Save(DeconvolutionResult result)
    {
        string basePath = Path.Combine(CacheDir, $"{Guid.NewGuid():N}");
        string binPath  = basePath + ".bin";
        string specPath = basePath + ".spec";

        WriteBin(binPath,  result);
        WriteSpec(specPath, result);

        return binPath;   // CacheFilePath points to the .bin file; .spec is derived
    }

    public static void Update(DeconvolutionResult result)
    {
        if (result.CacheFilePath == null) return;
        WriteBin(result.CacheFilePath, result);
    }

    public static DeconvolutionResult? Load(string cacheFile)
    {
        if (!File.Exists(cacheFile)) return null;
        try
        {
            DeconvolutionResult r;
            using (var fs = new FileStream(cacheFile, FileMode.Open, FileAccess.Read,
                                           FileShare.Read, 65536, useAsync: false))
            using (var br = new BinaryReader(fs))
                r = ReadBin(br);

            // Load spectrum from companion .spec file if it exists
            string specPath = Path.ChangeExtension(cacheFile, ".spec");
            if (File.Exists(specPath))
            {
                using var fs = new FileStream(specPath, FileMode.Open, FileAccess.Read,
                                              FileShare.Read, 65536, useAsync: false);
                using var br = new BinaryReader(fs);
                r.Spectrum = ReadSpec(br);
            }

            return r;
        }
        catch
        {
            try { File.Delete(cacheFile); } catch { /* ignore */ }
            try { File.Delete(Path.ChangeExtension(cacheFile, ".spec")); } catch { /* ignore */ }
            return null;
        }
    }

    public static void FreeMemory(DeconvolutionResult result)
    {
        result.ImpulseResponse = [];
        result.FrequencyAxis   = [];
        result.MagnitudeDb     = [];
        result.RawMagnitudeDb  = [];
        result.PhaseDeg        = [];
        result.GroupDelayMs    = [];
        result.Spectrum        = [];
    }

    /// <summary>
    /// Frees large in-memory arrays only when the result can be reloaded from cache.
    /// </summary>
    public static void FreeMemoryIfCached(DeconvolutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (string.IsNullOrWhiteSpace(result.CacheFilePath))
            return;

        FreeMemory(result);
    }

    public static void DeleteCacheDir()
    {
        try { Directory.Delete(CacheDir, recursive: true); } catch { /* ignore */ }
    }

    private static void WriteBin(string path, DeconvolutionResult r)
    {
        int n      = r.FrequencyAxis.Length;
        var ir     = r.ImpulseResponse;
        int irKeep = ir.Length;

        // Header + IR (float32) + 5 spectral arrays (float64)
        int byteCount = 4 + 1 + 8 + 8
                      + 4 + irKeep * 4
                      + 4 + n * 5 * 8;

        using var ms = new MemoryStream(byteCount);
        using var bw = new BinaryWriter(ms);

        bw.Write(r.SampleRate);
        bw.Write(r.IsDirectFft ? (byte)1 : (byte)0);
        bw.Write(r.AppliedSmoothing);
        bw.Write(r.IrPeakOffsetMs);

        // IR as float32 is enough for waveform display.
        bw.Write(irKeep);
        WriteFloatSpan(bw, ir.AsSpan(0, irKeep));

        // Spectral arrays remain float64 to preserve precision across smoothing passes.
        bw.Write(n);
        WriteDoubleSpan(bw, r.FrequencyAxis);
        WriteDoubleSpan(bw, r.RawMagnitudeDb);
        WriteDoubleSpan(bw, r.MagnitudeDb);
        WriteDoubleSpan(bw, r.PhaseDeg);
        WriteDoubleSpan(bw, r.GroupDelayMs);

        bw.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static DeconvolutionResult ReadBin(BinaryReader br)
    {
        int    sr             = br.ReadInt32();
        bool   isDirect       = br.ReadByte() == 1;
        double appliedSmooth  = br.ReadDouble();
        double irPeakOffsetMs = br.ReadDouble();

        int irLen = br.ReadInt32();
        var ir    = ReadFloat32AsDoubleArray(br, irLen);

        int n      = br.ReadInt32();
        var freq   = ReadDoubleArray(br, n);
        var rawMag = ReadDoubleArray(br, n);
        var mag    = ReadDoubleArray(br, n);
        var ph     = ReadDoubleArray(br, n);
        var gd     = ReadDoubleArray(br, n);

        return new DeconvolutionResult
        {
            SampleRate       = sr,
            IsDirectFft      = isDirect,
            AppliedSmoothing = appliedSmooth,
            IrPeakOffsetMs   = irPeakOffsetMs,
            ImpulseResponse  = ir,
            FrequencyAxis    = freq,
            RawMagnitudeDb   = rawMag,
            MagnitudeDb      = mag,
            PhaseDeg         = ph,
            GroupDelayMs     = gd,
            Spectrum         = [],
        };
    }

    private static void WriteSpec(string path, DeconvolutionResult r)
    {
        var spec = r.Spectrum;
        int sn   = spec.Length;

        using var ms = new MemoryStream(4 + sn * 8);
        using var bw = new BinaryWriter(ms);

        bw.Write(sn);
        for (int i = 0; i < sn; i++)
        {
            bw.Write((float)spec[i].Real);
            bw.Write((float)spec[i].Imaginary);
        }

        bw.Flush();
        File.WriteAllBytes(path, ms.ToArray());
    }

    private static Complex[] ReadSpec(BinaryReader br)
    {
        int sn   = br.ReadInt32();
        var spec = new Complex[sn];
        for (int i = 0; i < sn; i++)
            spec[i] = new Complex(br.ReadSingle(), br.ReadSingle());
        return spec;
    }

    // Write a double[] as float32 values (for IR waveform only)
    private static void WriteFloatSpan(BinaryWriter bw, ReadOnlySpan<double> src)
    {
        var floats = src.Length <= 1024
            ? stackalloc float[src.Length]
            : new float[src.Length];

        for (int i = 0; i < src.Length; i++)
            floats[i] = (float)src[i];

        bw.Write(MemoryMarshal.AsBytes(floats));
    }

    // Write a double[] as float64 values (for spectral data)
    private static void WriteDoubleSpan(BinaryWriter bw, ReadOnlySpan<double> src)
    {
        bw.Write(MemoryMarshal.AsBytes(src));
    }

    private static double[] ReadFloat32AsDoubleArray(BinaryReader br, int count)
    {
        var arr = new double[count];
        for (int i = 0; i < count; i++) arr[i] = br.ReadSingle();
        return arr;
    }

    private static double[] ReadDoubleArray(BinaryReader br, int count)
    {
        var bytes = br.ReadBytes(count * 8);
        var arr   = new double[count];
        MemoryMarshal.Cast<byte, double>(bytes.AsSpan()).CopyTo(arr);
        return arr;
    }
}
