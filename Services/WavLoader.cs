using NAudio.Wave;
using System.Buffers.Binary;

namespace MicAnalyzer.Services;

/// <summary>
/// Metadata about a loaded WAV file.
/// </summary>
public record WavInfo(int SampleRate, int BitDepth, int Channels, TimeSpan Duration);

public record WavData(float[] Samples, int SampleRate, int Channels, WavInfo Info);

public static class WavLoader
{
    private static readonly Guid PcmSubFormatGuid = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid IeeeFloatSubFormatGuid = new("00000003-0000-0010-8000-00AA00389B71");

    /// <summary>
    /// Loads a WAV file and returns mono float samples normalized to [-1, +1].
    /// </summary>
    public static WavData Load(string path)
    {
        using var reader = new WaveFileReader(path);
        var fmt = reader.WaveFormat;

        int sr       = fmt.SampleRate;
        int ch       = fmt.Channels;
        int bits     = fmt.BitsPerSample;
        var duration = reader.TotalTime;

        var info = new WavInfo(sr, bits, ch, duration);

        float[] samples = TryReadBitPerfectPcmOrFloat(reader, fmt)
            ?? ReadViaSampleProvider(reader, ch);

        return new WavData(samples, sr, ch, info);
    }

    private static float[]? TryReadBitPerfectPcmOrFloat(WaveFileReader reader, WaveFormat fmt)
    {
        WaveFormatEncoding effectiveEncoding = GetEffectiveEncoding(fmt);

        bool supportedPcm = effectiveEncoding == WaveFormatEncoding.Pcm
            && (fmt.BitsPerSample == 8 || fmt.BitsPerSample == 16 || fmt.BitsPerSample == 24 || fmt.BitsPerSample == 32);
        bool supportedFloat = effectiveEncoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32;

        if (!supportedPcm && !supportedFloat)
            return null;

        int channels = fmt.Channels;
        int bytesPerSample = fmt.BitsPerSample / 8;
        int blockAlign = fmt.BlockAlign;

        var allSamples = new List<float>(capacity: (int)(reader.SampleCount / Math.Max(1, channels)) + 1);
        var byteBuffer = new byte[Math.Max(blockAlign * 4096, blockAlign)];

        reader.Position = 0;
        int bytesRead;
        while ((bytesRead = reader.Read(byteBuffer, 0, byteBuffer.Length)) > 0)
        {
            int framesRead = bytesRead / blockAlign;
            for (int frame = 0; frame < framesRead; frame++)
            {
                int frameOffset = frame * blockAlign;

                if (channels == 1)
                {
                    allSamples.Add(DecodeSample(byteBuffer, frameOffset, effectiveEncoding, fmt.BitsPerSample));
                }
                else
                {
                    // For maximum bit-perfect fidelity keep one original channel
                    // instead of averaging channels (which would always modify data).
                    allSamples.Add(DecodeSample(byteBuffer, frameOffset, effectiveEncoding, fmt.BitsPerSample));
                }
            }
        }

        return allSamples.ToArray();
    }

    private static float[] ReadViaSampleProvider(WaveFileReader reader, int channels)
    {
        var sampleProvider = reader.ToSampleProvider();
        var allSamples = new List<float>(capacity: (int)(reader.SampleCount / Math.Max(1, channels)) + 1);
        var buffer = new float[Math.Max(4096 * channels, channels)];

        int read;
        while ((read = sampleProvider.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (int i = 0; i < read; i += channels)
            {
                allSamples.Add(buffer[i]);
            }
        }

        return allSamples.ToArray();
    }

    private static WaveFormatEncoding GetEffectiveEncoding(WaveFormat fmt)
    {
        if (fmt.Encoding != WaveFormatEncoding.Extensible)
            return fmt.Encoding;

        if (fmt is not WaveFormatExtensible ext)
            return fmt.Encoding;

        if (ext.SubFormat == PcmSubFormatGuid)
            return WaveFormatEncoding.Pcm;

        if (ext.SubFormat == IeeeFloatSubFormatGuid)
            return WaveFormatEncoding.IeeeFloat;

        return fmt.Encoding;
    }

    private static float DecodeSample(byte[] buffer, int offset, WaveFormatEncoding encoding, int bitsPerSample)
    {
        if (encoding == WaveFormatEncoding.IeeeFloat && bitsPerSample == 32)
        {
            int raw = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4));
            return BitConverter.Int32BitsToSingle(raw);
        }

        if (encoding != WaveFormatEncoding.Pcm)
            throw new NotSupportedException($"Unsupported WAV encoding for bit-perfect read: {encoding}");

        return bitsPerSample switch
        {
            8 => (buffer[offset] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset, 2)) / 32768f,
            24 => ReadPcm24(buffer, offset) / 8388608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(offset, 4)) / 2147483648f,
            _ => throw new NotSupportedException($"Unsupported PCM bit depth for bit-perfect read: {bitsPerSample}")
        };
    }

    private static int ReadPcm24(byte[] buffer, int offset)
    {
        int value = buffer[offset]
            | (buffer[offset + 1] << 8)
            | (buffer[offset + 2] << 16);

        if ((value & 0x00800000) != 0)
            value |= unchecked((int)0xFF000000);

        return value;
    }

    /// <summary>
    /// Loads measurement and reference files.
    /// Keeps measurement sample rate and resamples reference when needed.
    /// </summary>
    public static (float[] measurement, float[] reference, int sampleRate) LoadPair(
        string measPath, string refPath)
    {
        var meas = Load(measPath);
        var refD = Load(refPath);

        if (meas.SampleRate != refD.SampleRate)
        {
            refD = refD with
            {
                Samples = Resample(refD.Samples, refD.SampleRate, meas.SampleRate),
                SampleRate = meas.SampleRate,
                Info = refD.Info with { SampleRate = meas.SampleRate }
            };
        }

        return (meas.Samples, refD.Samples, meas.SampleRate);
    }

    /// <summary>
    /// Band-limited resampler using a windowed-sinc (Lanczos) kernel.
    /// </summary>
    private static float[] Resample(float[] input, int fromRate, int toRate)
    {
        if (fromRate == toRate) return input;

        const int kernelZeros = 16;
        double ratio  = (double)toRate / fromRate;
        int    outLen = (int)Math.Round((long)input.Length * ratio);
        var    output = new float[outLen];

        double cutoff = Math.Min(ratio, 1.0);

        for (int i = 0; i < outLen; i++)
        {
            double srcPos = i / ratio;
            int    srcInt = (int)Math.Floor(srcPos);

            double sum = 0, weightSum = 0;
            int    kStart = srcInt - kernelZeros + 1;
            int    kEnd   = srcInt + kernelZeros;

            for (int k = kStart; k <= kEnd; k++)
            {
                if (k < 0 || k >= input.Length) continue;
                double x = (srcPos - k) * cutoff;
                double w = Lanczos(x, kernelZeros);
                sum       += input[k] * w;
                weightSum += w;
            }

            output[i] = weightSum > 1e-10 ? (float)(sum / weightSum) : 0f;
        }

        return output;
    }

    /// <summary>Lanczos kernel: sinc(x) * sinc(x / a) for |x| &lt; a, else 0.</summary>
    private static double Lanczos(double x, int a)
    {
        if (Math.Abs(x) < 1e-10) return 1.0;
        if (Math.Abs(x) >= a)    return 0.0;
        double px = Math.PI * x;
        return a * Math.Sin(px) * Math.Sin(px / a) / (px * px);
    }
}
