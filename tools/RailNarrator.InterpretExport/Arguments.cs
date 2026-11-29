namespace RailNarrator.InterpretExport;

/// <summary>A command line that could not be understood; the message is for the person who typed it.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>
/// A command's arguments: positional ones, options that take a value (which may be given more
/// than once) and flags. An option the command does not know is refused, so a misspelt one is
/// not silently ignored.
/// </summary>
internal sealed class Arguments
{
    private readonly Dictionary<string, List<string>> _values = [];
    private readonly HashSet<string> _flags = [];

    public List<string> Positional { get; } = [];

    public static Arguments Parse(string[] args, IReadOnlyCollection<string> valueOptions, IReadOnlyCollection<string> flags)
    {
        var parsed = new Arguments();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (valueOptions.Contains(a))
            {
                if (i + 1 >= args.Length) throw new UsageException($"{a} needs a value.");
                if (!parsed._values.TryGetValue(a, out var list)) parsed._values[a] = list = [];
                list.Add(args[++i]);
            }
            else if (flags.Contains(a)) parsed._flags.Add(a);
            else if (a.StartsWith("--", StringComparison.Ordinal)) throw new UsageException($"Unknown option {a}.");
            else parsed.Positional.Add(a);
        }
        return parsed;
    }

    /// <summary>An option's value, the last one given; null when it was not given.</summary>
    public string? Value(string name) => _values.TryGetValue(name, out var list) ? list[^1] : null;

    /// <summary>Every value an option was given, in order.</summary>
    public IReadOnlyList<string> Values(string name) => _values.TryGetValue(name, out var list) ? list : [];

    public bool Flag(string name) => _flags.Contains(name);
}
