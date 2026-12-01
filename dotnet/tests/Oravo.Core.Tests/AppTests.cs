using System.Net;
using System.Runtime.InteropServices;
using Oravo.Core;
using Oravo.Core.Windows;

namespace Oravo.Core.Tests;

public class ConfigTests
{
    private static string Temp(string? json = null)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("oravo-cfg").FullName, "config.json");
        if (json is not null) File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void MissingFileGivesDefaults()
    {
        var cfg = Config.Load(Temp());
        Assert.Equal("nemo-parakeet-tdt-0.6b-v2", cfg.Model);
        Assert.Equal("int8", cfg.Quantization);
        Assert.Equal("auto", cfg.Device);
        Assert.Equal("ctrl_r", cfg.Hotkey);
        Assert.True(cfg.TrailingSpace);
        Assert.Equal(20, cfg.TypeDelayMs); // typing; 0 would paste
    }

    [Fact]
    public void TypeDelayRoundTripsAndIsValidated()
    {
        var path = Temp();
        new Config { TypeDelayMs = 0 }.Save(path);
        Assert.Equal(0, Config.Load(path).TypeDelayMs);
        Assert.Throws<ConfigException>(() => new Config { TypeDelayMs = -1 }.Validate());
        Assert.Throws<ConfigException>(() => new Config { TypeDelayMs = 5000 }.Validate());
    }

    [Fact]
    public void ReadsAnOlderFileAndIgnoresUnknownKeys()
    {
        var cfg = Config.Load(Temp("""
            {"hotkey": "f9", "quantization": null, "device": "CPU", "input_device": 2,
             "min_seconds": 0.5, "indicator": false, "future_setting": 1}
            """));
        Assert.Equal("f9", cfg.Hotkey);
        Assert.Null(cfg.Quantization);
        Assert.Equal("cpu", cfg.Device);
        Assert.Equal("2", cfg.InputDevice);
        Assert.Equal(0.5, cfg.MinSeconds);
        Assert.False(cfg.Indicator);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("fp32")]
    [InlineData("None")]
    [InlineData("")]
    public void QuotedFullPrecisionSpellingsMeanFullPrecision(string spelling) =>
        Assert.Null(Config.NormalizeQuantization(spelling));

    [Fact]
    public void InvalidValuesAreRejectedWithAMessage()
    {
        Assert.Throws<ConfigException>(() => Config.NormalizeQuantization("int4"));
        Assert.Throws<ConfigException>(() => Config.Load(Temp("""{"device": "tpu"}""")));
        Assert.Throws<ConfigException>(() => Config.Load(Temp("""{"quantization": "int4"}""")));
        Assert.Throws<ConfigException>(() => Config.Load(Temp("""{"indicator": "yes"}""")));
        Assert.Throws<ConfigException>(() => Config.Load(Temp("[1, 2]")));
        var ex = Assert.Throws<ConfigException>(() => Config.Load(Temp("{ not json")));
        Assert.Contains("Could not read", ex.Message);
    }

    [Fact]
    public void SaveThenLoadRoundTripsIncludingNumericDevice()
    {
        var path = Temp();
        var original = new Config { Hotkey = "ctrl+shift+space", Quantization = null, InputDevice = "3", MaxSeconds = 30 };
        original.Save(path);
        Assert.Contains("\"input_device\": 3", File.ReadAllText(path)); // a number, as Oravo 0.4 wrote it
        var loaded = Config.Load(path);
        Assert.Equal("ctrl+shift+space", loaded.Hotkey);
        Assert.Null(loaded.Quantization);
        Assert.Equal("3", loaded.InputDevice);
        Assert.Equal(30, loaded.MaxSeconds);
    }

    [Fact]
    public void OverridesApplyToThisRunOnly()
    {
        var cfg = new Config().ApplyOverrides("gpu", "fp32");
        Assert.Equal("gpu", cfg.Device);
        Assert.Null(cfg.Quantization);
        Assert.Equal("int8", new Config().ApplyOverrides(null, "int8").Quantization);
    }

    [Fact]
    public void ValidateRejectsUnsupportedSettings()
    {
        Assert.Throws<ConfigException>(() => new Config { SampleRate = 44100 }.Validate());
        Assert.Throws<ConfigException>(() => new Config { Hotkey = " " }.Validate());
        new Config().Validate();
    }
}

public class HotkeyTests
{
    private static ComboTracker.Change[] Presses(ComboTracker t, params string[] names) =>
        [.. names.Select(t.Press)];

    [Fact]
    public void SingleKeyStartsAndStops()
    {
        var t = new ComboTracker("ctrl_r");
        Assert.Equal(ComboTracker.Change.None, t.Press("ctrl_l"));
        Assert.Equal(ComboTracker.Change.Start, t.Press("ctrl_r"));
        Assert.Equal(ComboTracker.Change.None, t.Press("ctrl_r")); // key auto-repeat
        Assert.Equal(ComboTracker.Change.Stop, t.Release("ctrl_r"));
    }

    [Fact]
    public void ComboNeedsEveryPartAndAcceptsEitherSide()
    {
        var t = new ComboTracker("Ctrl+Shift+Space");
        Assert.Equal(
            [ComboTracker.Change.None, ComboTracker.Change.None, ComboTracker.Change.Start],
            Presses(t, "ctrl_l", "shift_r", "space"));
        Assert.Equal(ComboTracker.Change.Stop, t.Release("shift_r"));
        Assert.Equal(ComboTracker.Change.Start, t.Press("shift_l"));
    }

    [Fact]
    public void UnknownKeysAreIgnoredAndEmptySpecIsRejected()
    {
        var t = new ComboTracker("f9");
        Assert.Equal(ComboTracker.Change.None, t.Press(null));
        Assert.Equal(ComboTracker.Change.None, t.Release(null));
        Assert.Throws<ArgumentException>(() => new ComboTracker(" + "));
    }

    [Fact]
    public void AltGrMatchesRightAlt() =>
        Assert.Equal(ComboTracker.Change.Start, new ComboTracker("alt_gr").Press("alt_r"));

    [Theory]
    [InlineData(0xA3u, "ctrl_r")]
    [InlineData(0xA2u, "ctrl_l")]
    [InlineData(0x78u, "f9")]
    [InlineData(0x20u, "space")]
    [InlineData(0x14u, "caps_lock")]
    [InlineData(0x41u, "a")]
    [InlineData(0x35u, "5")]
    public void VirtualKeysMapToHotkeyNames(uint vk, string name) => Assert.Equal(name, KeyNames.FromVirtualKey(vk));

    [Fact]
    public void UnmappedVirtualKeyHasNoName() => Assert.Null(KeyNames.FromVirtualKey(0xFF));
}

public class TextInjectionTests
{
    [Fact]
    public void CharactersBecomeDownUpUnicodeEvents()
    {
        var events = TextInjection.BuildEvents("hi");
        Assert.Equal(4, events.Count);
        Assert.Equal(new KeyEvent(0, 'h', TextInjection.KeyEventUnicode), events[0]);
        Assert.Equal(new KeyEvent(0, 'h', TextInjection.KeyEventUnicode | TextInjection.KeyEventKeyUp), events[1]);
    }

    [Fact]
    public void NewlinesAndTabsUseRealKeys()
    {
        var events = TextInjection.BuildEvents("a\r\nb\rc\td");
        Assert.Equal(2, events.Count(e => e.VirtualKey == TextInjection.VkReturn && e.Flags == 0));
        Assert.Equal(1, events.Count(e => e.VirtualKey == TextInjection.VkTab && e.Flags == 0));
        Assert.DoesNotContain(events, e => e.Scan == '\r' || e.Scan == '\n');
    }

    [Fact]
    public void AstralCharactersBecomeSurrogatePairs()
    {
        var events = TextInjection.BuildEvents("\U0001F600");
        Assert.Equal(4, events.Count);
        Assert.Equal(0xD83D, events[0].Scan);
        Assert.Equal(0xDE00, events[2].Scan);
    }

    [Fact]
    public void SendInputAcceptsEventsWithoutTypingAnything()
    {
        // Releasing F24 (never pressed) is a harmless way to prove the native call and struct layout work.
        SendInputTyper.SendEvents([new KeyEvent(0x87, 0, TextInjection.KeyEventKeyUp)]);
        SendInputTyper.TypeText(""); // no events at all
    }

    [Fact]
    public void PacedTypingPausesBetweenCharactersButNotInsideSurrogatePairs()
    {
        var harmless = new KeyEvent(0x87, 0, TextInjection.KeyEventKeyUp); // F24 release
        var before = SendInputTyper.CharacterDelayMilliseconds;
        try
        {
            SendInputTyper.CharacterDelayMilliseconds = 30;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            SendInputTyper.SendEvents([harmless, harmless, harmless, harmless, harmless, harmless]); // 3 characters
            Assert.True(watch.ElapsedMilliseconds >= 80, $"expected about 3 x 30 ms, took {watch.ElapsedMilliseconds} ms");
        }
        finally
        {
            SendInputTyper.CharacterDelayMilliseconds = before;
        }
    }

    [Fact]
    public void KeyboardHookInstallsAndUninstallsCleanly()
    {
        var hook = new KeyboardHook((_, _) => { });
        hook.Start();
        Assert.True(hook.IsAlive);
        hook.Dispose();
        Assert.False(hook.IsAlive);
    }

    [Fact]
    public void NativeInputStructureHasTheSizeWindowsExpects()
    {
        // sizeof(INPUT): 40 on 64-bit Windows, 28 on 32-bit. A wrong size makes SendInput fail.
        Assert.Equal(Environment.Is64BitProcess ? 40 : 28, SendInputTyper.InputSize);
    }
}

public class DictationTests
{
    private sealed class FakeRecorder(float[] audio) : IRecorder
    {
        public bool FailToStart;
        public int Starts;
        public void Start()
        {
            if (FailToStart) throw new IOException("no microphone");
            Starts++;
        }

        public float[] Stop() => audio;
    }

    private static float[] Seconds(double s) => new float[(int)(s * 16000)];

    private static bool WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }

        return condition();
    }

    [Fact]
    public void SpeechIsTranscribedAndTypedWithTrailingSpace()
    {
        var typed = new List<string>();
        var states = new List<DictationState>();
        var logs = new List<string>();
        using (var d = new Dictation(new FakeRecorder(Seconds(1)), _ => "hello world", typed.Add,
                   log: logs.Add, onState: states.Add))
        {
            d.Start();
            d.Stop();
            Assert.True(WaitFor(() => states.Count == 3));
        }

        Assert.Equal(["hello world "], typed);
        Assert.Equal([DictationState.Recording, DictationState.Transcribing, DictationState.Idle], states);
    }

    [Fact]
    public void TrailingSpaceCanBeDisabled()
    {
        var typed = new List<string>();
        using var d = new Dictation(new FakeRecorder(Seconds(1)), _ => "hi", typed.Add,
            trailingSpace: false, log: _ => { });
        d.Start();
        d.Stop();
        Assert.True(WaitFor(() => typed.Count == 1));
        Assert.Equal("hi", typed[0]);
    }

    [ModelFact]
    public void RealModelPipelineTypesTheExpectedTranscript()
    {
        // Everything except the microphone, hotkey and SendInput: a real clip, the real model,
        // and the dictation loop, with the typed text captured instead of sent to a window.
        var clip = Path.Combine(AppContext.BaseDirectory, "fixtures", "clip1.wav");
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "clip1.expected.txt"));
        using var transcriber = new Transcriber(device: "cpu");
        transcriber.Load();
        var typed = new List<string>();
        using (var d = new Dictation(new FakeRecorder(WavReader.Read(clip)), transcriber.Transcribe, typed.Add,
                   log: _ => { }))
        {
            d.Start();
            d.Stop();
            Assert.True(WaitFor(() => typed.Count == 1));
        }

        Assert.Equal(expected + " ", typed[0]);
    }

    [Fact]
    public void TapsShorterThanMinimumAreIgnored()
    {
        var typed = new List<string>();
        var states = new List<DictationState>();
        var transcribed = 0;
        using (var d = new Dictation(new FakeRecorder(Seconds(0.1)), _ => { transcribed++; return "x"; },
                   typed.Add, log: _ => { }, onState: states.Add))
        {
            d.Start();
            d.Stop();
        }

        Assert.Equal(0, transcribed);
        Assert.Empty(typed);
        Assert.Equal([DictationState.Recording, DictationState.Idle], states);
    }

    [Fact]
    public void SilenceTypesNothing()
    {
        var typed = new List<string>();
        var logs = new List<string>();
        var states = new List<DictationState>();
        using var d = new Dictation(new FakeRecorder(Seconds(1)), _ => "", typed.Add, log: logs.Add, onState: states.Add);
        d.Start();
        d.Stop();
        Assert.True(WaitFor(() => states.Count == 3));
        Assert.Empty(typed);
        Assert.Contains(logs, l => l.Contains("no speech"));
    }

    [Fact]
    public void MicrophoneFailureIsReportedAndLeavesStateIdle()
    {
        var logs = new List<string>();
        var states = new List<DictationState>();
        using var d = new Dictation(new FakeRecorder(Seconds(1)) { FailToStart = true }, _ => "x", _ => { },
            log: logs.Add, onState: states.Add);
        d.Start();
        d.Stop(); // not recording, so nothing happens
        Assert.Contains(logs, l => l.Contains("could not start microphone"));
        Assert.Empty(states);
    }

    [Fact]
    public void EachTranscriptionLogsTheAudioLengthAndTheTimeTaken()
    {
        var logs = new List<string>();
        var typed = new List<string>();
        using var d = new Dictation(new FakeRecorder(Seconds(2.5)), _ =>
        {
            Thread.Sleep(60);
            return "hello";
        }, typed.Add, log: logs.Add);
        d.Start();
        d.Stop();
        Assert.True(WaitFor(() => typed.Count == 1));

        var line = Assert.Single(logs, l => l.Contains("transcribed in"));
        var match = System.Text.RegularExpressions.Regex.Match(
            line, @"^\[oravo\] 2\.5 s of audio transcribed in (\d+\.\d\d) s$");
        Assert.True(match.Success, line);
        Assert.InRange(double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 0.05, 30);
    }

    [Fact]
    public void TranscriptionErrorIsLoggedAndDictationContinues()
    {
        var typed = new List<string>();
        var logs = new List<string>();
        var calls = 0;
        using var d = new Dictation(new FakeRecorder(Seconds(1)),
            _ => ++calls == 1 ? throw new InvalidOperationException("boom") : "second",
            typed.Add, log: logs.Add);
        d.Start(); d.Stop();
        Assert.True(WaitFor(() => logs.Any(l => l.Contains("error: boom"))));
        d.Start(); d.Stop();
        Assert.True(WaitFor(() => typed.Count == 1));
        Assert.Equal("second ", typed[0]);
    }

    [Fact]
    public void ClipsAreTypedInOrder()
    {
        var typed = new List<string>();
        var n = 0;
        using var d = new Dictation(new FakeRecorder(Seconds(1)), _ => $"clip{++n}", typed.Add, log: _ => { });
        for (var i = 0; i < 3; i++)
        {
            d.Start();
            d.Stop();
        }

        Assert.True(WaitFor(() => typed.Count == 3));
        Assert.Equal(["clip1 ", "clip2 ", "clip3 "], typed);
    }

    [Fact]
    public void BrokenStateCallbackDoesNotStopDictation()
    {
        var typed = new List<string>();
        using var d = new Dictation(new FakeRecorder(Seconds(1)), _ => "ok", typed.Add,
            log: _ => { }, onState: _ => throw new InvalidOperationException("indicator broke"));
        d.Start();
        d.Stop();
        Assert.True(WaitFor(() => typed.Count == 1));
    }
}

public class DownloaderTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task RequestsThePinnedRevisionAndRejectsContentThatFailsItsDigest()
    {
        var dir = Directory.CreateTempSubdirectory("oravo-dl").FullName;
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("not the real model"u8.ToArray()),
        });
        using var http = new HttpClient(handler);

        var ex = await Assert.ThrowsAsync<ModelIntegrityException>(() =>
            ModelDownloader.DownloadAsync(ModelFiles.DefaultModel, "int8", dir, http, "https://example.test"));

        Assert.Contains("integrity check failed", ex.Message);
        var url = Assert.Single(handler.Requests).ToString();
        var model = ModelFiles.DefaultModel;
        Assert.StartsWith($"https://example.test/{ModelCatalog.Repos[model]}/resolve/{ModelCatalog.Revisions[model]}/", url);
        Assert.Empty(Directory.GetFiles(dir)); // nothing left behind, not even a .part file
    }

    [Fact]
    public async Task HttpErrorsAreReported()
    {
        var dir = Directory.CreateTempSubdirectory("oravo-dl").FullName;
        using var http = new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        var ex = await Assert.ThrowsAsync<IOException>(() =>
            ModelDownloader.DownloadAsync(ModelFiles.DefaultModel, "int8", dir, http, "https://example.test"));
        Assert.Contains("HTTP 404", ex.Message);
    }

    [Fact]
    public async Task UnknownModelIsRejectedBeforeAnyRequest()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ModelDownloader.DownloadAsync("no-such-model", "int8", Path.GetTempPath(), http));
        Assert.Empty(handler.Requests);
    }

    [ModelFact]
    public async Task FilesAlreadyOnDiskAreNotDownloadedAgain()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var http = new HttpClient(handler);
        await ModelDownloader.DownloadAsync(
            ModelFiles.DefaultModel, "int8", ModelFiles.DefaultModelDir(ModelFiles.DefaultModel), http);
        Assert.Empty(handler.Requests);
    }
}

public class CommandLineTests
{
    [Fact]
    public void NoArgumentsMeansTray()
    {
        var cmd = CommandLine.Parse([]);
        Assert.Equal("tray", cmd.Command);
        Assert.Null(cmd.Device);
    }

    [Fact]
    public void ParsesCommandsAndSharedOptions()
    {
        var cmd = CommandLine.Parse(["transcribe", "a.wav", "--device", "gpu", "--precision", "fp32"]);
        Assert.Equal("transcribe", cmd.Command);
        Assert.Equal(["a.wav"], cmd.Positional);
        Assert.Equal("gpu", cmd.Device);
        Assert.Equal("fp32", cmd.Precision);

        var tray = CommandLine.Parse(["--device", "cpu"]); // options without a command still mean tray
        Assert.Equal("tray", tray.Command);
        Assert.Equal("cpu", tray.Device);
        Assert.Equal("run", CommandLine.Parse(["run"]).Command);

        Assert.True(CommandLine.Parse(["config", "--init"]).Init);
        Assert.True(CommandLine.Parse(["download", "--help"]).Help);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("run", "--device", "tpu")]
    [InlineData("run", "--precision", "int4")]
    [InlineData("run", "--device")]
    [InlineData("run", "--nope")]
    [InlineData("run", "extra")]
    [InlineData("transcribe")]
    [InlineData("transcribe", "a.wav", "b.wav")]
    [InlineData("compare", "a.wav")]
    [InlineData("compare", "a.wav", "b.txt", "c")]
    [InlineData("download", "--init")]
    public void BadArgumentsAreRejected(params string[] args) =>
        Assert.Throws<ArgumentException>(() => CommandLine.Parse(args));
}

public class IndicatorTests
{
    [Fact]
    public void LooksMatchEachState()
    {
        Assert.False(IndicatorLook.For(DictationState.Idle, true).Visible);

        var bright = IndicatorLook.For(DictationState.Recording, true);
        var dark = IndicatorLook.For(DictationState.Recording, false);
        Assert.True(bright.Visible);
        Assert.Equal("Recording", bright.Label);
        Assert.Equal(IndicatorLook.Red, bright.DotColor);
        Assert.Equal(IndicatorLook.DarkRed, dark.DotColor); // the pulse

        var busy = IndicatorLook.For(DictationState.Transcribing, false);
        Assert.Equal("Transcribing…", busy.Label);
        Assert.Equal(IndicatorLook.Amber, busy.DotColor); // does not pulse
        Assert.Equal(busy, IndicatorLook.For(DictationState.Transcribing, true));
    }

    [Fact]
    public void ColorsAreWin32BgrOrder() =>
        Assert.Equal(0x3C3BFFu, IndicatorLook.Rgb(255, 59, 60)); // red in the low byte

    [Fact]
    public void LayoutIsTheOriginalSizeAt96DpiAndScalesWithDisplay()
    {
        var one = IndicatorLayout.ForDpi(96);
        Assert.Equal(168, one.Width);
        Assert.Equal(34, one.Height);
        Assert.Equal(15, one.DotSize);
        var big = IndicatorLayout.ForDpi(192); // 200% scaling
        Assert.Equal(336, big.Width);
        Assert.Equal(68, big.Height);
        Assert.Equal(30, big.DotSize);
        Assert.Equal(40, big.Top);
        Assert.Equal(252, IndicatorLayout.ForDpi(144).Width); // 150%
        Assert.True(IndicatorLayout.ForDpi(0).Width > 0); // a bad DPI value still gives a usable size
    }

    [Fact]
    public void SettingStateAndDisposingBeforeStartAreHarmless()
    {
        var indicator = new RecordingIndicator(_ => { });
        indicator.Set(DictationState.Recording);
        indicator.Set(DictationState.Idle);
        indicator.Dispose();
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint hwnd, uint msg, nuint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);

    private static bool WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }

        return condition();
    }

    [Fact]
    public void RealWindowShowsHidesAndNeverTakesFocusOrClicks()
    {
        const int GwlExStyle = -20;
        const long NoActivate = 0x08000000, Transparent = 0x20, Topmost = 0x8;
        var foregroundBefore = GetForegroundWindow();

        using var indicator = new RecordingIndicator(_ => { });
        indicator.Start();
        var hwnd = indicator.Handle;
        Assert.NotEqual(0, hwnd);
        Assert.False(IsWindowVisible(hwnd)); // hidden until a state is set

        var style = GetWindowLongPtr(hwnd, GwlExStyle);
        Assert.NotEqual(0L, style & NoActivate);
        Assert.NotEqual(0L, style & Transparent);
        Assert.NotEqual(0L, style & Topmost);

        indicator.Set(DictationState.Recording);
        Assert.True(WaitFor(() => IsWindowVisible(hwnd)));
        Assert.Equal(-1L, (long)SendMessageW(hwnd, 0x0084 /* WM_NCHITTEST */, 0, 0)); // HTTRANSPARENT
        indicator.Set(DictationState.Transcribing);
        Thread.Sleep(100);
        Assert.True(IsWindowVisible(hwnd));
        indicator.Set(DictationState.Idle);
        Assert.True(WaitFor(() => !IsWindowVisible(hwnd)));

        // Showing and hiding it must not have moved keyboard focus (or dictation would type into it).
        Assert.Equal(foregroundBefore, GetForegroundWindow());

        indicator.Dispose();
        Assert.False(IsWindow(hwnd));
    }

    [Fact]
    public void StateRequestedBeforeTheWindowExistsIsAppliedWhenItAppears()
    {
        using var indicator = new RecordingIndicator(_ => { });
        indicator.Set(DictationState.Recording);
        indicator.Start();
        Assert.True(WaitFor(() => IsWindowVisible(indicator.Handle)));
    }
}

public class RecorderTests
{
    [Fact]
    public void RecorderStopsCleanlyWithoutStarting()
    {
        var recorder = new WaveInRecorder();
        Assert.Empty(recorder.Stop());
    }

    [Fact]
    public void UnknownInputDeviceIsRejectedWithAMessage()
    {
        var recorder = new WaveInRecorder("no such microphone anywhere");
        var ex = Assert.Throws<IOException>(recorder.Start);
        Assert.Contains("No input device matches", ex.Message);
    }

    // Some devices deliver audio late: a remote-desktop audio device measured here is typically about
    // half a second behind, sometimes more, identically with a PortAudio recorder. The
    // recordings below are open much longer than they need to be, so that such a device still passes.

    [MicrophoneFact]
    public void RecordsAboutAsLongAsItIsOpenAndCanBeRepeated()
    {
        var recorder = new WaveInRecorder();
        for (var round = 0; round < 2; round++)
        {
            recorder.Start();
            Thread.Sleep(2000);
            var samples = recorder.Stop();
            // At 16 kHz: at least a quarter of a second arrives, and never more than the 2 s open.
            Assert.InRange(samples.Length, 4000, 33000);
            Assert.All(samples, s => Assert.InRange(s, -1f, 1f));
        }
    }

    [MicrophoneFact]
    public void RecordingIsCappedAtMaxSeconds()
    {
        var recorder = new WaveInRecorder(maxSeconds: 0.5);
        recorder.Start();
        Thread.Sleep(3000); // far past the cap, even if the audio starts late
        Assert.Equal(8000, recorder.Stop().Length);
    }

    [Fact]
    public void DeviceListingDoesNotThrow() => Assert.NotNull(WaveInRecorder.ListDevices());
}
