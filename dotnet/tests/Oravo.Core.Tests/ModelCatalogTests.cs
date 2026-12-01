using System.Text.RegularExpressions;
using Oravo.Core;
using Xunit;

namespace Oravo.Core.Tests;

/// <summary>The model list is maintained by hand; these catch an incomplete or mistyped change.</summary>
public class ModelCatalogTests
{
    public static TheoryData<string> Models => [.. ModelCatalog.Repos.Keys];

    [Fact]
    public void EveryTableListsTheSameModels()
    {
        var models = ModelCatalog.Repos.Keys.Order().ToArray();
        Assert.Contains(ModelFiles.DefaultModel, models);
        Assert.Equal(models, ModelCatalog.Revisions.Keys.Order());
        Assert.Equal(models, ModelCatalog.BaseFiles.Keys.Order());
        Assert.Equal(models, ModelCatalog.VariantFiles.Keys.Order());
        Assert.Equal(models, ModelCatalog.Sha256.Keys.Order());
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void ADownloadIsPinnedToOneRevision(string model) =>
        Assert.Matches("^[0-9a-f]{40}$", ModelCatalog.Revisions[model]);

    [Theory]
    [MemberData(nameof(Models))]
    public void EveryFileHasADigestAndEveryDigestAFile(string model)
    {
        Assert.Equal(["fp32", "int8"], ModelCatalog.VariantFiles[model].Keys.Order());
        var files = ModelCatalog.BaseFiles[model]
            .Concat(ModelCatalog.VariantFiles[model].Values.SelectMany(names => names))
            .ToArray();

        Assert.Equal(files.Length, files.Distinct().Count());
        Assert.Equal(files.Order(), ModelCatalog.Sha256[model].Keys.Order());
        Assert.All(ModelCatalog.Sha256[model].Values, digest => Assert.Matches("^[0-9a-f]{64}$", digest));
        // A name is joined to a folder and to a web address.
        Assert.All(files, name => Assert.Matches(new Regex(@"^[A-Za-z0-9_\-]+(\.[A-Za-z0-9]+)+$"), name));
    }
}
