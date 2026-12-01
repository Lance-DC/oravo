using Oravo.Core;

namespace Oravo.Core.Tests;

public class WordAccuracyTests
{
    [Fact]
    public void CapitalsPunctuationHyphensAndCurlyApostrophesDoNotCount()
    {
        var result = WordAccuracy.Compare(
            "The factory-shipped iLO isn't ready: check it.", "the Factory shipped ILO isn’t ready, check it");
        Assert.Equal(0, result.Errors);
        Assert.Equal(8, result.ReferenceWords);
        Assert.Equal(["a", "two", "plus", "one", "3", "30"], WordAccuracy.Words("a two-plus-one... 3:30!"));
        Assert.Equal(["users", "tis"], WordAccuracy.Words("users' 'tis"));
    }

    [Fact]
    public void CountsChangedMissedAndAddedWords()
    {
        var result = WordAccuracy.Compare(
            "supplements the HPE SimpliVity for VM Essentials then install Morpheus now",
            "supplements the HPE Simpli for VM Essentials then install the Morpheus");
        Assert.Equal(1, result.Count(WordAccuracy.Kind.Changed));
        Assert.Equal(1, result.Count(WordAccuracy.Kind.Added));
        Assert.Equal(1, result.Count(WordAccuracy.Kind.Missed));
        Assert.Equal(11, result.ReferenceWords);
        Assert.Equal(3.0 / 11, result.ErrorRate, 6);
        Assert.Equal(
            [
                "...supplements the HPE [said: SimpliVity | got: Simpli]",
                "...Essentials then install [said: (nothing) | got: the]",
                "...then install Morpheus [said: now | got: (nothing)]",
            ],
            result.Differences());
    }

    [Fact]
    public void AdjacentDifferencesAreReportedTogether()
    {
        var difference = Assert.Single(WordAccuracy.Compare("go to the log in page", "go to the login page").Differences());
        Assert.Equal("...go to the [said: log in | got: login]", difference);
    }

    [Fact]
    public void EmptyTextsAreHandled()
    {
        Assert.Equal(1.0, WordAccuracy.Compare("one two", "").ErrorRate);
        Assert.Equal(0.0, WordAccuracy.Compare("", "").ErrorRate);
        Assert.Equal(2, WordAccuracy.Compare("", "one two").Count(WordAccuracy.Kind.Added));
    }
}

public class AudioFileTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    [Theory]
    [InlineData("clip1.m4a")]
    [InlineData("clip1.mp3")]
    [InlineData("clip2.m4a")]
    [InlineData("clip2.mp3")]
    public void DecodesCompressedAudioToTheSameLengthAndSoundAsTheWav(string name)
    {
        var wav = AudioFile.Read(Fixture(Path.ChangeExtension(name, ".wav")));
        var decoded = AudioFile.Read(Fixture(name));

        // Encoders add a little silence at the ends.
        Assert.InRange(decoded.Length, wav.Length - 1600, wav.Length + 4800);
        Assert.All(decoded, s => Assert.InRange(s, -1.5f, 1.5f));
        static double Loudness(float[] s) => Math.Sqrt(s.Sum(x => (double)x * x) / s.Length);
        Assert.InRange(Loudness(decoded) / Loudness(wav), 0.8, 1.2);
    }

    [Fact]
    public void TheKindIsChosenFromTheContentsNotTheName()
    {
        var folder = Directory.CreateTempSubdirectory("oravo-audio").FullName;
        var disguisedWav = Path.Combine(folder, "really-a-wav.m4a");
        File.Copy(Fixture("clip1.wav"), disguisedWav);
        Assert.Equal(AudioFile.Read(Fixture("clip1.wav")), AudioFile.Read(disguisedWav));
        var disguisedM4a = Path.Combine(folder, "really-an-m4a.wav");
        File.Copy(Fixture("clip1.m4a"), disguisedM4a);
        Assert.True(AudioFile.Read(disguisedM4a).Length > 16000);
    }

    [Theory]
    [InlineData("")]
    [InlineData("this is not audio at all, just some text in a file")]
    public void SomethingThatIsNotAudioIsRejectedWithAMessage(string content)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("oravo-audio").FullName, "bad.mp3");
        File.WriteAllText(path, content);
        Assert.Throws<InvalidDataException>(() => AudioFile.Read(path));
    }

    [Fact]
    public void AMissingFileIsReportedAsMissing() =>
        Assert.Throws<FileNotFoundException>(() => AudioFile.Read(Fixture("nope.m4a")));

    [ModelTheory]
    [InlineData("clip1.m4a")]
    [InlineData("clip1.mp3")]
    [InlineData("clip2.m4a")]
    [InlineData("clip2.mp3")]
    public void CompressedClipsTranscribeCloseToTheExpectedText(string name)
    {
        using var transcriber = new Transcriber(device: "cpu");
        var expected = File.ReadAllText(Fixture($"{Path.GetFileNameWithoutExtension(name)}.expected.txt"));
        var result = WordAccuracy.Compare(expected, transcriber.TranscribeFile(Fixture(name)));
        Assert.True(result.ErrorRate <= 0.06, string.Join("; ", result.Differences()));
    }
}
