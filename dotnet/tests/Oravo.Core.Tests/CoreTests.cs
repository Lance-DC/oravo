using Oravo.Core;

namespace Oravo.Core.Tests;

public class DeviceSelectionTests
{
    private static readonly string[] CpuOnly = ["AzureExecutionProvider", "CPUExecutionProvider"];
    private static readonly string[] WithDml = ["DmlExecutionProvider", "CPUExecutionProvider"];

    [Fact]
    public void CpuOnlyBuildStaysOnCpuAndGpuIsRejected()
    {
        Assert.Equal(["CPUExecutionProvider"], DeviceSelection.SelectProviders("auto", CpuOnly));
        Assert.Equal(["CPUExecutionProvider"], DeviceSelection.SelectProviders("cpu", CpuOnly));
        Assert.Throws<InvalidOperationException>(() => DeviceSelection.SelectProviders("gpu", CpuOnly));
    }

    [Fact]
    public void AutoUsesGpuForFp32ButNotInt8()
    {
        Assert.Equal(["DmlExecutionProvider", "CPUExecutionProvider"],
            DeviceSelection.SelectProviders("auto", WithDml, null));
        Assert.Equal(["CPUExecutionProvider"], DeviceSelection.SelectProviders("auto", WithDml, "int8"));
    }

    [Fact]
    public void GpuForcesProviderEvenForInt8AndCpuNeverUsesIt()
    {
        Assert.Equal(["DmlExecutionProvider", "CPUExecutionProvider"],
            DeviceSelection.SelectProviders("gpu", WithDml, "int8"));
        Assert.Equal(["CPUExecutionProvider"], DeviceSelection.SelectProviders("cpu", WithDml, null));
    }

    [Fact]
    public void UnknownDeviceIsRejected() =>
        Assert.Throws<ArgumentException>(() => DeviceSelection.SelectProviders("tpu", WithDml));
}

public class ModelFilesTests
{
    [Theory]
    [InlineData("nemo-parakeet-tdt-0.6b-v2", "int8")]
    [InlineData("nemo-parakeet-tdt-0.6b-v2", null)]
    public void EveryRequiredFileHasAPinnedDigest(string model, string? quantization)
    {
        foreach (var name in ModelFiles.RequiredFiles(quantization, model))
        {
            Assert.True(ModelCatalog.Sha256[model].TryGetValue(name, out var digest), $"{model}/{name}");
            Assert.Equal(64, digest!.Length);
        }
    }

    [Fact]
    public void Int8AndFp32ListDifferentEncoders()
    {
        Assert.Contains("encoder-model.int8.onnx", ModelFiles.RequiredFiles("int8"));
        Assert.Contains("encoder-model.onnx.data", ModelFiles.RequiredFiles(null));
        Assert.DoesNotContain("encoder-model.int8.onnx", ModelFiles.RequiredFiles(null));
    }

    [Fact]
    public void UnknownModelIsRejected() =>
        Assert.Throws<ArgumentException>(() => ModelFiles.RequiredFiles("int8", "no-such-model"));

    [Fact]
    public void CorruptedFileFailsIntegrityCheck()
    {
        var dir = Directory.CreateTempSubdirectory("oravo-test").FullName;
        try
        {
            foreach (var name in ModelFiles.RequiredFiles("int8"))
                File.WriteAllText(Path.Combine(dir, name), "not the real model");
            Assert.Empty(ModelFiles.MissingFiles(dir, "int8"));
            var ex = Assert.Throws<ModelIntegrityException>(() =>
                ModelFiles.Verify(ModelFiles.DefaultModel, "int8", dir));
            Assert.Contains("integrity check failed", ex.Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void MissingFilesAreListed()
    {
        var dir = Directory.CreateTempSubdirectory("oravo-test").FullName;
        try
        {
            Assert.Equal(ModelFiles.RequiredFiles("int8").Count, ModelFiles.MissingFiles(dir, "int8").Count);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}

public class VocabularyTests
{
    private static Vocabulary Make(params string[] lines)
    {
        var path = Path.GetTempFileName();
        File.WriteAllLines(path, lines);
        try { return Vocabulary.Load(path); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void DecodesSentencePiecesAndSpacing()
    {
        // ids: 0 "▁hello", 1 "▁world", 2 ",", 3 ".", 4 "<blk>"
        var vocab = Make("▁hello 0", "▁world 1", ", 2", ". 3", "<blk> 4");
        Assert.Equal(5, vocab.Size);
        Assert.Equal(4, vocab.BlankId);
        Assert.Equal("hello, world.", vocab.Decode([0, 2, 1, 3]));
        Assert.Equal("hello world", vocab.Decode([0, 1]));
        Assert.Equal("", vocab.Decode([]));
    }

    [Fact]
    public void MissingBlankTokenIsAnError()
    {
        var path = Path.GetTempFileName();
        File.WriteAllLines(path, ["a 0"]);
        try { Assert.Throws<InvalidDataException>(() => Vocabulary.Load(path)); }
        finally { File.Delete(path); }
    }
}

public class WavReaderTests
{
    private static MemoryStream Wav(int rate, short channels, params short[] samples)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("RIFF"u8.ToArray());
            w.Write(36 + samples.Length * 2);
            w.Write("WAVEfmt "u8.ToArray());
            w.Write(16);
            w.Write((short)1);
            w.Write(channels);
            w.Write(rate);
            w.Write(rate * channels * 2);
            w.Write((short)(channels * 2));
            w.Write((short)16);
            w.Write("data"u8.ToArray());
            w.Write(samples.Length * 2);
            foreach (var s in samples) w.Write(s);
        }

        ms.Position = 0;
        return ms;
    }

    [Fact]
    public void ReadsPcm16AsFloats()
    {
        var samples = WavReader.Read(Wav(16000, 1, 0, 16384, -32768));
        Assert.Equal([0f, 0.5f, -1f], samples);
    }

    [Fact]
    public void StereoIsAveragedToMono()
    {
        var samples = WavReader.Read(Wav(16000, 2, 16384, -16384, 32767, 0));
        Assert.Equal(2, samples.Length);
        Assert.Equal(0f, samples[0], 4);
        Assert.Equal(0.5f, samples[1], 3);
    }

    [Fact]
    public void ResamplesToModelRate()
    {
        var samples = WavReader.Read(Wav(8000, 1, 0, 100, 200, 300));
        Assert.Equal(8, samples.Length);
    }

    [Fact]
    public void RejectsNonWav() =>
        Assert.Throws<InvalidDataException>(() => WavReader.Read(new MemoryStream(new byte[64])));
}

/// <summary>
/// The expected transcripts were produced from the same audio by Oravo 0.4, which used another
/// library (onnx-asr) to run the model, so these must match exactly.
/// </summary>
public class ParityTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    [ModelTheory]
    [InlineData("clip1")]
    [InlineData("clip2")]
    public void MatchesExpectedTranscriptOnCpu(string clip)
    {
        using var transcriber = new Transcriber(device: "cpu");
        var expected = File.ReadAllText(Fixture($"{clip}.expected.txt"));
        Assert.Equal(expected, transcriber.TranscribeFile(Fixture($"{clip}.wav")));
        Assert.Equal(["CPUExecutionProvider"], transcriber.Providers);
    }

    [ModelFact]
    public void SilenceTranscribesToNothing()
    {
        using var transcriber = new Transcriber(device: "cpu");
        Assert.Equal("", transcriber.Transcribe(new float[16000]));
    }

    [ModelFact]
    public void RunsWithoutTheMemoryArenaOnTheCpuAndStillMatches()
    {
        using var transcriber = new Transcriber(device: "cpu");
        transcriber.Load();
        Assert.False(transcriber.UsesCpuMemoryArena);

        // Alternate clip lengths, so differently sized buffers are needed between runs.
        foreach (var clip in new[] { "clip1", "clip2", "clip1" })
            Assert.Equal(
                File.ReadAllText(Fixture($"{clip}.expected.txt")),
                transcriber.TranscribeFile(Fixture($"{clip}.wav")));
    }

    [Fact]
    public void MissingModelGivesActionableError()
    {
        var dir = Directory.CreateTempSubdirectory("oravo-empty").FullName;
        try
        {
            using var transcriber = new Transcriber(modelDir: dir);
            var ex = Assert.Throws<ModelMissingException>(() => transcriber.Load());
            Assert.Contains("Model not found", ex.Message);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
