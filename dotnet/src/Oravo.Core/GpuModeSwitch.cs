using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oravo.Core;

/// <summary>The two settings that choose between the default (int8 on the processor) and the GPU.</summary>
public static class GpuSettings
{
    public static bool IsOn(Config cfg) => cfg.Quantization is null && cfg.Device != "cpu";

    /// <summary>
    /// Change only "quantization" and "device" in the config file, keeping everything else in it,
    /// including keys this program does not know. A missing or empty file starts from the defaults.
    /// </summary>
    /// <returns>The file's previous text.</returns>
    /// <exception cref="ConfigException">The file cannot be read as settings; it is left as it was.</exception>
    public static string Set(string path, bool gpu)
    {
        SettingsEditor.EnsureExists(path);
        var device = Config.Load(path).Device; // reports a broken file, with the line, before any change
        var previous = File.ReadAllText(path);
        var root = JsonNode.Parse(previous) as JsonObject
                   ?? throw new ConfigException($"{path} must contain a JSON object.");

        root["quantization"] = gpu ? null : JsonValue.Create("int8");
        // "auto" runs full precision on the GPU and int8 on the processor, so it is right both ways.
        // A "gpu" or "cpu" the user chose is kept where it still means the same.
        var keep = gpu ? "gpu" : "cpu";
        if (device != keep) root["device"] = JsonValue.Create("auto");

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
               {
                   Indented = true,
                   Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep names readable
               }))
            root.WriteTo(writer);
        File.WriteAllText(path, System.Text.Encoding.UTF8.GetString(buffer.ToArray()) + "\n");
        return previous;
    }
}

/// <summary>
/// "Use graphics card" in the tray menu: switches between int8 on the processor and the full-precision
/// model on the GPU, downloading the model first if needed. If Oravo cannot start with the new
/// settings, the previous ones are put back. It also offers to download a model that the settings need
/// and that is not there, as on first use (<see cref="Offer"/>), so that only one download runs at a
/// time.
/// </summary>
public sealed class GpuModeSwitch : IDisposable
{
    /// <summary>The full-precision model used about 1.9 GB of graphics memory in testing.</summary>
    private const long ComfortableMemory = 2_500L << 20;

    private readonly Func<string> _settingsPath;
    private readonly Func<IReadOnlyList<GraphicsAdapter>> _adapters;
    private readonly Func<string, bool> _confirm;
    private readonly Func<Config, IProgress<ModelDownloader.Progress>, CancellationToken, Task> _download;
    private readonly Action _reload;
    private readonly Action<string?> _status;
    private readonly Action<string, string, bool> _notify;
    private readonly Action<string> _log;
    private readonly Lock _lock = new();
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    private string? _undo; // the settings to restore if the switched ones do not start
    private bool _offering; // the question asked by Offer is open
    private bool _disposed;

    /// <param name="confirm">Ask a yes-or-no question.</param>
    /// <param name="download">Download the model the given settings need.</param>
    /// <param name="reload">Apply the saved settings.</param>
    /// <param name="status">Show progress, or null when there is none to show.</param>
    /// <param name="notify">Show a notification: title, text, and whether it is a warning.</param>
    public GpuModeSwitch(
        Func<string> settingsPath,
        Func<IReadOnlyList<GraphicsAdapter>> adapters,
        Func<string, bool> confirm,
        Func<Config, IProgress<ModelDownloader.Progress>, CancellationToken, Task> download,
        Action reload,
        Action<string?> status,
        Action<string, string, bool> notify,
        Action<string>? log = null)
    {
        _settingsPath = settingsPath;
        _adapters = adapters;
        _confirm = confirm;
        _download = download;
        _reload = reload;
        _status = status;
        _notify = notify;
        _log = log ?? Console.WriteLine;
    }

    public bool IsDownloading
    {
        get
        {
            lock (_lock) return _cancel is not null;
        }
    }

    /// <summary>The download in progress, for tests and shutdown.</summary>
    internal Task Work
    {
        get
        {
            lock (_lock) return _work;
        }
    }

    /// <summary>True if there is a graphics adapter the model could run on.</summary>
    public bool HasAdapter => _adapters().Any(a => !a.IsSoftware);

    /// <summary>Switch to the GPU (true) or back to the processor (false), asking first where needed.</summary>
    public void Switch(bool gpu)
    {
        if (IsDownloading) return;
        try
        {
            var path = _settingsPath();
            SettingsEditor.EnsureExists(path);
            var target = Config.Load(path);
            target.Quantization = gpu ? null : "int8";

            var questions = new List<string>();
            if (gpu)
            {
                var adapter = GpuSelection.Resolve(_adapters(), target.Gpu);
                if (adapter.IsSoftware) throw new ConfigException("There is no graphics card to use.");
                if (adapter.DedicatedMemory < ComfortableMemory)
                    questions.Add(
                        $"{adapter.Name} has little memory of its own ({adapter.DedicatedMemory >> 20:N0} MB). " +
                        "The full-precision model needs about 2 GB; on integrated graphics it was slower than " +
                        "the processor and used more main memory.");
            }

            var directory = target.ModelDir ?? ModelFiles.DefaultModelDir(target.Model);
            var missing = ModelFiles.MissingFiles(directory, target.Quantization, target.Model).Count > 0;
            if (missing)
                questions.Add(
                    $"The {(gpu ? "full-precision" : "int8")} model is not on this computer. Download it now " +
                    $"(about {(gpu ? "2.4 GB" : "660 MB")}) from Hugging Face? Dictation keeps working meanwhile.");

            if (questions.Count > 0)
            {
                if (!missing) questions.Add("Use the graphics card anyway?");
                if (!_confirm(string.Join("\n\n", questions))) return;
            }

            if (!missing)
            {
                Apply(gpu);
                return;
            }

            StartDownload(directory, target, () => Apply(gpu));
        }
        catch (Exception ex) when (ex is ConfigException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Report("Could not switch", ex.Message);
        }
    }

    /// <summary>
    /// If the model the given settings need is not on this computer, or is damaged, ask whether to
    /// download it, and load the settings once that is done. Does nothing while a download, or this
    /// question, is already under way. The settings file is not changed.
    /// </summary>
    /// <param name="downloaded">Called after the download, just before the reload.</param>
    /// <param name="damaged">
    /// A file does not match its digest. The download replaces the files that do not.
    /// </param>
    public void Offer(Config target, Action? downloaded = null, bool damaged = false)
    {
        lock (_lock)
        {
            if (_offering || _cancel is not null || _disposed) return;
            _offering = true;
        }

        try
        {
            var directory = target.ModelDir ?? ModelFiles.DefaultModelDir(target.Model);
            if (!damaged && ModelFiles.MissingFiles(directory, target.Quantization, target.Model).Count == 0) return;
            var size = target.Quantization == "int8" ? "660 MB" : "2.4 GB";
            var question = damaged
                ? $"The speech model in {directory} is damaged. Download the damaged files again " +
                  $"(up to about {size}) from Hugging Face? They are replaced."
                : $"The speech model is not on this computer. Download it now (about {size}) from Hugging Face?";
            if (!_confirm(question))
            {
                var item = damaged ? "Repair speech model" : "Download speech model";
                _log($"[oravo] not downloaded; choose \"{item}\" in the tray menu when ready");
                return;
            }

            StartDownload(directory, target, () =>
            {
                downloaded?.Invoke();
                _reload();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Report("Could not download the model", ex.Message);
        }
        finally
        {
            lock (_lock) _offering = false;
        }
    }

    /// <summary>Stop a download in progress. Files already complete are kept.</summary>
    public void Cancel()
    {
        lock (_lock) _cancel?.Cancel();
    }

    /// <summary>Call when a load succeeds: the switched settings work.</summary>
    public void LoadSucceeded()
    {
        lock (_lock) _undo = null;
    }

    /// <summary>
    /// Call when a load fails. If it followed a switch, the previous settings are written back and
    /// true is returned; the caller should then load again.
    /// </summary>
    public bool RestoreAfterFailedLoad()
    {
        string? undo;
        lock (_lock)
        {
            undo = _undo;
            _undo = null;
        }

        if (undo is null) return false;
        try
        {
            File.WriteAllText(_settingsPath(), undo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"[oravo] could not put the previous settings back: {ex.Message}");
            return false;
        }

        _log("[oravo] put the previous settings back");
        return true;
    }

    public void Dispose()
    {
        lock (_lock) _disposed = true;
        Cancel();
        Work.Wait(TimeSpan.FromSeconds(5)); // let the partly downloaded file be removed
    }

    private void Apply(bool gpu)
    {
        var previous = GpuSettings.Set(_settingsPath(), gpu);
        lock (_lock) _undo = previous;
        _log(gpu
            ? "[oravo] settings changed to use the graphics card (full-precision model)"
            : "[oravo] settings changed to use the processor (int8 model)");
        _reload();
    }

    /// <summary>Download in the background, then run <paramref name="then"/>.</summary>
    private void StartDownload(string directory, Config target, Action then)
    {
        CheckSpace(directory, target.Quantization == "int8" ? 1L << 30 : 3L << 30);
        lock (_lock)
        {
            if (_cancel is not null || _disposed) return;
            var cancel = new CancellationTokenSource();
            _cancel = cancel;
            _work = Task.Run(() => DownloadThen(target, then, cancel));
        }
    }

    private async Task DownloadThen(Config target, Action then, CancellationTokenSource cancel)
    {
        var applying = false;
        try
        {
            _log("[oravo] downloading the model; choose \"Cancel model download\" in the tray menu to stop");
            _status("Oravo: downloading the model…");
            await _download(target, new DownloadStatus(target, _status, _log), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            _log("[oravo] model downloaded");
            applying = true;
            _status(null); // before the reload, which sets its own status
            then();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            _log("[oravo] download cancelled; settings unchanged");
        }
        catch (Exception ex)
        {
            // Network and disk errors, a failed integrity check, or settings broken meanwhile.
            Report("Model download failed", ex.Message);
        }
        finally
        {
            lock (_lock) _cancel = null;
            cancel.Dispose();
            if (!applying) _status(null);
        }
    }

    private void Report(string title, string message)
    {
        _log($"[oravo] {title.ToLowerInvariant()}: {message}");
        _notify(title, message, true);
    }

    private static void CheckSpace(string directory, long needed)
    {
        long free;
        try
        {
            free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return; // a network folder, for example; the download itself will report a full disk
        }

        if (free < needed)
            throw new IOException($"Not enough free disk space: about {needed >> 30} GB is needed.");
    }

    /// <summary>Turns download progress into a short status line, and a console line every tenth.</summary>
    private sealed class DownloadStatus(Config target, Action<string?> status, Action<string> log)
        : IProgress<ModelDownloader.Progress>
    {
        private readonly IReadOnlyList<string> _files = ModelFiles.RequiredFiles(target.Quantization, target.Model);
        private string _file = "";
        private long _percent = -1;

        public void Report(ModelDownloader.Progress p)
        {
            var percent = p.Total is > 0 ? p.Received * 100 / p.Total.Value : 0;
            if (p.File == _file && percent == _percent) return;
            var tenth = p.File != _file || percent / 10 != _percent / 10;
            _file = p.File;
            _percent = percent;
            var position = _files.ToList().IndexOf(p.File) + 1;
            status($"Oravo: downloading file {position} of {_files.Count}, {percent}%");
            if (tenth) log($"[oravo]   {p.File}: {percent}% ({p.Received >> 20:N0} MB)");
        }
    }
}
