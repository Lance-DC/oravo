using System.Text;

namespace Oravo.Core;

/// <summary>Reads PCM or float WAV files into mono float samples at the model's sample rate.</summary>
public static class WavReader
{
    public const int ModelSampleRate = 16000;

    public static float[] Read(string path, int targetRate = ModelSampleRate)
    {
        using var stream = File.OpenRead(path);
        return Read(stream, targetRate);
    }

    public static float[] Read(Stream stream, int targetRate = ModelSampleRate)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        if (new string(reader.ReadChars(4)) != "RIFF") throw new InvalidDataException("Not a RIFF/WAV file.");
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") throw new InvalidDataException("Not a WAVE file.");

        int format = 0, channels = 0, rate = 0, bits = 0;
        byte[]? data = null;
        while (stream.Position + 8 <= stream.Length)
        {
            var id = new string(reader.ReadChars(4));
            // Unsigned: some recorders write 0xFFFFFFFF for "until the end of the file".
            var size = reader.ReadUInt32();
            var remaining = stream.Length - stream.Position;
            var next = stream.Position + size + (size & 1);
            if (id == "fmt ")
            {
                if (size < 16 || remaining < 16) throw new InvalidDataException("WAV format header is incomplete.");
                format = reader.ReadUInt16();
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (format == 0xFFFE && size >= 26)
                {
                    reader.ReadUInt16();
                    reader.ReadUInt16();
                    reader.ReadInt32();
                    format = reader.ReadUInt16(); // sub-format code
                }
            }
            else if (id == "data")
            {
                var length = Math.Min(size, remaining);
                if (length > MaxDataBytes)
                    throw new InvalidDataException("WAV file is too large (over 1 GB of audio data).");
                data = reader.ReadBytes((int)length);
            }

            if (next > stream.Length) break;
            stream.Position = next;
        }

        if (data is null || channels == 0) throw new InvalidDataException("WAV file has no audio data.");
        if (rate <= 0) throw new InvalidDataException($"WAV file has an invalid sample rate ({rate}).");
        if (!Supported(format, bits))
            throw new NotSupportedException($"Unsupported WAV format {format} with {bits} bits per sample.");
        var mono = ToMono(data, format, channels, bits);
        return rate == targetRate ? mono : Resample(mono, rate, targetRate);
    }

    /// <summary>About 9 hours of 16 kHz, 16-bit mono; far more than a dictation.</summary>
    private const long MaxDataBytes = 1L << 30;

    private static bool Supported(int format, int bits) => (format, bits) is (1, 8) or (1, 16) or (1, 24) or (1, 32) or (3, 32);

    private static float[] ToMono(byte[] data, int format, int channels, int bits)
    {
        var bytesPerSample = bits / 8;
        var frames = data.Length / (bytesPerSample * channels);
        var mono = new float[frames];
        for (var i = 0; i < frames; i++)
        {
            double sum = 0;
            for (var c = 0; c < channels; c++)
                sum += Sample(data, (i * channels + c) * bytesPerSample, format, bits);
            mono[i] = (float)(sum / channels);
        }

        return mono;
    }

    private static float Sample(byte[] d, int o, int format, int bits) => (format, bits) switch
    {
        (1, 8) => (d[o] - 128) / 128f,
        (1, 16) => BitConverter.ToInt16(d, o) / 32768f,
        (1, 24) => (((d[o + 2] << 24) | (d[o + 1] << 16) | (d[o] << 8)) >> 8) / 8388608f,
        (1, 32) => BitConverter.ToInt32(d, o) / 2147483648f,
        (3, 32) => BitConverter.ToSingle(d, o),
        _ => throw new NotSupportedException($"Unsupported WAV format {format} with {bits} bits per sample."),
    };

    /// <summary>Linear-interpolation resampler. Adequate for speech; not a studio-grade filter.</summary>
    public static float[] Resample(float[] input, int fromRate, int toRate)
    {
        if (input.Length == 0 || fromRate == toRate) return input;
        var length = (int)((long)input.Length * toRate / fromRate);
        var output = new float[length];
        var step = (double)fromRate / toRate;
        for (var i = 0; i < length; i++)
        {
            var pos = i * step;
            var i0 = (int)pos;
            var i1 = Math.Min(i0 + 1, input.Length - 1);
            var frac = (float)(pos - i0);
            output[i] = input[i0] + (input[i1] - input[i0]) * frac;
        }

        return output;
    }
}
