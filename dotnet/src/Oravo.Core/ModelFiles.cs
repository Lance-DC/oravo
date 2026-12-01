using System.Security.Cryptography;

namespace Oravo.Core;

/// <summary>Raised when a model file does not match its pinned SHA-256 digest.</summary>
public sealed class ModelIntegrityException(string message, string? file = null) : Exception(message)
{
    /// <summary>The damaged file on disk; null if it was a download that did not match.</summary>
    public string? File { get; } = file;
}

/// <summary>Raised when files of the model to be loaded are not on this computer.</summary>
public sealed class ModelMissingException(string message) : FileNotFoundException(message);

/// <summary>Locating, listing and verifying the model files on disk.</summary>
public static class ModelFiles
{
    public const string DefaultModel = "nemo-parakeet-tdt-0.6b-v2";

    /// <summary>The folder that holds the usual model folders.</summary>
    public static string DefaultModelsRoot()
    {
        var local = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        var root = string.IsNullOrEmpty(local)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
            : local;
        return Path.Combine(root, "oravo", "models");
    }

    public static string DefaultModelDir(string model) => Path.Combine(DefaultModelsRoot(), model);

    /// <summary>Files the runtime needs inside the model folder. quantization: "int8" or null (fp32).</summary>
    public static IReadOnlyList<string> RequiredFiles(string? quantization, string model = DefaultModel)
    {
        if (!ModelCatalog.Repos.ContainsKey(model))
            throw new ArgumentException(
                $"Unknown model '{model}'. Choose one of: {string.Join(", ", ModelCatalog.Repos.Keys)}");
        var variant = quantization == "int8" ? "int8" : "fp32";
        return [.. ModelCatalog.BaseFiles[model], .. ModelCatalog.VariantFiles[model][variant]];
    }

    public static IReadOnlyList<string> MissingFiles(string modelDir, string? quantization, string model = DefaultModel) =>
        [.. RequiredFiles(quantization, model).Where(name => !File.Exists(Path.Combine(modelDir, name)))];

    /// <summary>Lowercase hex SHA-256 of a file.</summary>
    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Verify every file used by the selected model before it is loaded.</summary>
    public static void Verify(string model, string? quantization, string modelDir)
    {
        foreach (var name in RequiredFiles(quantization, model))
        {
            var path = Path.Combine(modelDir, name);
            var expected = ModelCatalog.Sha256[model][name];
            string actual;
            try
            {
                actual = ComputeSha256(path);
            }
            catch (IOException ex)
            {
                throw new FileNotFoundException($"Cannot read model file {path}: {ex.Message}", ex);
            }

            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new ModelIntegrityException(
                    $"Model integrity check failed for {path} (expected SHA-256 {expected}, got {actual}). " +
                    "Delete the model folder and download the model again.", path);
        }
    }
}
