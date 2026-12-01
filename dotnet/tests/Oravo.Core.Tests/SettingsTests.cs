using System.Text.RegularExpressions;
using Oravo.Core;

namespace Oravo.Core.Tests;

public class ReloadableSessionTests
{
    private sealed class Session(string name, List<string> events) : IDisposable
    {
        public void Dispose() => events.Add($"close {name}");
    }

    /// <summary>Settings are just names; "bad" fails the check and "broken" fails to start.</summary>
    private sealed class Harness : IDisposable
    {
        public string Next = "one";
        public readonly List<string> Events = [];
        public readonly ManualResetEventSlim MayStart = new(true);
        public readonly ReloadableSession<string> Session;

        public Harness()
        {
            Session = new ReloadableSession<string>(
                replacing =>
                {
                    Events.Add($"check {Next} (replacing: {replacing})");
                    return Next == "bad" ? throw new ConfigException("bad settings") : Next;
                },
                name =>
                {
                    MayStart.Wait();
                    if (name == "broken") throw new IOException("will not start");
                    Events.Add($"start {name}");
                    return new Session(name, Events);
                },
                () => Events.Add("starting"),
                name => Events.Add($"ready {name}"),
                (ex, running) => Events.Add($"failed: {ex.Message} (running: {running ?? "nothing"})"));
        }

        public void Load(string settings)
        {
            Next = settings;
            Events.Clear();
            Assert.True(Session.Load().Wait(TimeSpan.FromSeconds(5)));
        }

        public void Dispose() => Session.Dispose();
    }

    [Fact]
    public void ReloadingClosesTheOldSessionBeforeStartingTheNewOne()
    {
        using var h = new Harness();
        h.Load("one");
        Assert.Equal(["check one (replacing: False)", "starting", "start one", "ready one"], h.Events);
        h.Load("two");
        Assert.Equal(
            ["check two (replacing: True)", "starting", "close one", "start two", "ready two"], h.Events);
        h.Events.Clear();
        h.Session.Dispose();
        h.Session.Dispose();
        Assert.Equal(["close two"], h.Events);
    }

    [Fact]
    public void SettingsThatFailTheCheckLeaveTheRunningSessionAlone()
    {
        using var h = new Harness();
        h.Load("one");
        h.Load("bad");
        Assert.Equal(["check bad (replacing: True)", "failed: bad settings (running: one)"], h.Events);
    }

    [Fact]
    public void AFailedStartLeavesNothingRunningAndCanBeRetried()
    {
        using var h = new Harness();
        h.Load("one");
        h.Load("broken");
        Assert.Equal(
            ["check broken (replacing: True)", "starting", "close one", "failed: will not start (running: nothing)"],
            h.Events);
        h.Load("two");
        Assert.Equal(["check two (replacing: False)", "starting", "start two", "ready two"], h.Events);
    }

    [Fact]
    public async Task OnlyOneLoadRunsAtATimeAndDisposeWaitsForIt()
    {
        var h = new Harness();
        h.MayStart.Reset();
        var first = h.Session.Load();
        Assert.True(h.Session.IsBusy);
        Assert.Same(first, h.Session.Load());

        var closing = Task.Run(h.Session.Dispose);
        Assert.NotSame(closing, await Task.WhenAny(closing, Task.Delay(200))); // still starting
        h.MayStart.Set();
        await closing.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("close one", h.Events[^1]);
        Assert.False(h.Session.IsBusy);

        h.Events.Clear();
        await h.Session.Load(); // ignored after disposal
        Assert.Empty(h.Events);
    }
}

public class SettingsEditorTests
{
    private static string TempPath() =>
        Path.Combine(Directory.CreateTempSubdirectory("oravo-edit").FullName, "oravo", "config.json");

    [Fact]
    public void CreatesTheDefaultSettingsOnlyWhenThereIsNoFile()
    {
        var path = TempPath();
        SettingsEditor.EnsureExists(path);
        Assert.Equal("ctrl_r", Config.Load(path).Hotkey);
        File.WriteAllText(path, "not even json");
        SettingsEditor.EnsureExists(path);
        Assert.Equal("not even json", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \r\n\t\n")]
    public void AnEmptiedFileIsReportedAndEditingFillsItAgain(string content)
    {
        var path = TempPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        Assert.Contains("is empty", Assert.Throws<ConfigException>(() => Config.Load(path)).Message);
        SettingsEditor.EnsureExists(path);
        Assert.Equal("ctrl_r", Config.Load(path).Hotkey);
    }

    [Fact]
    public void ResetRestoresTheDefaultsAndKeepsThePreviousFile()
    {
        var path = TempPath();
        Assert.Null(SettingsEditor.Reset(path)); // no file, nor folder, yet
        Assert.Equal("ctrl_r", Config.Load(path).Hotkey);

        const string mine = "{ \"hotkey\": \"f9\", this is broken";
        File.WriteAllText(path, mine);
        var backup = SettingsEditor.Reset(path);
        Assert.Equal(path + ".bak", backup);
        Assert.Equal(mine, File.ReadAllText(backup!));
        Assert.Equal("ctrl_r", Config.Load(path).Hotkey);
        Assert.False(File.Exists(path + ".new"));
    }

    [Fact]
    public void ResettingAnEmptyOrDefaultFileKeepsTheEarlierBackup()
    {
        var path = TempPath();
        new Config { Hotkey = "f9" }.Save(path);
        SettingsEditor.Reset(path);

        Assert.Null(SettingsEditor.Reset(path)); // already the defaults
        File.WriteAllText(path, File.ReadAllText(path).ReplaceLineEndings("\r\n"));
        Assert.Null(SettingsEditor.Reset(path)); // the defaults as Notepad might save them
        File.WriteAllText(path, "");
        Assert.Null(SettingsEditor.Reset(path));

        Assert.Equal("f9", Config.Load(path + ".bak").Hotkey);
    }

    [Fact]
    public void OpensNotepadByFullPathWithTheFileAsOneArgument()
    {
        var start = SettingsEditor.Notepad(@"C:\Users\A Person\config.json");
        Assert.True(Path.IsPathFullyQualified(start.FileName));
        Assert.True(File.Exists(start.FileName));
        Assert.Equal([@"C:\Users\A Person\config.json"], start.ArgumentList);
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void BadJsonNamesTheLine()
    {
        var path = TempPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\n  \"hotkey\": \"f9\"\n  \"indicator\": true\n}\n");
        var ex = Assert.Throws<ConfigException>(() => Config.Load(path));
        Assert.Contains("near line 3", ex.Message);
    }

    [Theory]
    [InlineData("right ctrl")]
    [InlineData("ctrl+spacebar")]
    [InlineData("f25")]
    public void UnknownHotkeyNamesAreRejected(string hotkey) =>
        Assert.Contains("Unknown key",
            Assert.Throws<ConfigException>(() => new Config { Hotkey = hotkey }.Validate()).Message);

    [Fact]
    public void EveryKeyNameInTheGuideIsAccepted()
    {
        const string names =
            "ctrl ctrl_l ctrl_r shift shift_l shift_r alt alt_l alt_r alt_gr cmd cmd_l cmd_r win f1 f24 a z 0 9 " +
            "space enter tab esc backspace insert delete home end page_up page_down up down left right menu " +
            "pause print_screen caps_lock num_lock scroll_lock";
        foreach (var name in names.Split(' ')) new Config { Hotkey = name }.Validate();
        new Config { Hotkey = "CTRL + Shift+space" }.Validate();
    }

    [Fact]
    public void TheShippedGuideDescribesEverySetting()
    {
        var path = TempPath();
        new Config().Save(path);
        var keys = Regex.Matches(File.ReadAllText(path), "^\\s*\"(\\w+)\":", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToList();
        Assert.True(keys.Count >= 14);
        var guide = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "packaging-README.txt"));
        foreach (var key in keys)
            Assert.Matches(new Regex($"^\"{key}\"", RegexOptions.Multiline), guide);
    }
}

public class DictationShutdownTests
{
    private sealed class Recorder : IRecorder
    {
        public bool Open;
        public void Start() => Open = true;

        public float[] Stop()
        {
            Open = false;
            return new float[16000];
        }
    }

    [Fact]
    public void ClosingDropsARecordingInProgressAndFinishesEarlierOnes()
    {
        var recorder = new Recorder();
        var typed = new List<string>();
        var d = new Dictation(recorder, _ =>
        {
            Thread.Sleep(200);
            return "first";
        }, typed.Add, log: _ => { });
        d.Start();
        d.Stop();
        d.Start(); // still held when the session is closed
        d.Dispose();
        Assert.False(recorder.Open);
        Assert.Equal(["first "], typed);
    }
}

public class TypingSafetyTests
{
    private static readonly KeyEvent[] Text = [.. TextInjection.BuildEvents("abcd")]; // 8 events

    [Fact]
    public void TypingStopsWhenTheActiveWindowChanges()
    {
        var windows = new Queue<nint>([1, 1, 1, 2]); // at the start, then before each character
        var sent = new List<KeyEvent>();
        var ex = Assert.Throws<Oravo.Core.Windows.FocusChangedException>(() =>
            Oravo.Core.Windows.SendInputTyper.SendEvents(Text, b =>
            {
                sent.AddRange(b);
                return (uint)b.Length;
            }, windows.Dequeue, delayMilliseconds: 1));
        Assert.Contains("2 of 4 characters", ex.Message);
        Assert.Equal(Text[..4], sent);
    }

    [Fact]
    public void TypingContinuesWhileTheWindowStaysTheSame()
    {
        var sent = new List<KeyEvent>();
        Oravo.Core.Windows.SendInputTyper.SendEvents(Text, b =>
        {
            sent.AddRange(b);
            return (uint)b.Length;
        }, () => 7, delayMilliseconds: 0);
        Assert.Equal(Text, sent);
    }

    [Fact]
    public void BlockedKeystrokesDoNotAdviseRunningAsAdministrator()
    {
        var ex = Assert.Throws<IOException>(() =>
            Oravo.Core.Windows.SendInputTyper.SendEvents(Text, _ => 0, () => 1, delayMilliseconds: 0));
        Assert.Contains("cannot type into it", ex.Message);
        Assert.DoesNotContain("run Oravo as administrator", ex.Message);
    }
}

public class WavSafetyTests
{
    private static byte[] Wav(int channels, int rate, int bits, int format = 1, byte[]? extra = null,
        uint? dataSize = null, int fmtSize = 16)
    {
        using var s = new MemoryStream();
        using var w = new BinaryWriter(s);
        var samples = new byte[200];
        w.Write("RIFF"u8);
        w.Write(0);
        w.Write("WAVE"u8);
        if (extra is not null) w.Write(extra);
        w.Write("fmt "u8);
        w.Write(fmtSize);
        w.Write((ushort)format);
        w.Write((ushort)channels);
        w.Write(rate);
        w.Write(rate * channels * bits / 8);
        w.Write((ushort)(channels * bits / 8));
        w.Write((ushort)bits);
        w.Write("data"u8);
        w.Write(dataSize ?? (uint)samples.Length);
        w.Write(samples);
        w.Flush();
        return s.ToArray();
    }

    private static Exception ReadFails(byte[] bytes)
    {
        var read = Task.Run(() => WavReader.Read(new MemoryStream(bytes)));
        Assert.True(((IAsyncResult)read).AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5)), "reading must not hang");
        var ex = Assert.ThrowsAny<Exception>(() => read.GetAwaiter().GetResult());
        Assert.True(ex is InvalidDataException or NotSupportedException or EndOfStreamException, ex.ToString());
        return ex;
    }

    [Fact]
    public void ZeroBitsPerSampleIsRejectedNotADivisionByZero() =>
        Assert.Contains("0 bits", ReadFails(Wav(1, 16000, 0)).Message);

    [Fact]
    public void ZeroSampleRateIsRejected() =>
        Assert.Contains("sample rate", ReadFails(Wav(1, 0, 16)).Message);

    [Fact]
    public void ANegativeLookingChunkSizeDoesNotLoopForever() =>
        ReadFails([.. "RIFF"u8, 0, 0, 0, 0, .. "WAVE"u8, .. "JUNK"u8, 0xF0, 0xFF, 0xFF, 0xFF, 1, 2, 3, 4]);

    [Fact]
    public void AnUnknownLengthDataChunkReadsToTheEnd()
    {
        var samples = WavReader.Read(new MemoryStream(Wav(1, 16000, 16, dataSize: uint.MaxValue)));
        Assert.Equal(100, samples.Length);
    }

    [Fact]
    public void AShortFormatHeaderIsRejected() => ReadFails(Wav(1, 16000, 16, fmtSize: 4));

    [Fact]
    public void ATruncatedFileIsRejected() => ReadFails(Wav(1, 16000, 16)[..30]);
}

public class TextOutputTests
{
    private sealed class Busy() : IOException("The clipboard is in use by another program.");

    [Fact]
    public void ZeroPastesAndAnyOtherValueTypesWithThatPause()
    {
        var calls = new List<string>();
        TextOutput.For(0, t => calls.Add($"paste {t}"), (t, d) => calls.Add($"type {t} {d}"), _ => false)("a");
        TextOutput.For(25, t => calls.Add($"paste {t}"), (t, d) => calls.Add($"type {t} {d}"), _ => false)("b");
        Assert.Equal(["paste a", "type b 25"], calls);
    }

    [Fact]
    public void ABusyClipboardFallsBackToTypingAtTheSuggestedPause()
    {
        var calls = new List<string>();
        var logs = new List<string>();
        var output = TextOutput.For(0, _ => throw new Busy(), (t, d) => calls.Add($"type {t} {d}"),
            ex => ex is Busy, logs.Add);
        output("hello");
        Assert.Equal([$"type hello {TextOutput.SuggestedTypingDelay}"], calls);
        Assert.Contains("Typing the text instead", Assert.Single(logs));
    }

    [Fact]
    public void OtherPasteErrorsAreNotHidden()
    {
        var output = TextOutput.For(0, _ => throw new InvalidOperationException("boom"), (_, _) => { }, ex => ex is Busy);
        Assert.Throws<InvalidOperationException>(() => output("x"));
    }

    [Fact]
    public void PastingPressesCtrlV()
    {
        var keys = Oravo.Core.Windows.ClipboardPaster.CtrlV;
        Assert.Equal([(ushort)0x11, (ushort)0x56, (ushort)0x56, (ushort)0x11], keys.Select(k => k.VirtualKey));
        Assert.Equal([false, false, true, true], keys.Select(k => (k.Flags & TextInjection.KeyEventKeyUp) != 0));
    }
}
