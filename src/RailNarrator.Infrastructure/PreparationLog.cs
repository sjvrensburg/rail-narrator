namespace RailNarrator.Infrastructure;

/// <summary>
/// Opt-in diagnostics of preparation: with <c>RN_PREP_LOG=1</c> the coordinator's
/// <c>PreparationTrace</c> lines are appended to <c>$XDG_STATE_HOME/rail-narrator/logs/preparation.log</c>
/// with the time, so a pause in the reading can be read back: which passage playback waited for,
/// for how long, and whether its maths or its audio was what was late. Off by default.
/// </summary>
public sealed class PreparationLog(string path)
{
    private readonly object _gate = new();

    /// <summary>The log the environment asks for, or null.</summary>
    public static PreparationLog? FromEnvironment()
        => Environment.GetEnvironmentVariable("RN_PREP_LOG") == "1"
            ? new PreparationLog(System.IO.Path.Combine(XdgPaths.State, "logs", "preparation.log"))
            : null;

    public string Path { get; } = path;

    public void Write(string line)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                File.AppendAllText(Path, $"{DateTime.Now:HH:mm:ss.fff} {line}\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
