using System.Runtime.InteropServices;

namespace Oravo.Core.Windows;

/// <summary>
/// Microphone capture through the Windows multimedia API (winmm), so no extra package is needed.
/// Records mono 16-bit audio at 16 kHz and returns it as floats. The Windows audio engine converts
/// from the device's native format.
/// </summary>
public sealed class WaveInRecorder : IRecorder
{
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint CallbackEvent = 0x00050000;
    private const uint WaveMapped = 0x00000004;
    private const uint WhdrDone = 0x00000001;
    private const int MmSysErrNoError = 0;
    private const int WaveErrBadFormat = 32;
    private const int BufferCount = 4;
    private const int BufferMillis = 100;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag, nChannels;
        public uint nSamplesPerSec, nAvgBytesPerSec;
        public ushort nBlockAlign, wBitsPerSample, cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint lpData;
        public uint dwBufferLength, dwBytesRecorded;
        public nuint dwUser;
        public uint dwFlags, dwLoops;
        public nint lpNext;
        public nuint reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveInCaps
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1;
    }

    [DllImport("winmm.dll")] private static extern uint waveInGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern int waveInGetDevCapsW(nuint id, ref WaveInCaps caps, uint size);
    [DllImport("winmm.dll")] private static extern int waveInOpen(out nint handle, uint device, ref WaveFormatEx format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveInPrepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInUnprepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInAddBuffer(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveInStart(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInStop(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInReset(nint handle);
    [DllImport("winmm.dll")] private static extern int waveInClose(nint handle);

    private static readonly uint HeaderSize = (uint)Marshal.SizeOf<WaveHdr>();

    private readonly string? _device;
    private readonly int _sampleRate;
    private readonly int _maxSamples;
    private readonly Lock _lock = new();
    private List<float[]> _chunks = [];
    private int _count;
    private nint _handle;
    private nint[] _headers = [];
    private Thread? _thread;
    private ManualResetEvent? _signal;
    private volatile bool _running;

    /// <param name="device">Null for the system default, an index, or part of a device name.</param>
    public WaveInRecorder(string? device = null, int sampleRate = 16000, double maxSeconds = 120)
    {
        _device = device;
        _sampleRate = sampleRate;
        _maxSamples = (int)(maxSeconds * sampleRate);
    }

    /// <summary>Input devices as "index: name". Windows truncates names to 31 characters.</summary>
    public static IReadOnlyList<string> ListDevices()
    {
        var lines = new List<string>();
        var count = waveInGetNumDevs();
        for (uint i = 0; i < count; i++)
        {
            var caps = new WaveInCaps();
            if (waveInGetDevCapsW(i, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) == MmSysErrNoError)
                lines.Add($"{i}: {caps.szPname}");
        }

        return lines;
    }

    /// <summary>Check that the chosen microphone exists, without opening it.</summary>
    /// <exception cref="IOException">No input device matches.</exception>
    public void CheckDevice() => ResolveDevice();

    private uint ResolveDevice()
    {
        if (string.IsNullOrWhiteSpace(_device)) return WaveMapper;
        var count = waveInGetNumDevs();
        if (uint.TryParse(_device, out var index))
        {
            if (index >= count)
                throw new IOException($"Input device {index} does not exist (see the `devices` command).");
            return index;
        }

        for (uint i = 0; i < count; i++)
        {
            var caps = new WaveInCaps();
            if (waveInGetDevCapsW(i, ref caps, (uint)Marshal.SizeOf<WaveInCaps>()) == MmSysErrNoError &&
                caps.szPname.Contains(_device, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        throw new IOException($"No input device matches '{_device}' (see the `devices` command).");
    }

    public void Start()
    {
        if (_running) throw new InvalidOperationException("Already recording.");
        lock (_lock)
        {
            _chunks = [];
            _count = 0;
        }

        var device = ResolveDevice();
        var format = new WaveFormatEx
        {
            wFormatTag = 1, // PCM
            nChannels = 1,
            nSamplesPerSec = (uint)_sampleRate,
            wBitsPerSample = 16,
            nBlockAlign = 2,
            nAvgBytesPerSec = (uint)_sampleRate * 2,
        };

        _signal = new ManualResetEvent(false);
        var callback = _signal.SafeWaitHandle.DangerousGetHandle();
        var result = waveInOpen(out _handle, device, ref format, callback, 0, CallbackEvent);
        if (result == WaveErrBadFormat && device != WaveMapper)
            // Let the wave mapper convert from the device's own format.
            result = waveInOpen(out _handle, device, ref format, callback, 0, CallbackEvent | WaveMapped);
        if (result != MmSysErrNoError)
        {
            _signal.Dispose();
            throw new IOException($"Could not open the microphone (winmm error {result}).");
        }

        var bytes = _sampleRate * 2 * BufferMillis / 1000;
        _headers = new nint[BufferCount];
        for (var i = 0; i < BufferCount; i++)
        {
            var header = new WaveHdr { lpData = Marshal.AllocHGlobal(bytes), dwBufferLength = (uint)bytes };
            _headers[i] = Marshal.AllocHGlobal((int)HeaderSize);
            Marshal.StructureToPtr(header, _headers[i], false);
            waveInPrepareHeader(_handle, _headers[i], HeaderSize);
            waveInAddBuffer(_handle, _headers[i], HeaderSize);
        }

        _running = true;
        _thread = new Thread(CaptureLoop) { Name = "oravo-mic", IsBackground = true };
        _thread.Start();
        var started = waveInStart(_handle);
        if (started != MmSysErrNoError)
        {
            Stop();
            throw new IOException($"Could not start the microphone (winmm error {started}).");
        }
    }

    private void CaptureLoop()
    {
        while (_running)
        {
            _signal!.WaitOne(BufferMillis);
            _signal.Reset();
            Harvest(requeue: _running);
        }
    }

    // Copy out every finished buffer; hand it back to the driver while still recording.
    private void Harvest(bool requeue)
    {
        foreach (var ptr in _headers)
        {
            var header = Marshal.PtrToStructure<WaveHdr>(ptr);
            if ((header.dwFlags & WhdrDone) == 0) continue;

            var samples = (int)header.dwBytesRecorded / 2;
            if (samples > 0)
            {
                var pcm = new short[samples];
                Marshal.Copy(header.lpData, pcm, 0, samples);
                lock (_lock)
                {
                    var room = _maxSamples - _count;
                    if (room > 0)
                    {
                        var take = Math.Min(room, samples);
                        var chunk = new float[take];
                        for (var i = 0; i < take; i++) chunk[i] = pcm[i] / 32768f;
                        _chunks.Add(chunk);
                        _count += take;
                    }
                }
            }

            // Clear the done flag by re-adding; during teardown the buffer is left for unprepare.
            if (requeue) waveInAddBuffer(_handle, ptr, HeaderSize);
            else
            {
                header.dwFlags &= ~WhdrDone;
                header.dwBytesRecorded = 0;
                Marshal.StructureToPtr(header, ptr, false);
            }
        }
    }

    public float[] Stop()
    {
        if (_thread is not null)
        {
            _running = false;
            _signal?.Set();
            _thread.Join();
            _thread = null;

            // Stop capture, return partially filled buffers, and collect what they hold.
            waveInStop(_handle);
            waveInReset(_handle);
            Harvest(requeue: false);

            foreach (var ptr in _headers)
            {
                waveInUnprepareHeader(_handle, ptr, HeaderSize);
                var header = Marshal.PtrToStructure<WaveHdr>(ptr);
                Marshal.FreeHGlobal(header.lpData);
                Marshal.FreeHGlobal(ptr);
            }

            _headers = [];
            waveInClose(_handle);
            _handle = 0;
            _signal?.Dispose();
            _signal = null;
        }

        lock (_lock)
        {
            var result = new float[_count];
            var offset = 0;
            foreach (var chunk in _chunks)
            {
                chunk.CopyTo(result, offset);
                offset += chunk.Length;
            }

            _chunks = [];
            _count = 0;
            return result;
        }
    }
}
