using System.Text;
using System.Text.RegularExpressions;

namespace Oravo.Core;

/// <summary>Token table from vocab.txt, and conversion of token ids back into text.</summary>
public sealed partial class Vocabulary
{
    private readonly string[] _tokens;

    public int Size => _tokens.Length;
    public int BlankId { get; }

    private Vocabulary(string[] tokens, int blankId)
    {
        _tokens = tokens;
        BlankId = blankId;
    }

    /// <summary>Each line is "token id"; the SentencePiece marker U+2581 stands for a space.</summary>
    public static Vocabulary Load(string path)
    {
        var map = new Dictionary<int, string>();
        foreach (var raw in File.ReadLines(path, Encoding.UTF8))
        {
            var line = raw.TrimEnd('\r', '\n');
            if (line.Length == 0) continue;
            var split = line.LastIndexOf(' ');
            var token = line[..split].Replace('▁', ' ');
            map[int.Parse(line[(split + 1)..])] = token;
        }

        var tokens = new string[map.Count];
        foreach (var (id, token) in map) tokens[id] = token;
        var blank = Array.IndexOf(tokens, "<blk>");
        if (blank < 0) throw new InvalidDataException($"No <blk> token in {path}.");
        return new Vocabulary(tokens, blank);
    }

    // Same rule as onnx-asr: drop a leading space and spaces before punctuation, keep
    // single spaces between words.  \A\s | \s\B | (\s)\b
    [GeneratedRegex(@"\A\s|\s\B|(\s)\b")]
    private static partial Regex SpacePattern();

    public string Decode(IEnumerable<int> ids)
    {
        var joined = string.Concat(ids.Select(id => _tokens[id]));
        return SpacePattern().Replace(joined, m => m.Groups[1].Success ? " " : "");
    }
}
