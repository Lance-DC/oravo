using System.Text.Json;
using Oravo.Core;

namespace Oravo.Core.Tests;

public class GpuSettingsTests
{
    private static string File_(string? json)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("oravo-gpuset").FullName, "config.json");
        if (json is not null) File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void ChangesOnlyPrecisionAndDeviceAndKeepsEverythingElse()
    {
        const string mine = """{"hotkey": "f9", "input_device": "Mikrofón <USB>", "quantization": "int8", "device": "cpu", "a_future_key": [1, 2]}""";
        var path = File_(mine);
        Assert.Equal(mine, GpuSettings.Set(path, gpu: true));

        var cfg = Config.Load(path);
        Assert.True(GpuSettings.IsOn(cfg));
        Assert.Null(cfg.Quantization);
        Assert.Equal("auto", cfg.Device); // "cpu" would have kept it off the GPU
        Assert.Equal("f9", cfg.Hotkey);
        Assert.Equal("Mikrofón <USB>", cfg.InputDevice);
        var text = File.ReadAllText(path);
        Assert.Contains("Mikrofón <USB>", text); // still readable in Notepad
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(2, doc.RootElement.GetProperty("a_future_key").GetArrayLength());

        GpuSettings.Set(path, gpu: false);
        cfg = Config.Load(path);
        Assert.False(GpuSettings.IsOn(cfg));
        Assert.Equal("int8", cfg.Quantization);
        Assert.Equal("auto", cfg.Device);
    }

    [Theory]
    [InlineData("gpu", true, "gpu")]
    [InlineData("gpu", false, "auto")]
    [InlineData("cpu", false, "cpu")]
    [InlineData("cpu", true, "auto")]
    [InlineData("auto", true, "auto")]
    public void ADeviceChoiceIsKeptWhenItStillMeansTheSame(string before, bool gpu, string after)
    {
        var path = File_($$"""{"device": "{{before}}"}""");
        GpuSettings.Set(path, gpu);
        Assert.Equal(after, Config.Load(path).Device);
    }

    [Fact]
    public void AMissingFileStartsFromTheDefaultsAndABrokenOneIsLeftAlone()
    {
        var missing = File_(null);
        GpuSettings.Set(missing, gpu: true);
        Assert.Equal("ctrl_r", Config.Load(missing).Hotkey);
        Assert.True(GpuSettings.IsOn(Config.Load(missing)));

        var broken = File_("{ nope");
        Assert.Throws<ConfigException>(() => GpuSettings.Set(broken, gpu: true));
        Assert.Equal("{ nope", File.ReadAllText(broken));
    }
}

public class GpuModeSwitchTests
{
    private static readonly GraphicsAdapter Card = new(0, "NVIDIA Test", 4L << 30, VendorId: 0x10DE);
    private static readonly GraphicsAdapter Integrated = new(0, "Intel Test", 128L << 20, VendorId: 0x8086);
    private static readonly GraphicsAdapter Software = new(1, "Basic Render", 0, IsSoftware: true);

    private sealed class Harness : IDisposable
    {
        public readonly string Folder = Directory.CreateTempSubdirectory("oravo-switch").FullName;
        public readonly List<string> Questions = [], Notes = [], Status = [];
        public int Reloads, Downloads;
        public bool Answer = true;
        public IReadOnlyList<GraphicsAdapter> Adapters = [Card, Software];
        public Func<Config, IProgress<ModelDownloader.Progress>, CancellationToken, Task> Download;
        public readonly GpuModeSwitch Switch;

        public Harness()
        {
            File.WriteAllText(Settings, JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["model_dir"] = Models, ["hotkey"] = "f9",
            }));
            Download = (cfg, progress, _) =>
            {
                progress.Report(new ModelDownloader.Progress("vocab.txt", 5, 10));
                Add(cfg.Quantization);
                return Task.CompletedTask;
            };
            Switch = new GpuModeSwitch(
                () => Settings,
                () => Adapters,
                question =>
                {
                    Questions.Add(question);
                    return Answer;
                },
                (cfg, progress, cancel) =>
                {
                    Downloads++;
                    return Download(cfg, progress, cancel);
                },
                () => Reloads++,
                text => Status.Add(text ?? "(done)"),
                (title, _, _) => Notes.Add(title),
                _ => { });
        }

        public string Settings => Path.Combine(Folder, "config.json");

        /// <summary>A separate folder: the model has a config.json of its own.</summary>
        private string Models => Directory.CreateDirectory(Path.Combine(Folder, "model")).FullName;

        public Config Saved => Config.Load(Settings);

        /// <summary>Put placeholder model files in the folder (only their presence is checked).</summary>
        public void Add(string? quantization)
        {
            foreach (var name in ModelFiles.RequiredFiles(quantization)) File.WriteAllText(Path.Combine(Models, name), "x");
        }

        public async Task Go(bool gpu)
        {
            Switch.Switch(gpu);
            await Switch.Work.WaitAsync(TimeSpan.FromSeconds(5));
        }

        public void Dispose() => Switch.Dispose();
    }

    [Fact]
    public async Task APresentModelSwitchesAtOnceWithoutQuestions()
    {
        using var h = new Harness();
        h.Add(null);
        await h.Go(gpu: true);
        Assert.Empty(h.Questions);
        Assert.Equal(0, h.Downloads);
        Assert.Equal(1, h.Reloads);
        Assert.True(GpuSettings.IsOn(h.Saved));
        Assert.Equal("f9", h.Saved.Hotkey);

        h.Add("int8");
        await h.Go(gpu: false);
        Assert.Equal(2, h.Reloads);
        Assert.False(GpuSettings.IsOn(h.Saved));
    }

    [Fact]
    public async Task AMissingModelIsDownloadedOnlyAfterAYes()
    {
        using var h = new Harness { Answer = false };
        await h.Go(gpu: true);
        Assert.Contains("about 2.4 GB", Assert.Single(h.Questions));
        Assert.Equal((0, 0), (h.Downloads, h.Reloads));
        Assert.False(GpuSettings.IsOn(h.Saved));

        h.Answer = true;
        await h.Go(gpu: true);
        Assert.Equal((1, 1), (h.Downloads, h.Reloads));
        Assert.True(GpuSettings.IsOn(h.Saved));
        Assert.Contains(h.Status, s => s.Contains("50%"));
        Assert.Equal("(done)", h.Status[^1]);
        Assert.False(h.Switch.IsDownloading);
    }

    [Fact]
    public async Task AFailedDownloadChangesNothingAndSaysSo()
    {
        using var h = new Harness();
        h.Download = (_, _, _) => throw new HttpRequestException("offline");
        await h.Go(gpu: true);
        Assert.Equal(["Model download failed"], h.Notes);
        Assert.Equal(0, h.Reloads);
        Assert.False(GpuSettings.IsOn(h.Saved));
        Assert.False(h.Switch.IsDownloading);
    }

    [Fact]
    public async Task ADownloadCanBeCancelledAndASecondOneIsNotStartedMeanwhile()
    {
        using var h = new Harness();
        h.Download = async (_, _, cancel) => await Task.Delay(Timeout.Infinite, cancel);
        h.Switch.Switch(true);
        Assert.True(h.Switch.IsDownloading);
        h.Switch.Switch(true);
        h.Switch.Cancel();
        await h.Switch.Work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(h.Questions);
        Assert.Equal((1, 0), (h.Downloads, h.Reloads));
        Assert.Empty(h.Notes);
        Assert.False(GpuSettings.IsOn(h.Saved));
    }

    [Fact]
    public async Task LittleGraphicsMemoryIsPointedOutEvenWhenTheModelIsPresent()
    {
        using var h = new Harness { Adapters = [Integrated], Answer = false };
        h.Add(null);
        await h.Go(gpu: true);
        Assert.Contains("128 MB", Assert.Single(h.Questions));
        Assert.Contains("anyway", h.Questions[0]);
        Assert.Equal(0, h.Reloads);
    }

    [Fact]
    public async Task WithoutAGraphicsCardNothingIsChanged()
    {
        using var h = new Harness { Adapters = [Software] };
        Assert.False(h.Switch.HasAdapter);
        await h.Go(gpu: true);
        Assert.Equal(["Could not switch"], h.Notes);
        Assert.Equal(0, h.Reloads);
    }

    [Fact]
    public async Task AMissingModelIsOfferedAndLoadedOnceDownloaded()
    {
        using var h = new Harness { Answer = false };
        var before = File.ReadAllText(h.Settings);
        var order = new List<string>();
        void Downloaded() => order.Add($"downloaded, reloads so far: {h.Reloads}");

        h.Switch.Offer(h.Saved, Downloaded);
        Assert.Contains("about 660 MB", Assert.Single(h.Questions));
        Assert.Equal((0, 0), (h.Downloads, h.Reloads));

        h.Answer = true;
        h.Switch.Offer(h.Saved, Downloaded);
        await h.Switch.Work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((1, 1), (h.Downloads, h.Reloads));
        Assert.Equal(["downloaded, reloads so far: 0"], order);
        Assert.Equal(before, File.ReadAllText(h.Settings));
        Assert.False(h.Switch.RestoreAfterFailedLoad()); // nothing was switched

        h.Switch.Offer(h.Saved); // now present
        Assert.Equal(2, h.Questions.Count);
        Assert.Equal(1, h.Downloads);
    }

    [Fact]
    public void AnOfferStatesTheSizeOfTheFullPrecisionModel()
    {
        using var h = new Harness { Answer = false };
        var cfg = h.Saved;
        cfg.Quantization = null;
        h.Switch.Offer(cfg);
        Assert.Contains("about 2.4 GB", Assert.Single(h.Questions));
    }

    [Fact]
    public async Task NothingElseIsOfferedDuringADownload()
    {
        using var h = new Harness();
        h.Download = async (_, _, cancel) => await Task.Delay(Timeout.Infinite, cancel);
        h.Switch.Offer(h.Saved);
        Assert.True(h.Switch.IsDownloading);
        h.Switch.Offer(h.Saved);
        h.Switch.Switch(true);
        h.Switch.Cancel();
        await h.Switch.Work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(h.Questions);
        Assert.Equal((1, 0), (h.Downloads, h.Reloads));
    }

    [Fact]
    public async Task AFailedOfferedDownloadSaysSo()
    {
        using var h = new Harness();
        h.Download = (_, _, _) => throw new HttpRequestException("offline");
        h.Switch.Offer(h.Saved);
        await h.Switch.Work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["Model download failed"], h.Notes);
        Assert.Equal(0, h.Reloads);
    }

    [Fact]
    public async Task ADamagedModelIsDownloadedAgainOnlyAfterAYes()
    {
        using var h = new Harness { Answer = false };
        h.Add("int8"); // all files are there
        h.Switch.Offer(h.Saved, damaged: true);
        Assert.Contains("damaged", Assert.Single(h.Questions));
        Assert.Contains(h.Saved.ModelDir!, h.Questions[0]); // which files get replaced
        Assert.Equal((0, 0), (h.Downloads, h.Reloads));

        h.Answer = true;
        h.Switch.Offer(h.Saved, damaged: true);
        await h.Switch.Work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((1, 1), (h.Downloads, h.Reloads));
    }

    [Fact]
    public void NothingIsAskedAfterClosing()
    {
        using var h = new Harness();
        h.Switch.Dispose();
        h.Switch.Offer(h.Saved);
        Assert.Empty(h.Questions);
    }

    [Fact]
    public async Task ASwitchThatCannotStartIsUndoneOnce()
    {
        using var h = new Harness();
        h.Add(null);
        var before = File.ReadAllText(h.Settings);
        await h.Go(gpu: true);
        Assert.True(h.Switch.RestoreAfterFailedLoad());
        Assert.Equal(before, File.ReadAllText(h.Settings));
        Assert.False(h.Switch.RestoreAfterFailedLoad());

        await h.Go(gpu: true);
        h.Switch.LoadSucceeded();
        Assert.False(h.Switch.RestoreAfterFailedLoad()); // a later failure is not this switch's
        Assert.True(GpuSettings.IsOn(h.Saved));
    }
}
