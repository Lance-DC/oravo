namespace Oravo.Core;

/// <summary>Parsed command line: a command, its positional arguments and the shared run options.</summary>
public sealed record CommandLine(
    string Command, IReadOnlyList<string> Positional, string? Device, string? Precision, bool Init, bool Help,
    string? Gpu = null)
{
    public static readonly string[] Commands = ["tray", "run", "download", "devices", "config", "transcribe", "compare"];

    /// <summary>Parse arguments. With no command, "tray" is the default.</summary>
    public static CommandLine Parse(string[] args)
    {
        var command = "tray";
        var rest = args;
        if (args.Length > 0 && !args[0].StartsWith('-'))
        {
            command = args[0];
            rest = args[1..];
            if (!Commands.Contains(command))
                throw new ArgumentException(
                    $"Unknown command '{command}'. Choose one of: {string.Join(", ", Commands)}.");
        }

        string? device = null, precision = null, gpu = null;
        bool init = false, help = false;
        var positional = new List<string>();
        for (var i = 0; i < rest.Length; i++)
        {
            switch (rest[i])
            {
                case "-h" or "--help":
                    help = true;
                    break;
                case "--device":
                    device = Value(rest, ref i, "--device");
                    if (device is not ("auto" or "gpu" or "cpu"))
                        throw new ArgumentException("--device must be auto, gpu or cpu.");
                    break;
                case "--precision":
                    precision = Value(rest, ref i, "--precision");
                    if (precision is not ("int8" or "fp32"))
                        throw new ArgumentException("--precision must be int8 or fp32.");
                    break;
                case "--gpu":
                    gpu = Value(rest, ref i, "--gpu");
                    break;
                case "--init" when command == "config":
                    init = true;
                    break;
                case var other when other.StartsWith('-'):
                    throw new ArgumentException($"Unrecognized argument: {other}");
                default:
                    positional.Add(rest[i]);
                    break;
            }
        }

        if (help) return new CommandLine(command, positional, device, precision, init, true, gpu);
        if (command == "transcribe" && positional.Count != 1)
            throw new ArgumentException("transcribe needs exactly one audio file.");
        if (command == "compare" && positional.Count != 2)
            throw new ArgumentException("compare needs an audio file and a text file of what was said.");
        if (command is not ("transcribe" or "compare") && positional.Count > 0)
            throw new ArgumentException($"Unexpected argument: {positional[0]}");
        return new CommandLine(command, positional, device, precision, init, false, gpu);
    }

    private static string Value(string[] args, ref int i, string name)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"{name} needs a value.");
        return args[++i];
    }
}
