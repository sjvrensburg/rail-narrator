namespace RailNarrator.Domain;

/// <summary>
/// SHA-256 digests of large files that rarely change (speech models, the aligner's dictionary),
/// remembered by full path, length and modification time so they are not read and hashed again at
/// every launch.
/// </summary>
/// <remarks>
/// <para>
/// A digest is part of a cache key (audio, timings), so a stale one would give a changed model the
/// old model's audio. A file is hashed again whenever its length or modification time differs from
/// what was remembered; a model replaced by a download or an install script gets a new modification
/// time. A file rewritten in place to the same length within the file system's timestamp resolution
/// would not be noticed: nothing in the application writes models that way.
/// </para>
/// <para>
/// The memo is a small text file, one line a file (digest, length, ticks, path, tab-separated),
/// rewritten whole through a temporary file. One that cannot be read or written is ignored: the
/// digest is then computed, as before.
/// </para>
/// </remarks>
public sealed class FileDigests
{
    private readonly string? _memoPath;
    private readonly object _gate = new();
    private Dictionary<string, Entry>? _entries;

    private readonly record struct Entry(long Length, long Ticks, string Digest);

    /// <param name="memoPath">The memo file; null to remember for this process only.</param>
    public FileDigests(string? memoPath) => _memoPath = memoPath;

    /// <summary>What the speech engines and the aligner use. Remembers in memory until <see cref="UseMemo"/>.</summary>
    public static FileDigests Shared { get; private set; } = new(null);

    /// <summary>Remembers digests across launches in <paramref name="memoPath"/>. Called once at start-up.</summary>
    public static void UseMemo(string memoPath) => Shared = new FileDigests(memoPath);

    /// <summary>The file's SHA-256, lowercase hex: remembered if the file is unchanged, else computed and remembered.</summary>
    public string Sha256Hex(string path)
    {
        string full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists) throw new FileNotFoundException("No file to hash.", full);
        long length = info.Length, ticks = info.LastWriteTimeUtc.Ticks;
        lock (_gate)
        {
            _entries ??= Read();
            if (_entries.TryGetValue(full, out var known) && known.Length == length && known.Ticks == ticks)
                return known.Digest;
        }
        string digest = CacheKey.Sha256HexOfFile(full);
        lock (_gate)
        {
            _entries![full] = new Entry(length, ticks, digest);
            Write(_entries);
        }
        return digest;
    }

    private Dictionary<string, Entry> Read()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (_memoPath is null) return entries;
        try
        {
            if (!File.Exists(_memoPath)) return entries;
            foreach (string line in File.ReadLines(_memoPath))
            {
                string[] parts = line.Split('\t', 4);
                if (parts.Length == 4 && parts[0].Length == 64
                    && long.TryParse(parts[1], out long length) && long.TryParse(parts[2], out long ticks))
                    entries[parts[3]] = new Entry(length, ticks, parts[0]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { entries.Clear(); }
        return entries;
    }

    private void Write(Dictionary<string, Entry> entries)
    {
        if (_memoPath is null) return;
        try
        {
            // Files that are gone are forgotten, so the memo does not grow with every model tried.
            foreach (string gone in entries.Keys.Where(p => !File.Exists(p)).ToList()) entries.Remove(gone);
            if (Path.GetDirectoryName(_memoPath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            string temp = _memoPath + ".tmp";
            File.WriteAllLines(temp, entries.Where(e => !e.Key.Contains('\n') && !e.Key.Contains('\r')).Select(e => $"{e.Value.Digest}\t{e.Value.Length}\t{e.Value.Ticks}\t{e.Key}"));
            File.Move(temp, _memoPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* remembered for this process only */ }
    }
}
