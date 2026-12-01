using System.ComponentModel;
using System.Diagnostics;
using Oravo.Core;
using Oravo.Core.Windows;

namespace Oravo.Cli;

/// <summary>The default mode: no window, only a tray icon, with dictation running behind it.</summary>
internal static class TrayApp
{
    public static int Run(CommandLine cmd)
    {
        ProcessConsole.ReleaseIfOwned();

        // Keep the output for "Open console". If started from a terminal, show it there too.
        var log = new LogHub(ProcessConsole.IsAttached ? Console.Out : null);
        Console.SetOut(log);
        Console.SetError(log);

        using var instance = SingleInstance.TryAcquire();
        if (instance is null)
        {
            Report(SingleInstance.AlreadyRunning);
            return 1;
        }

        Console.WriteLine($"[oravo] Oravo {Program.Version}");
        var executable = Environment.ProcessPath
                         ?? throw new InvalidOperationException("Cannot find the Oravo executable.");
        using var viewer = new ConsoleViewer(log, executable);

        // Started as "dotnet Oravo.dll" there is no program of our own to register or to start again.
        var ownProgram = !Path.GetFileNameWithoutExtension(executable)
            .Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        var startup = ownProgram ? new StartAtLogin(executable) : null;
        if (ownProgram) WatchForCrashes(executable);

        Func<List<TrayMenuItem>> menu = () => [];
        using var icon = new TrayIcon(Loading, () => menu());

        string? announcement = null; // the title of the notification due when a load succeeds
        Config? attempted = null; // the settings of the latest load
        Action? reloadAfterwards = null;
        GpuModeSwitch? gpu = null;
        Config? damaged = null; // the settings whose model files were found damaged
        Action downloaded = () => announcement = "Model downloaded";
        Action repaired = () =>
        {
            announcement = "Model repaired";
            damaged = null;
        };
        using var session = new ReloadableSession<Config>(
            replacing => DictationSession.Check(attempted = Program.LoadConfig(cmd), replacing),
            DictationSession.Start,
            starting: () => icon.SetTooltip(Loading),
            ready: cfg =>
            {
                gpu?.LoadSucceeded();
                Console.WriteLine($"[oravo] ready. Hold [{cfg.Hotkey}] to dictate. Quit from the tray icon.");
                icon.SetTooltip(Ready(cfg));
                if (announcement is { } title) icon.Notify(title, $"Hold {cfg.Hotkey} to dictate.", warning: false);
                announcement = null;
                damaged = null;
            },
            failed: (ex, running) =>
            {
                announcement = null;
                // A switch to or from the GPU that cannot start is undone.
                var restored = gpu?.RestoreAfterFailedLoad() == true;
                damaged = ex is ModelIntegrityException ? attempted : null;
                var broken = damaged;
                var missing = !restored && ex is ModelMissingException ? attempted : null;
                Failed(icon, ex, running, offering: broken is not null || missing is not null);
                if (restored) reloadAfterwards?.Invoke();
                // Asked outside the load, which must finish so that the menu works meanwhile.
                if (broken is not null) Task.Run(() => gpu?.Offer(broken, repaired, damaged: true));
                else if (missing is not null) Task.Run(() => gpu?.Offer(missing, downloaded));
            });

        Action reload = () =>
        {
            announcement ??= "Settings applied";
            Console.WriteLine("[oravo] reloading settings...");
            if (cmd.Device is not null || cmd.Precision is not null || cmd.Gpu is not null)
                Console.WriteLine("[oravo] options given on the command line still override the settings file");
            session.Load();
        };
        // A load asked for while one is running would be ignored, so wait for that one first.
        reloadAfterwards = () =>
        {
            if (session.IsBusy) _ = session.Load().ContinueWith(_ => reload(), TaskScheduler.Default);
            else reload();
        };

        using var switcher = new GpuModeSwitch(
            Config.DefaultPath,
            GraphicsAdapters.List,
            ProcessConsole.Confirm,
            (cfg, progress, cancel) => ModelDownloader.DownloadAsync(
                cfg.Model, cfg.Quantization, cfg.ModelDir ?? ModelFiles.DefaultModelDir(cfg.Model),
                progress: progress, cancellation: cancel),
            reload: () => reloadAfterwards(),
            status: text => icon.SetTooltip(
                text ?? (session.Current is { } running ? Ready(running)
                    : damaged is not null ? Damaged
                    : NotWorking(attempted))),
            notify: (title, text, warning) => icon.Notify(title, text, warning));
        gpu = switcher;

        // Options on the command line override the file, so the menu could not change anything.
        var fixedByOptions = cmd.Device is not null || cmd.Precision is not null;
        // "Repair speech model" or "Download speech model", while the model cannot be used.
        TrayMenuItem? ModelFix() =>
            damaged is { } broken && !switcher.IsDownloading
                ? new TrayMenuItem("Repair speech model…",
                    () => switcher.Offer(broken, repaired, damaged: true), Enabled: !session.IsBusy)
                : DownloadItem(switcher, cmd, session.IsBusy, downloaded);

        menu = () => Menu(
            icon, viewer, ModelFix(),
            startup, session.IsBusy, reload, GpuItem(switcher, session, fixedByOptions),
            ModelsItem(icon, session.Current, busy: session.IsBusy || switcher.IsDownloading));

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            icon.Quit();
        };

        // Loading takes a few seconds; the icon and its menu must work meanwhile.
        session.Load();
        icon.Run();

        Console.WriteLine("[oravo] quitting...");
        return 0;
    }

    private const string Loading = "Oravo: loading the model…";

    private static string Ready(Config cfg) => $"Oravo: hold {cfg.Hotkey} to dictate";

    private const string NoModel = "Oravo: the speech model is not downloaded";
    private const string Damaged = "Oravo: the speech model is damaged";

    private static void WatchForCrashes(string executable)
    {
        try
        {
            var watcher = CrashWatcher.Start(executable);
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                    watcher.Report($"{ex.GetType().Name}: {ex.Message}".ReplaceLineEndings(" "));
            };
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            Console.WriteLine($"[oravo] a crash would not be reported: {ex.Message}");
        }
    }

    private static string NotWorking(Config? attempted) =>
        attempted is not null && IsModelMissing(attempted)
            ? NoModel
            : "Oravo: not working (open the console for details)";

    private static bool IsModelMissing(Config cfg)
    {
        // Only for models this program can run; others fail for that reason first.
        if (!cfg.Model.Contains("tdt", StringComparison.Ordinal) || !ModelCatalog.Repos.ContainsKey(cfg.Model))
            return false;
        var folder = cfg.ModelDir ?? ModelFiles.DefaultModelDir(cfg.Model);
        return ModelFiles.MissingFiles(folder, cfg.Quantization, cfg.Model).Count > 0;
    }

    /// <summary>"Download speech model", shown while the model the settings need is not there.</summary>
    private static TrayMenuItem? DownloadItem(GpuModeSwitch downloads, CommandLine cmd, bool busy, Action downloaded)
    {
        if (downloads.IsDownloading) return null;
        Config cfg;
        try
        {
            cfg = Program.LoadConfig(cmd);
        }
        catch (Exception ex) when (ex is ConfigException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return IsModelMissing(cfg)
            ? new TrayMenuItem("Download speech model…", () => downloads.Offer(cfg, downloaded), Enabled: !busy)
            : null;
    }

    /// <summary>Stay in the tray, so the user can read the details, fix the settings or quit.</summary>
    /// <param name="offering">A question about downloading follows, so no notification is needed.</param>
    private static void Failed(TrayIcon tray, Exception ex, Config? running, bool offering)
    {
        // The error's own advice, to run a command or delete files, does not apply when a question
        // follows.
        var (reason, tooltip) = ex switch
        {
            ModelIntegrityException broken => ($"the speech model is damaged: {broken.File}", Damaged),
            _ when offering => ("the speech model is not downloaded yet", NoModel),
            _ => (ex.Message, "Oravo: not working (open the console for details)"),
        };
        if (running is null)
        {
            Console.WriteLine($"[oravo] could not start: {reason}");
            tray.SetTooltip(tooltip);
            if (!offering) tray.Notify("Oravo could not start", ex.Message);
        }
        else
        {
            Console.WriteLine($"[oravo] settings not applied, still using the previous ones: {reason}");
            tray.SetTooltip(Ready(running));
            if (!offering) tray.Notify("Settings not applied (still using the previous ones)", ex.Message);
        }
    }

    private static TrayMenuItem? GpuItem(GpuModeSwitch gpu, ReloadableSession<Config> session, bool fixedByOptions)
    {
        if (gpu.IsDownloading) return new TrayMenuItem("Cancel model download", gpu.Cancel);

        // The running settings, or the saved ones if nothing is running.
        var settings = session.Current ?? SavedSettings();
        var on = settings is not null && GpuSettings.IsOn(settings);
        if (!on && !gpu.HasAdapter) return null;
        return new TrayMenuItem(
            fixedByOptions ? "Use graphics card (set on the command line)" : "Use graphics card (GPU)",
            () => gpu.Switch(!on), Checked: on, Enabled: !fixedByOptions && !session.IsBusy);
    }

    /// <summary>The settings in the file, or null if it cannot be read.</summary>
    private static Config? SavedSettings()
    {
        try
        {
            return Config.Load();
        }
        catch (Exception ex) when (ex is ConfigException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The downloaded models, each with its size; those not in use can be removed.</summary>
    private static TrayMenuItem ModelsItem(TrayIcon tray, Config? running, bool busy)
    {
        var saved = SavedSettings();
        Config[] inUse = [.. new[] { running, saved }.OfType<Config>()];
        var items = new List<TrayMenuItem>();
        try
        {
            foreach (var model in ModelInventory.List(ModelFiles.DefaultModelsRoot()))
            {
                items.Add(inUse.Any(model.IsUsedBy)
                    ? new TrayMenuItem($"{model.Description}, in use", Enabled: false)
                    : new TrayMenuItem($"Remove {model.Description}…", () => RemoveModel(tray, model), Enabled: !busy));
            }

            if (items.Count == 0) items.Add(new TrayMenuItem("No models downloaded", Enabled: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            items.Add(new TrayMenuItem("Could not list the models", Enabled: false));
        }

        items.Add(TrayMenuItem.Separator);
        items.Add(new TrayMenuItem("Open models folder", () => OpenFolder(tray, ModelFiles.DefaultModelsRoot())));
        if (saved?.ModelDir is { Length: > 0 } custom)
            items.Add(new TrayMenuItem("Open the folder in \"model_dir\"", () => OpenFolder(tray, custom)));
        return new TrayMenuItem("Models", Children: items);
    }

    private static void RemoveModel(TrayIcon tray, DownloadedModel model)
    {
        if (!ProcessConsole.Confirm(
                $"Remove {model.Description}?\n\nIt can be downloaded again."))
            return;

        try
        {
            ModelInventory.Remove(model);
            Console.WriteLine($"[oravo] removed {model.Description} from {model.Folder}");
            tray.Notify("Model removed", model.Description, warning: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[oravo] could not remove the model: {ex.Message}");
            tray.Notify("Could not remove the model", ex.Message);
        }
    }

    private static void OpenFolder(TrayIcon tray, string folder)
    {
        try
        {
            // This also fails for a path that is a file, so that only a folder is ever opened.
            Directory.CreateDirectory(folder);
            using var window = Process.Start(new ProcessStartInfo(Path.GetFullPath(folder)) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or Win32Exception)
        {
            Console.WriteLine($"[oravo] could not open {folder}: {ex.Message}");
            tray.Notify("Could not open the folder", ex.Message);
        }
    }

    private static List<TrayMenuItem> Menu(
        TrayIcon tray, ConsoleViewer viewer, TrayMenuItem? download, StartAtLogin? startup, bool busy,
        Action reload, TrayMenuItem? gpu, TrayMenuItem models)
    {
        var items = new List<TrayMenuItem>
        {
            new("Open console", viewer.Open),
            new("Edit settings", () => EditSettings(tray)),
            new("Reload settings", reload, Enabled: !busy),
            new("Reset settings…", () => ResetSettings(tray, reload), Enabled: !busy),
        };
        if (download is not null) items.Insert(0, download); // first, as nothing works without it
        if (gpu is not null) items.Add(gpu);
        items.Add(models);
        if (startup is not null)
        {
            var enabled = startup.IsEnabled;
            items.Add(new TrayMenuItem("Start at login", () =>
            {
                if (enabled) startup.Disable();
                else startup.Enable();
                Console.WriteLine($"[oravo] start at login: {(enabled ? "off" : "on")}");
            }, Checked: enabled));
        }

        items.Add(TrayMenuItem.Separator);
        items.Add(new TrayMenuItem("Quit", tray.Quit));
        return items;
    }

    private static void EditSettings(TrayIcon tray)
    {
        var path = Config.DefaultPath();
        try
        {
            SettingsEditor.EnsureExists(path);
            using var editor = Process.Start(SettingsEditor.Notepad(path));
            Console.WriteLine($"[oravo] editing {path}; choose \"Reload settings\" after saving");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Console.WriteLine($"[oravo] could not open the settings: {ex.Message}");
            tray.Notify("Could not open the settings", ex.Message);
        }
    }

    private static void ResetSettings(TrayIcon tray, Action reload)
    {
        if (!ProcessConsole.Confirm(
                "Replace your settings with the defaults?\n\n" +
                "A settings file with your own changes is first saved as config.json.bak."))
            return;

        var path = Config.DefaultPath();
        try
        {
            var backup = SettingsEditor.Reset(path);
            Console.WriteLine("[oravo] settings reset to the defaults" +
                              (backup is null ? "" : $"; the previous file is {backup}"));
            reload();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[oravo] could not reset the settings: {ex.Message}");
            tray.Notify("Could not reset the settings", ex.Message);
        }
    }

    private static void Report(string message)
    {
        if (ProcessConsole.IsAttached) Console.WriteLine($"[oravo] {message}");
        else ProcessConsole.ShowMessage(message);
    }
}
