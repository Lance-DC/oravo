using System.Globalization;

namespace Oravo.Core;

/// <summary>One precision of one model, found in its usual folder.</summary>
/// <param name="Quantization">"int8", or null for full precision.</param>
/// <param name="Bytes">Size of the files that are particular to this precision.</param>
/// <param name="Complete">False if some of its files are missing, such as after a stopped download.</param>
public sealed record DownloadedModel(string Model, string? Quantization, string Folder, long Bytes, bool Complete)
{
    /// <summary>A short name for menus and messages, such as "Parakeet v2, int8 (0.7 GB)".</summary>
    public string Description
    {
        get
        {
            var family = Model switch
            {
                "nemo-parakeet-tdt-0.6b-v2" => "Parakeet v2",
                _ => Model,
            };
            var precision = Quantization == "int8" ? "int8" : "full precision";
            var size = Bytes >= 100_000_000
                ? $"{(Bytes / 1e9).ToString("0.0", CultureInfo.CurrentCulture)} GB"
                : $"{Math.Ceiling(Bytes / 1e6)} MB";
            return $"{family}, {precision} ({size}{(Complete ? "" : ", incomplete")})";
        }
    }

    /// <summary>True if these settings load this model from this folder.</summary>
    public bool IsUsedBy(Config cfg)
    {
        if (cfg.Quantization != Quantization) return false;
        var used = cfg.ModelDir ?? Path.Combine(Path.GetDirectoryName(Folder)!, cfg.Model);
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(used))
                .Equals(Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false; // not a usable path, so nothing can be loaded from it
        }
    }
}

/// <summary>
/// The "Models" menu: which models are in the usual folders, and removing one. A model folder named in
/// the settings ("model_dir") is the user's own and is not listed or changed.
/// </summary>
public static class ModelInventory
{
    private static readonly string?[] Precisions = ["int8", null];

    /// <param name="modelsRoot">The folder that holds the usual model folders.</param>
    public static IReadOnlyList<DownloadedModel> List(string modelsRoot)
    {
        var found = new List<DownloadedModel>();
        foreach (var model in ModelCatalog.Repos.Keys)
        {
            var folder = Path.Combine(modelsRoot, model);
            if (!Directory.Exists(folder)) continue;
            foreach (var quantization in Precisions)
            {
                var own = OwnFiles(model, quantization);
                long bytes = 0;
                var any = false;
                foreach (var name in own.SelectMany(WithPartial))
                {
                    var file = new FileInfo(Path.Combine(folder, name));
                    if (!file.Exists) continue;
                    any = true;
                    bytes += file.Length;
                }

                if (any)
                    found.Add(new DownloadedModel(model, quantization, folder, bytes,
                        Complete: ModelFiles.MissingFiles(folder, quantization, model).Count == 0));
            }
        }

        return found;
    }

    /// <summary>
    /// Delete this precision's files. The files both precisions share, and then the folder, go with the
    /// last one. Only files Oravo or its downloader made are deleted.
    /// </summary>
    /// <exception cref="IOException">A file is in use, for example.</exception>
    /// <exception cref="UnauthorizedAccessException">A file may not be deleted.</exception>
    public static void Remove(DownloadedModel model)
    {
        Delete(model.Folder, OwnFiles(model.Model, model.Quantization));

        var other = model.Quantization == "int8" ? null : "int8";
        if (OwnFiles(model.Model, other).SelectMany(WithPartial)
            .Any(name => File.Exists(Path.Combine(model.Folder, name))))
            return;

        Delete(model.Folder, ModelCatalog.BaseFiles[model.Model]);

        // The downloader of Oravo 0.4 kept its notes here.
        var cache = Path.Combine(model.Folder, ".cache");
        var notes = Path.Combine(cache, "huggingface");
        if (Directory.Exists(notes)) Directory.Delete(notes, recursive: true);
        DeleteIfEmpty(cache);
        DeleteIfEmpty(model.Folder);
    }

    private static string[] OwnFiles(string model, string? quantization) =>
        ModelCatalog.VariantFiles[model][quantization == "int8" ? "int8" : "fp32"];

    /// <summary>A file, and what an unfinished download of it is called.</summary>
    private static string[] WithPartial(string name) => [name, name + ".part"];

    private static void Delete(string folder, IEnumerable<string> names)
    {
        foreach (var name in names.SelectMany(WithPartial))
            File.Delete(Path.Combine(folder, name)); // does nothing if there is no such file
    }

    private static void DeleteIfEmpty(string folder)
    {
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);
    }
}
