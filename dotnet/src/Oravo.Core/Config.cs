using System.Text.Json;

namespace Oravo.Core;

/// <summary>Raised when config.json holds a value Oravo cannot use.</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>
/// User configuration, in %APPDATA%\oravo\config.json. The key names are those of Oravo 0.4, so its
/// settings carry over.
/// </summary>
public sealed class Config
{
    /// <summary>Parakeet model name; only the TDT models run in this port.</summary>
    public string Model { get; set; } = ModelFiles.DefaultModel;

    /// <summary>"int8" or null for full precision.</summary>
    public string? Quantization { get; set; } = "int8";

    /// <summary>Where the downloaded model lives; null uses %LOCALAPPDATA%\oravo\models\&lt;model&gt;.</summary>
    public string? ModelDir { get; set; }

    /// <summary>"auto", "gpu" or "cpu".</summary>
    public string Device { get; set; } = "auto";

    /// <summary>
    /// Graphics adapter to use on the GPU: a number or part of its name, as listed by the `devices`
    /// command; null picks automatically, preferring NVIDIA.
    /// </summary>
    public string? Gpu { get; set; }

    /// <summary>
    /// Has no effect; kept so that settings files from Oravo 0.4 stay as they were. The network is used
    /// only to download a model, after the user asks or agrees.
    /// </summary>
    public bool Offline { get; set; } = true;

    /// <summary>Hold this to talk, e.g. "ctrl_r", "f9", "ctrl+shift+space".</summary>
    public string Hotkey { get; set; } = "ctrl_r";

    /// <summary>Audio input device: an index or a name substring; null uses the system default.</summary>
    public string? InputDevice { get; set; }

    public int SampleRate { get; set; } = 16000;
    public double MinSeconds { get; set; } = 0.3;
    public double MaxSeconds { get; set; } = 120.0;
    public bool Indicator { get; set; } = true;
    public bool TrailingSpace { get; set; } = true;

    /// <summary>
    /// Pause after each typed character, in milliseconds. The default of 20 is what the current Windows
    /// Notepad needed on a slower computer. 0 pastes through the clipboard instead: instant, but the
    /// text is briefly on the clipboard, so typing is the default for confidential dictation.
    /// </summary>
    public int TypeDelayMs { get; set; } = TextOutput.SuggestedTypingDelay;

    private static readonly string[] FullPrecision = ["", "null", "none", "fp32", "float32", "full"];

    /// <summary>
    /// Accept "int8" or null; treat common spellings of full precision (such as the string "null"
    /// from a quoted value) as null. File names are built from this value, so a stray string would
    /// otherwise look for a file that does not exist.
    /// </summary>
    public static string? NormalizeQuantization(string? value)
    {
        if (value is null) return null;
        var text = value.Trim().ToLowerInvariant();
        if (text == "int8") return "int8";
        if (FullPrecision.Contains(text)) return null;
        throw new ConfigException($"Invalid quantization '{value}' in config. Use \"int8\" or null (no quotes).");
    }

    public static string NormalizeDevice(string? value)
    {
        var text = value?.Trim().ToLowerInvariant() ?? "auto";
        if (text is not ("auto" or "gpu" or "cpu"))
            throw new ConfigException($"Invalid device '{value}' in config. Use \"auto\", \"gpu\" or \"cpu\".");
        return text;
    }

    public static string DefaultPath()
    {
        var appData = Environment.GetEnvironmentVariable("APPDATA");
        var root = string.IsNullOrEmpty(appData)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
            : appData;
        return Path.Combine(root, "oravo", "config.json");
    }

    /// <summary>Apply per-run command-line overrides without touching the saved config.</summary>
    public Config ApplyOverrides(string? device = null, string? precision = null, string? gpu = null)
    {
        if (!string.IsNullOrEmpty(gpu)) Gpu = gpu;
        if (!string.IsNullOrEmpty(device)) Device = device;
        if (!string.IsNullOrEmpty(precision)) Quantization = precision == "int8" ? "int8" : null;
        return this;
    }

    /// <summary>Check values that would otherwise fail confusingly later.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Hotkey)) throw new ConfigException("hotkey must not be empty.");
        var unknown = ComboTracker.UnknownKeys(Hotkey);
        if (unknown.Count > 0)
            throw new ConfigException(
                $"Unknown key in hotkey: '{string.Join("', '", unknown)}'. Examples: ctrl_r, f9, ctrl+shift+space.");
        if (SampleRate != WavReader.ModelSampleRate)
            throw new ConfigException(
                $"sample_rate {SampleRate} is not supported; this port records at {WavReader.ModelSampleRate} Hz.");
        if (MinSeconds < 0 || MaxSeconds <= 0 || MaxSeconds < MinSeconds)
            throw new ConfigException("min_seconds and max_seconds are invalid.");
        if (TypeDelayMs is < 0 or > 1000)
            throw new ConfigException("type_delay_ms must be between 0 and 1000.");
    }

    public static Config Load(string? path = null)
    {
        path ??= DefaultPath();
        var cfg = new Config();
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                throw new ConfigException(
                    $"{path} is empty. Choose \"Reset settings\" in the tray menu, or delete the file.");
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(text);
            }
            catch (JsonException ex)
            {
                // The parser counts lines from zero.
                var where = ex.LineNumber is { } line ? $" near line {line + 1}" : "";
                throw new ConfigException(
                    $"Could not read {path}: it is not valid JSON{where}. " +
                    "Look for a missing or extra comma, quote or bracket.");
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new ConfigException($"{path} must contain a JSON object.");
                foreach (var prop in doc.RootElement.EnumerateObject())
                    cfg.Set(prop.Name, prop.Value);
            }
        }

        cfg.Quantization = NormalizeQuantization(cfg.Quantization);
        cfg.Device = NormalizeDevice(cfg.Device);
        return cfg;
    }

    private void Set(string key, JsonElement v)
    {
        switch (key)
        {
            case "model": Model = Str(key, v) ?? Model; break;
            case "quantization": Quantization = Str(key, v); break;
            case "model_dir": ModelDir = Str(key, v); break;
            case "device": Device = Str(key, v) ?? "auto"; break;
            case "gpu": Gpu = NumberOrText(key, v); break;
            case "offline": Offline = Bool(key, v); break;
            case "hotkey": Hotkey = Str(key, v) ?? Hotkey; break;
            case "input_device": InputDevice = NumberOrText(key, v); break;
            case "sample_rate": SampleRate = (int)Num(key, v); break;
            case "min_seconds": MinSeconds = Num(key, v); break;
            case "max_seconds": MaxSeconds = Num(key, v); break;
            case "indicator": Indicator = Bool(key, v); break;
            case "trailing_space": TrailingSpace = Bool(key, v); break;
            case "type_delay_ms": TypeDelayMs = (int)Num(key, v); break;
            // Unknown keys are ignored.
        }
    }

    private static string? Str(string key, JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => v.GetString(),
        _ => throw new ConfigException($"Invalid value for '{key}' in config: expected text or null."),
    };

    private static string? NumberOrText(string key, JsonElement v) =>
        v.ValueKind == JsonValueKind.Number ? v.GetRawText() : Str(key, v);

    private static bool Bool(string key, JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new ConfigException($"Invalid value for '{key}' in config: expected true or false."),
    };

    private static double Num(string key, JsonElement v) =>
        v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)
            ? d
            : throw new ConfigException($"Invalid value for '{key}' in config: expected a number.");

    public string Save(string? path = null)
    {
        path ??= DefaultPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = File.Create(path))
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("model", Model);
            WriteNullable(w, "quantization", Quantization);
            WriteNullable(w, "model_dir", ModelDir);
            w.WriteString("device", Device);
            WriteNumberOrText(w, "gpu", Gpu);
            w.WriteBoolean("offline", Offline);
            w.WriteString("hotkey", Hotkey);
            WriteNumberOrText(w, "input_device", InputDevice);
            w.WriteNumber("sample_rate", SampleRate);
            w.WriteNumber("min_seconds", MinSeconds);
            w.WriteNumber("max_seconds", MaxSeconds);
            w.WriteBoolean("indicator", Indicator);
            w.WriteBoolean("trailing_space", TrailingSpace);
            w.WriteNumber("type_delay_ms", TypeDelayMs);
            w.WriteEndObject();
        }

        File.AppendAllText(path, "\n");
        return path;
    }

    /// <summary>Write a device number as a JSON number and a name as text.</summary>
    private static void WriteNumberOrText(Utf8JsonWriter w, string name, string? value)
    {
        if (value is { Length: > 0 } && value.All(char.IsAsciiDigit)) w.WriteNumber(name, long.Parse(value));
        else WriteNullable(w, name, value);
    }

    private static void WriteNullable(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name);
        else w.WriteString(name, value);
    }
}
