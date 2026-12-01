using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace Oravo.Core;

public enum DictationState { Idle, Recording, Transcribing }

/// <summary>Captures audio between <see cref="Start"/> and <see cref="Stop"/>.</summary>
public interface IRecorder
{
    void Start();

    /// <summary>Stop capturing and return the mono 16 kHz samples recorded since Start.</summary>
    float[] Stop();
}

/// <summary>Core dictation loop: record while the hotkey is held, transcribe, type the result.</summary>
public sealed class Dictation : IDisposable
{
    private readonly IRecorder _recorder;
    private readonly Func<float[], string> _transcribe;
    private readonly Action<string> _typeText;
    private readonly int _sampleRate;
    private readonly double _minSeconds;
    private readonly bool _trailingSpace;
    private readonly Action<string> _log;
    private readonly Action<DictationState>? _onState;
    private readonly BlockingCollection<float[]> _queue = [];
    private readonly Lock _stateLock = new();
    private readonly Thread _worker;
    private bool _recording;
    private int _pending; // clips queued or being transcribed

    public Dictation(
        IRecorder recorder,
        Func<float[], string> transcribe,
        Action<string> typeText,
        int sampleRate = 16000,
        double minSeconds = 0.3,
        bool trailingSpace = true,
        Action<string>? log = null,
        Action<DictationState>? onState = null)
    {
        _recorder = recorder;
        _transcribe = transcribe;
        _typeText = typeText;
        _sampleRate = sampleRate;
        _minSeconds = minSeconds;
        _trailingSpace = trailingSpace;
        _log = log ?? Console.WriteLine;
        _onState = onState;
        _worker = new Thread(Run) { Name = "oravo-worker", IsBackground = true };
        _worker.Start();
    }

    private void Emit(DictationState state)
    {
        // Callers hold _stateLock so states are reported in order.
        try
        {
            _onState?.Invoke(state);
        }
        catch
        {
            // A broken indicator must never stop dictation.
        }
    }

    /// <summary>Called from the hotkey thread; must return quickly.</summary>
    public void Start()
    {
        if (_recording) return;
        try
        {
            _recorder.Start();
        }
        catch (Exception ex)
        {
            _log($"[oravo] could not start microphone: {ex.Message}");
            return;
        }

        lock (_stateLock)
        {
            _recording = true;
            Emit(DictationState.Recording);
        }

        _log("[oravo] listening...");
    }

    public void Stop()
    {
        if (!_recording) return;
        var audio = _recorder.Stop();
        var tooShort = audio.Length < _minSeconds * _sampleRate;
        lock (_stateLock)
        {
            _recording = false;
            if (tooShort)
            {
                if (_pending == 0) Emit(DictationState.Idle);
            }
            else
            {
                _pending++;
                Emit(DictationState.Transcribing);
            }
        }

        if (tooShort)
        {
            _log("[oravo] too short, ignored");
            return;
        }

        _queue.Add(audio);
    }

    private void Run()
    {
        // One worker keeps model calls serialized and typed output in order.
        foreach (var audio in _queue.GetConsumingEnumerable())
        {
            try
            {
                var timer = Stopwatch.StartNew();
                var text = _transcribe(audio);
                _log(Timing((double)audio.Length / _sampleRate, timer.Elapsed.TotalSeconds));
                if (text.Length > 0)
                {
                    _log($"[oravo] {text}");
                    _typeText(text + (_trailingSpace ? " " : ""));
                }
                else
                {
                    _log("[oravo] (no speech detected)");
                }
            }
            catch (Exception ex)
            {
                _log($"[oravo] error: {ex.Message}");
            }
            finally
            {
                lock (_stateLock)
                {
                    _pending--;
                    if (_pending == 0 && !_recording) Emit(DictationState.Idle);
                }
            }
        }
    }

    /// <summary>How long the model took, for comparing devices and precisions in everyday use.</summary>
    private static string Timing(double audioSeconds, double taken) => string.Create(
        CultureInfo.InvariantCulture, $"[oravo] {audioSeconds:F1} s of audio transcribed in {taken:F2} s");

    /// <summary>
    /// Drop a recording in progress and wait for earlier ones to be transcribed and typed, so that the
    /// model can be closed safely afterwards. Call after the hotkey listener has stopped.
    /// </summary>
    public void Dispose()
    {
        if (_recording)
        {
            _recorder.Stop();
            lock (_stateLock) _recording = false;
        }

        _queue.CompleteAdding();
        _worker.Join(TimeSpan.FromMinutes(2));
    }
}
