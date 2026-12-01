using System.Reflection;
using System.Text;
using Oravo.Core;
using Oravo.Core.Windows;

namespace Oravo.Cli;

internal static class Program
{
    private const string Usage = """
        usage: Oravo [--version] [command] [options]

        commands:
          tray         dictate from a tray icon, with no window (default)
          run          dictate in this terminal: hold the hotkey to talk, release to type
          download     download the Parakeet model to this computer (one time)
          devices      list microphones and graphics adapters
          config       show the config file path (--init writes a default file)
          transcribe   transcribe an audio file: WAV, m4a, mp3 (tests the model without the hotkey)
          compare      measure accuracy: compare <audio file> <text file of what was said>

        options for tray, run, download, transcribe and compare (apply to that run only):
          --device {auto,gpu,cpu}    where to run the model (auto uses the GPU for fp32 only)
          --precision {int8,fp32}    model precision (fp32 is needed for the GPU)
          --gpu <number|name>        graphics adapter to use (default: NVIDIA first; see devices)
        """;

    private static int Main(string[] args)
    {
        // Internal: the tray app starts a copy of itself to show its output (see ConsoleViewer).
        if (args is [ConsoleViewer.Argument]) return ConsoleViewer.RunViewer();
        // Internal too: another copy waits for the tray app, to report a crash (see CrashWatcher).
        if (args is [CrashWatcher.Argument, var watched]) return CrashWatcher.Watch(watched);

        try
        {
            return Run(args);
        }
        catch (Exception ex) when (ex is IOException or ModelIntegrityException or ConfigException
                                       or ArgumentException or InvalidOperationException or NotSupportedException
                                       or InvalidDataException or HttpRequestException or UnauthorizedAccessException)
        {
            if (ProcessConsole.IsAttached || Console.IsErrorRedirected) Console.Error.WriteLine($"[oravo] {ex.Message}");
            else ProcessConsole.ShowMessage(ex.Message);
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        if (args is ["--version"])
        {
            ProcessConsole.EnsureAttached();
            Console.WriteLine($"Oravo {Version}");
            return 0;
        }

        var cmd = CommandLine.Parse(args);
        if (cmd.Command == "tray" && !cmd.Help) return TrayApp.Run(cmd);

        ProcessConsole.EnsureAttached();
        if (cmd.Help)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        return cmd.Command switch
        {
            "download" => Download(cmd),
            "devices" => Devices(),
            "config" => ShowConfig(cmd),
            "transcribe" => Transcribe(cmd),
            "compare" => CompareCommand.Run(cmd),
            _ => Dictate(cmd),
        };
    }

    internal static Config LoadConfig(CommandLine cmd) => Config.Load().ApplyOverrides(cmd.Device, cmd.Precision, cmd.Gpu);

    internal static Transcriber MakeTranscriber(Config cfg) =>
        new(cfg.Model, cfg.Quantization, cfg.Device, cfg.ModelDir, cfg.SampleRate, cfg.Gpu);

    private static int Transcribe(CommandLine cmd)
    {
        using var transcriber = MakeTranscriber(LoadConfig(cmd));
        Console.WriteLine(transcriber.TranscribeFile(cmd.Positional[0]));
        Console.Error.WriteLine($"[oravo] execution providers: {string.Join(", ", transcriber.Providers)}");
        if (transcriber.Adapter is { } adapter) Console.Error.WriteLine($"[oravo] GPU {adapter}");
        return 0;
    }

    private static int Devices()
    {
        Console.WriteLine("Microphones (input_device):");
        foreach (var device in WaveInRecorder.ListDevices()) Console.WriteLine($"  {device}");

        Console.WriteLine("Graphics adapters (gpu):");
        var adapters = GraphicsAdapters.List();
        var automatic = GpuSelection.Resolve(adapters, null);
        foreach (var adapter in adapters)
            Console.WriteLine($"  {adapter}{(adapter == automatic ? " [used when gpu is not set]" : "")}");
        return 0;
    }

    private static int ShowConfig(CommandLine cmd)
    {
        var path = Config.DefaultPath();
        if (cmd.Init && !File.Exists(path))
        {
            new Config().Save(path);
            Console.WriteLine($"Wrote default config to {path}");
        }
        else
        {
            Console.WriteLine(path);
        }

        return 0;
    }

    private static int Download(CommandLine cmd)
    {
        var cfg = LoadConfig(cmd);
        var dest = cfg.ModelDir ?? ModelFiles.DefaultModelDir(cfg.Model);
        var precision = cfg.Quantization ?? "fp32";
        if (ModelFiles.MissingFiles(dest, cfg.Quantization, cfg.Model).Count == 0)
        {
            ModelFiles.Verify(cfg.Model, cfg.Quantization, dest);
            Console.WriteLine($"Model already downloaded ({precision}): {dest}");
            if (precision == "int8")
                Console.WriteLine("For GPU use, fetch the full-precision files with: download --precision fp32");
            return 0;
        }

        Console.WriteLine($"Downloading {cfg.Model} ({precision}) to {dest} ...");
        ModelDownloader.DownloadAsync(cfg.Model, cfg.Quantization, dest, progress: new ConsoleProgress())
            .GetAwaiter().GetResult();
        Console.WriteLine();
        Console.WriteLine("Done. Oravo now runs fully offline; your audio never leaves this computer.");
        return 0;
    }

    private static int Dictate(CommandLine cmd)
    {
        using var instance = SingleInstance.TryAcquire()
                             ?? throw new InvalidOperationException(SingleInstance.AlreadyRunning);
        Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine($"[oravo] Oravo {Version}");
        var cfg = LoadConfig(cmd);

        using var quit = new ManualResetEventSlim();
        using var session = DictationSession.Start(cfg);
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            quit.Set();
        };
        Console.WriteLine($"[oravo] ready. Hold [{cfg.Hotkey}] to dictate. Ctrl+C to quit.");
        quit.Wait();
        return 0;
    }

    internal static string Version =>
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
         ?? "0.0.0").Split('+')[0];

    /// <summary>Prints one updating line per file; synchronous so output stays in order.</summary>
    private sealed class ConsoleProgress : IProgress<ModelDownloader.Progress>
    {
        private string _file = "";
        private long _lastPercent = -1;

        public void Report(ModelDownloader.Progress p)
        {
            var percent = p.Total is > 0 ? p.Received * 100 / p.Total.Value : -1;
            if (p.File == _file && percent == _lastPercent) return;
            if (p.File != _file && _file != "") Console.WriteLine();
            _file = p.File;
            _lastPercent = percent;
            var size = $"{p.Received / (1024.0 * 1024):F0} MB";
            Console.Write($"\r  {p.File}: {(percent >= 0 ? $"{percent}% " : "")}({size})   ");
        }
    }
}
