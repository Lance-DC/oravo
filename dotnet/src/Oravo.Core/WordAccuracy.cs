using System.Globalization;
using System.Text;

namespace Oravo.Core;

/// <summary>
/// Compares a transcript with what was actually said, word by word. Capitals and punctuation are
/// ignored and hyphenated words count as separate words. Numbers are compared as written, so "two"
/// against "2" counts as a difference.
/// </summary>
public static class WordAccuracy
{
    public enum Kind { Same, Changed, Missed, Added }

    /// <summary>One aligned step: a word of the reference, of the transcript, or both.</summary>
    public readonly record struct Step(Kind Kind, string? Said, string? Heard);

    public sealed record Result(IReadOnlyList<Step> Steps)
    {
        public int Count(Kind kind) => Steps.Count(s => s.Kind == kind);

        /// <summary>Words in the reference.</summary>
        public int ReferenceWords => Steps.Count(s => s.Said is not null);

        public int Errors => Steps.Count(s => s.Kind != Kind.Same);

        /// <summary>Errors divided by reference words (the word error rate; can exceed 1).</summary>
        public double ErrorRate => ReferenceWords == 0 ? 0 : (double)Errors / ReferenceWords;

        /// <summary>Each run of differences with a few words of context before it.</summary>
        public IEnumerable<string> Differences(int context = 3)
        {
            for (var i = 0; i < Steps.Count; i++)
            {
                if (Steps[i].Kind == Kind.Same) continue;
                var end = i;
                while (end < Steps.Count && Steps[end].Kind != Kind.Same) end++;
                var said = string.Join(' ', Steps.Skip(i).Take(end - i).Select(s => s.Said).OfType<string>());
                var heard = string.Join(' ', Steps.Skip(i).Take(end - i).Select(s => s.Heard).OfType<string>());
                var before = string.Join(' ', Steps.Take(i).Select(s => s.Said).OfType<string>().TakeLast(context));
                yield return (before.Length > 0 ? $"...{before} " : "") +
                             $"[said: {(said.Length > 0 ? said : "(nothing)")} | got: {(heard.Length > 0 ? heard : "(nothing)")}]";
                i = end - 1;
            }
        }
    }

    /// <summary>Split text into comparable words.</summary>
    public static IReadOnlyList<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        foreach (var raw in text.Normalize(NormalizationForm.FormC))
        {
            var c = raw is '’' or '‘' ? '\'' : raw; // curly and straight apostrophes match
            var category = char.GetUnicodeCategory(c);
            if (char.IsLetterOrDigit(c) || category is UnicodeCategory.NonSpacingMark or UnicodeCategory.Surrogate
                || (c == '\'' && word.Length > 0))
                word.Append(c);
            else
                End();
        }

        End();
        return words;

        void End()
        {
            var text = word.ToString().TrimEnd('\'');
            if (text.Length > 0) words.Add(text);
            word.Clear();
        }
    }

    /// <summary>Align the transcript with the reference using the fewest word changes.</summary>
    public static Result Compare(string reference, string transcript)
    {
        var said = Words(reference);
        var heard = Words(transcript);
        if ((long)said.Count * heard.Count > 50_000_000)
            throw new InvalidDataException("The texts are too long to compare; use shorter recordings.");

        // cost[i, j] turns the first i said words into the first j heard words. Every difference costs
        // "error"; a changed word costs one more, so that among alignments with equally few
        // differences, the one that keeps the most words matched wins.
        var error = said.Count + heard.Count + 1;
        var change = error + 1;
        int Diagonal(int i, int j) => Same(said[i - 1], heard[j - 1]) ? 0 : change;

        var cost = new int[said.Count + 1, heard.Count + 1];
        for (var i = 0; i <= said.Count; i++) cost[i, 0] = i * error;
        for (var j = 0; j <= heard.Count; j++) cost[0, j] = j * error;
        for (var i = 1; i <= said.Count; i++)
        for (var j = 1; j <= heard.Count; j++)
            cost[i, j] = Math.Min(cost[i - 1, j - 1] + Diagonal(i, j), Math.Min(cost[i - 1, j], cost[i, j - 1]) + error);

        var steps = new List<Step>();
        for (int i = said.Count, j = heard.Count; i > 0 || j > 0;)
        {
            if (i > 0 && j > 0 && cost[i, j] == cost[i - 1, j - 1] + Diagonal(i, j))
            {
                var kind = Same(said[i - 1], heard[j - 1]) ? Kind.Same : Kind.Changed;
                steps.Add(new Step(kind, said[--i], heard[--j]));
            }
            else if (i > 0 && cost[i, j] == cost[i - 1, j] + error)
            {
                steps.Add(new Step(Kind.Missed, said[--i], null));
            }
            else
            {
                steps.Add(new Step(Kind.Added, null, heard[--j]));
            }
        }

        steps.Reverse();
        return new Result(steps);
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
