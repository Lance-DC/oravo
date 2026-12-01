using System.Diagnostics;
using System.Globalization;
using System.Text;
using Oravo.Core;

namespace Oravo.Cli;

/// <summary>
/// "compare": transcribe one recording with each model precision and measure it against a text file of
/// what was said.
/// </summary>
internal static class CompareCommand
{
    public static int Run(CommandLine cmd)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var audioPath = cmd.Positional[0];
        var referencePath = cmd.Positional[1];
        var cfg = Program.LoadConfig(cmd);
        // The CPU unless asked otherwise, so that only the precision differs between the two.
        if (cmd.Device is null) cfg.Device = "cpu";

        var reference = File.ReadAllText(referencePath);
        var words = WordAccuracy.Words(reference).Count;
        if (words == 0) throw new InvalidDataException($"{referencePath} contains no words.");
        var samples = AudioFile.Read(audioPath);
        var seconds = (double)samples.Length / WavReader.ModelSampleRate;
        Print($"Reference: {words} words. Audio: {seconds:F1} s.");
        if (seconds > 150)
            Console.WriteLine("Note: a long recording needs much more memory; keep recordings to about two minutes.");

        var directory = cfg.ModelDir ?? ModelFiles.DefaultModelDir(cfg.Model);
        string?[] precisions = cmd.Precision is null ? ["int8", null] : [cfg.Quantization];
        var compared = 0;
        foreach (var quantization in precisions)
        {
            var name = quantization ?? "fp32";
            Console.WriteLine();
            if (ModelFiles.MissingFiles(directory, quantization, cfg.Model).Count > 0)
            {
                Console.WriteLine($"{name}: not downloaded, skipped (get it with: download --precision {name})");
                continue;
            }

            cfg.Quantization = quantization;
            using var transcriber = Program.MakeTranscriber(cfg);
            transcriber.Load();
            var timer = Stopwatch.StartNew();
            var transcript = transcriber.Transcribe(samples);
            var taken = timer.Elapsed.TotalSeconds;
            var result = WordAccuracy.Compare(reference, transcript);
            compared++;

            var device = transcriber.Adapter is { } adapter ? $"GPU {adapter.Name}" : "CPU";
            Print($"{name} on the {device}: transcribed in {taken:F2} s");
            var kinds = $"{result.Count(WordAccuracy.Kind.Changed)} changed, " +
                        $"{result.Count(WordAccuracy.Kind.Missed)} missed, {result.Count(WordAccuracy.Kind.Added)} added";
            Print($"  word error rate {result.ErrorRate * 100:F1}% ({result.Errors} errors in {result.ReferenceWords} words: {kinds})");
            foreach (var difference in result.Differences()) Console.WriteLine($"    {difference}");
            Console.WriteLine("  transcript:");
            Console.WriteLine($"  {transcript}");
        }

        if (compared == 0) throw new InvalidOperationException("Nothing was compared: the model to compare is not downloaded.");
        Console.WriteLine();
        Console.WriteLine("Capitals and punctuation are ignored. Numbers count as written, so \"two\" and \"2\" differ.");
        return 0;
    }

    private static void Print(FormattableString line) => Console.WriteLine(line.ToString(CultureInfo.InvariantCulture));
}
