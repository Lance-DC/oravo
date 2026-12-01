using Oravo.Core;
using Xunit;

namespace Oravo.Core.Tests;

public sealed class ModelInventoryTests : IDisposable
{
    private const string V2 = ModelFiles.DefaultModel;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"oravo models {Guid.NewGuid():N}");

    private string Folder(string model = V2) => Path.Combine(_root, model);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Put(string name, int bytes = 1, string model = V2)
    {
        var path = Path.Combine(Folder(model), name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private void Download(string? quantization, string model = V2)
    {
        foreach (var name in ModelFiles.RequiredFiles(quantization, model)) Put(name, model: model);
    }

    private DownloadedModel Find(string? quantization) =>
        ModelInventory.List(_root).Single(m => m.Model == V2 && m.Quantization == quantization);

    [Fact]
    public void ListsNothingWhereThereIsNothing()
    {
        Assert.Empty(ModelInventory.List(_root));
        Put("vocab.txt"); // the shared files alone are not a model
        Assert.Empty(ModelInventory.List(_root));
    }

    [Fact]
    public void ListsEachPrecisionWithItsSizeAndWhetherItIsComplete()
    {
        Download("int8");
        Put("encoder-model.int8.onnx", 700);
        Put("encoder-model.onnx", 20);
        Put("encoder-model.onnx.data.part", 3000);

        var models = ModelInventory.List(_root);

        Assert.Equal(2, models.Count);
        Assert.Equal(new DownloadedModel(V2, "int8", Folder(), 701, true), Find("int8"));
        Assert.Equal(new DownloadedModel(V2, null, Folder(), 3020, false), Find(null));
    }

    [Theory]
    [InlineData("int8", 661_000_000L, true, "Parakeet v2, int8 (0.7 GB)")]
    [InlineData(null, 2_400_000_000L, true, "Parakeet v2, full precision (2.4 GB)")]
    [InlineData(null, 41_500_000L, false, "Parakeet v2, full precision (42 MB, incomplete)")]
    public void DescribesAModel(string? quantization, long bytes, bool complete, string expected)
    {
        var culture = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, new DownloadedModel(V2, quantization, Folder(), bytes, complete).Description);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void KnowsWhichModelTheSettingsUse()
    {
        Download("int8");
        Download(null);
        var int8 = Find("int8");
        var full = Find(null);

        Assert.True(int8.IsUsedBy(new Config()));
        Assert.False(full.IsUsedBy(new Config()));
        Assert.True(full.IsUsedBy(new Config { Quantization = null }));
        Assert.False(int8.IsUsedBy(new Config { Model = "another-model" }));
        // A folder named in the settings counts, however it is written.
        Assert.True(int8.IsUsedBy(new Config { ModelDir = Folder().ToUpperInvariant() + "\\" }));
        Assert.False(int8.IsUsedBy(new Config { ModelDir = Path.Combine(_root, "elsewhere") }));
        Assert.False(int8.IsUsedBy(new Config { ModelDir = "" }));
    }

    [Fact]
    public void RemovingOnePrecisionKeepsTheOtherAndTheSharedFiles()
    {
        Download("int8");
        Download(null);
        var partial = Put("encoder-model.onnx.part");

        ModelInventory.Remove(Find(null));

        Assert.False(File.Exists(partial));
        Assert.Empty(ModelFiles.MissingFiles(Folder(), "int8"));
        Assert.Equal(["int8"], ModelInventory.List(_root).Select(m => m.Quantization));
    }

    [Fact]
    public void RemovingTheLastPrecisionRemovesTheFolder()
    {
        Download(null);
        Put(Path.Combine(".cache", "huggingface", "download", "vocab.txt.metadata"));

        ModelInventory.Remove(Find(null));

        Assert.False(Directory.Exists(Folder()));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void OtherFilesInAModelFolderAreKept()
    {
        Download("int8");
        var mine = Put("my-notes.txt");
        var cached = Put(Path.Combine(".cache", "mine.bin"));

        ModelInventory.Remove(Find("int8"));

        Assert.True(File.Exists(mine));
        Assert.True(File.Exists(cached));
        Assert.Equal(2, Directory.EnumerateFiles(Folder(), "*", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public void AFileInUseIsReported()
    {
        Download("int8");
        var model = Find("int8");
        using var held = new FileStream(
            Path.Combine(Folder(), "encoder-model.int8.onnx"), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.ThrowsAny<IOException>(() => ModelInventory.Remove(model));
        Assert.True(File.Exists(Path.Combine(Folder(), "vocab.txt"))); // shared files go last
    }
}
