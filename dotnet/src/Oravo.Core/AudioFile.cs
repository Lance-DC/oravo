using System.Text;
using Oravo.Core.Windows;

namespace Oravo.Core;

/// <summary>Reads an audio file into mono float samples at the model's sample rate.</summary>
public static class AudioFile
{
    /// <summary>
    /// WAV files are read directly; anything else (m4a, mp3 and so on) is decoded by Windows. The
    /// choice is made from the file's contents, not its name.
    /// </summary>
    public static float[] Read(string path, int targetRate = WavReader.ModelSampleRate) =>
        IsWav(path) ? WavReader.Read(path, targetRate) : MediaFoundationDecoder.Decode(path, targetRate);

    private static bool IsWav(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[12];
        return stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
               && Encoding.ASCII.GetString(header[..4]) == "RIFF"
               && Encoding.ASCII.GetString(header[8..]) == "WAVE";
    }
}
