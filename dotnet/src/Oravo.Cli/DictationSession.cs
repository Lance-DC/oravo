using Oravo.Core;
using Oravo.Core.Windows;

namespace Oravo.Cli;

/// <summary>Everything that runs while dictation is on: model, indicator, dictation loop and hotkey.</summary>
internal sealed class DictationSession : IDisposable
{
    private readonly Stack<IDisposable> _parts = new(); // closed in reverse order of creation

    /// <summary>
    /// Check the settings before anything is loaded or replaced, throwing if they cannot be used. A
    /// missing microphone only blocks replacing a working session: at startup it may simply not be
    /// plugged in yet.
    /// </summary>
    public static Config Check(Config cfg, bool replacing)
    {
        cfg.Validate();
        using (var transcriber = Program.MakeTranscriber(cfg)) transcriber.Check();
        try
        {
            new WaveInRecorder(cfg.InputDevice).CheckDevice();
        }
        catch (IOException ex) when (!replacing)
        {
            Console.WriteLine($"[oravo] warning: {ex.Message}");
        }

        return cfg;
    }

    /// <summary>Load the model and start listening for the hotkey.</summary>
    public static DictationSession Start(Config cfg)
    {
        cfg.Validate();
        var tracker = new ComboTracker(cfg.Hotkey);
        var output = TextOutput.For(
            cfg.TypeDelayMs,
            text => ClipboardPaster.Paste(text),
            SendInputTyper.TypeText,
            ex => ex is ClipboardBusyException);

        var session = new DictationSession();
        try
        {
            Console.WriteLine($"[oravo] loading {cfg.Model} ({cfg.Quantization ?? "fp32"}) from disk...");
            var transcriber = session.Own(Program.MakeTranscriber(cfg));
            transcriber.Load();
            Console.WriteLine($"[oravo] execution providers: {string.Join(", ", transcriber.Providers)}");
            if (transcriber.Adapter is { } adapter)
                Console.WriteLine($"[oravo] GPU {adapter}");
            else if (cfg.Gpu is not null)
                Console.WriteLine("[oravo] the gpu setting is not used, because the model is running on the CPU");

            var indicator = cfg.Indicator ? session.Own(new RecordingIndicator()) : null;
            indicator?.Start();

            var dictation = session.Own(new Dictation(
                new WaveInRecorder(cfg.InputDevice, cfg.SampleRate, cfg.MaxSeconds),
                transcriber.Transcribe,
                output,
                cfg.SampleRate,
                cfg.MinSeconds,
                cfg.TrailingSpace,
                onState: indicator is null ? null : indicator.Set));

            var hook = session.Own(new KeyboardHook((name, down) =>
            {
                switch (down ? tracker.Press(name) : tracker.Release(name))
                {
                    case ComboTracker.Change.Start: dictation.Start(); break;
                    case ComboTracker.Change.Stop: dictation.Stop(); break;
                }
            }));
            hook.Start();
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        while (_parts.TryPop(out var part)) part.Dispose();
    }

    private T Own<T>(T part) where T : IDisposable
    {
        _parts.Push(part);
        return part;
    }
}
