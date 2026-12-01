namespace Oravo.Core;

/// <summary>
/// Downloads the pinned model files from Hugging Face. This is the only network access Oravo makes.
/// Every file is verified against its pinned SHA-256 before it is moved into place.
/// </summary>
public static class ModelDownloader
{
    public const string HuggingFace = "https://huggingface.co";

    public readonly record struct Progress(string File, long Received, long? Total);

    public static async Task DownloadAsync(
        string model,
        string? quantization,
        string modelDir,
        HttpClient? http = null,
        string baseUrl = HuggingFace,
        IProgress<Progress>? progress = null,
        CancellationToken cancellation = default)
    {
        var files = ModelFiles.RequiredFiles(quantization, model); // also rejects unknown models
        var ownsClient = http is null;
        http ??= CreateClient();
        try
        {
            Directory.CreateDirectory(modelDir);
            foreach (var name in files)
            {
                var expected = ModelCatalog.Sha256[model][name];
                var target = Path.Combine(modelDir, name);

                // Skip files that are already present and correct, so a retry only fetches the rest.
                if (File.Exists(target) && ModelFiles.ComputeSha256(target) == expected) continue;

                var url = $"{baseUrl.TrimEnd('/')}/{ModelCatalog.Repos[model]}/resolve/{ModelCatalog.Revisions[model]}/{name}";
                var partial = target + ".part";
                try
                {
                    await FetchAsync(http, url, partial, name, progress, cancellation);
                    var actual = ModelFiles.ComputeSha256(partial);
                    if (actual != expected)
                        throw new ModelIntegrityException(
                            $"Model integrity check failed for {name} (expected SHA-256 {expected}, got {actual}). " +
                            "The download was discarded; try again.");
                    File.Move(partial, target, overwrite: true);
                }
                finally
                {
                    if (File.Exists(partial)) File.Delete(partial);
                }
            }
        }
        finally
        {
            if (ownsClient) http.Dispose();
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        // A generic client name only; nothing about the user or machine is sent.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("oravo-dotnet");
        return client;
    }

    private static async Task FetchAsync(
        HttpClient http, string url, string destination, string name, IProgress<Progress>? progress, CancellationToken ct)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"Download of {name} failed: HTTP {(int)response.StatusCode} from {url}");
        var total = response.Content.Headers.ContentLength;
        await using var source = await response.Content.ReadAsStreamAsync(ct);
        await using var output = File.Create(destination);
        var buffer = new byte[1024 * 1024];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;
            progress?.Report(new Progress(name, received, total));
        }

        if (total is not null && received != total)
            throw new IOException($"Download of {name} ended early ({received} of {total} bytes).");
    }
}
