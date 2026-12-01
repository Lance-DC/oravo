using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// Decodes compressed audio (m4a, mp3, and whatever else this Windows can play, including the sound
/// of an mp4 video) with Media Foundation, which is part of Windows. Windows converts it to the
/// requested mono sample rate.
/// </summary>
internal static class MediaFoundationDecoder
{
    private const uint MfVersion = 0x00020070;
    private const uint AllStreams = 0xFFFFFFFE;
    private const uint FirstAudioStream = 0xFFFFFFFD;
    private const uint ReadError = 0x1, EndOfStream = 0x2;
    private const long MaxSamples = (1L << 30) / sizeof(float); // 1 GB decoded; over 4 hours at 16 kHz

    // Positions of the methods in the COM interfaces' function tables.
    private const int GetUInt32Slot = 7, SetUInt32Slot = 21, SetGuidSlot = 24; // IMFAttributes
    private const int SetStreamSelectionSlot = 4, GetCurrentMediaTypeSlot = 6, SetCurrentMediaTypeSlot = 7,
        ReadSampleSlot = 9; // IMFSourceReader
    private const int ConvertToContiguousBufferSlot = 41; // IMFSample
    private const int LockSlot = 3, UnlockSlot = 4; // IMFMediaBuffer

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid AudioMajorType = new("73647561-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetUInt32(nint self, ref Guid key, out uint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetUInt32(nint self, ref Guid key, uint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetGuid(nint self, ref Guid key, ref Guid value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetStreamSelection(nint self, uint stream, int selected);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetCurrentMediaType(nint self, uint stream, out nint mediaType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int SetCurrentMediaType(nint self, uint stream, nint reserved, nint mediaType);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReadSample(
        nint self, uint stream, uint flags, out uint actualStream, out uint streamFlags, out long timestamp, out nint sample);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ConvertToContiguousBuffer(nint self, out nint buffer);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Lock(nint self, out nint data, out uint maxLength, out uint length);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Unlock(nint self);

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint model);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint mediaType);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);

    /// <summary>The file's audio as mono floats at <paramref name="targetRate"/>.</summary>
    /// <exception cref="InvalidDataException">Windows cannot decode the file.</exception>
    public static float[] Decode(string path, int targetRate)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Only WAV files can be read on this system.");
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException($"File not found: {full}", full);

        var com = CoInitializeEx(0, 0); // multithreaded; fails harmlessly if the thread is already set up
        try
        {
            Check(MFStartup(MfVersion, 0), "Media Foundation could not start");
            try
            {
                return Read(full, targetRate);
            }
            finally
            {
                MFShutdown();
            }
        }
        finally
        {
            if (com >= 0) CoUninitialize();
        }
    }

    private static float[] Read(string path, int targetRate)
    {
        nint reader = 0, wanted = 0, actual = 0;
        try
        {
            Check(MFCreateSourceReaderFromURL(path, 0, out reader), $"Windows cannot read {path} as audio");

            // Only the audio: a video file also has picture streams.
            var select = Method<SetStreamSelection>(reader, SetStreamSelectionSlot);
            Check(select(reader, AllStreams, 0), "Could not choose the audio stream");
            Check(select(reader, FirstAudioStream, 1), $"{path} has no audio");

            // Ask for mono floats at the model's rate; Windows decodes, mixes down and resamples.
            Check(MFCreateMediaType(out wanted), "Could not describe the audio format");
            SetGuidValue(wanted, MajorType, AudioMajorType);
            SetGuidValue(wanted, Subtype, FloatFormat);
            SetNumber(wanted, Channels, 1);
            SetNumber(wanted, SamplesPerSecond, (uint)targetRate);
            SetNumber(wanted, BitsPerSample, 32);
            var setType = Method<SetCurrentMediaType>(reader, SetCurrentMediaTypeSlot);
            Check(setType(reader, FirstAudioStream, 0, wanted), $"Windows cannot convert the audio in {path}");

            Check(Method<GetCurrentMediaType>(reader, GetCurrentMediaTypeSlot)(reader, FirstAudioStream, out actual),
                "Could not read the audio format");
            if (GetNumber(actual, Channels) != 1 || GetNumber(actual, SamplesPerSecond) != targetRate)
                throw new InvalidDataException($"Windows could not convert the audio in {path} to mono {targetRate} Hz.");

            return Samples(reader, path);
        }
        finally
        {
            Release(actual);
            Release(wanted);
            Release(reader);
        }
    }

    private static float[] Samples(nint reader, string path)
    {
        var read = Method<ReadSample>(reader, ReadSampleSlot);
        var chunks = new List<float[]>();
        long total = 0;
        while (true)
        {
            Check(read(reader, FirstAudioStream, 0, out _, out var flags, out _, out var sample),
                $"Could not decode {path}");
            try
            {
                if ((flags & ReadError) != 0) throw new InvalidDataException($"Could not decode {path}.");
                if (sample != 0)
                {
                    var chunk = Copy(sample, path);
                    total += chunk.Length;
                    if (total > MaxSamples) throw new InvalidDataException("The audio file is too long.");
                    chunks.Add(chunk);
                }
            }
            finally
            {
                Release(sample);
            }

            if ((flags & EndOfStream) != 0) break;
        }

        if (total == 0) throw new InvalidDataException($"{path} has no audio data.");
        var result = new float[total];
        var offset = 0;
        foreach (var chunk in chunks)
        {
            chunk.CopyTo(result, offset);
            offset += chunk.Length;
        }

        return result;
    }

    private static float[] Copy(nint sample, string path)
    {
        nint buffer = 0;
        try
        {
            Check(Method<ConvertToContiguousBuffer>(sample, ConvertToContiguousBufferSlot)(sample, out buffer),
                $"Could not decode {path}");
            Check(Method<Lock>(buffer, LockSlot)(buffer, out var data, out _, out var length), $"Could not decode {path}");
            try
            {
                var chunk = new float[length / sizeof(float)];
                Marshal.Copy(data, chunk, 0, chunk.Length);
                return chunk;
            }
            finally
            {
                Method<Unlock>(buffer, UnlockSlot)(buffer);
            }
        }
        finally
        {
            Release(buffer);
        }
    }

    private static void SetGuidValue(nint attributes, Guid key, Guid value) =>
        Check(Method<SetGuid>(attributes, SetGuidSlot)(attributes, ref key, ref value), "Could not describe the audio format");

    private static void SetNumber(nint attributes, Guid key, uint value) =>
        Check(Method<SetUInt32>(attributes, SetUInt32Slot)(attributes, ref key, value), "Could not describe the audio format");

    private static uint GetNumber(nint attributes, Guid key)
    {
        Check(Method<GetUInt32>(attributes, GetUInt32Slot)(attributes, ref key, out var value), "Could not read the audio format");
        return value;
    }

    private static void Check(int result, string problem)
    {
        if (result < 0) throw new InvalidDataException($"{problem} (error 0x{result:X8}).");
    }

    private static void Release(nint instance)
    {
        if (instance != 0 && OperatingSystem.IsWindows()) Marshal.Release(instance);
    }

    private static T Method<T>(nint instance, int slot)
        where T : Delegate
    {
        var table = Marshal.ReadIntPtr(instance);
        return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(table, slot * IntPtr.Size));
    }
}
