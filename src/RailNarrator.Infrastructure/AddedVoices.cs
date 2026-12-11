using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RailNarrator.Infrastructure;

/// <summary>A Phonon voice the reader added (ADR-0022), as kept in <see cref="AddedVoiceStore"/>.</summary>
/// <param name="Id">
/// <c>added-</c> and the first 16 hex digits of the file's SHA-256: the name Gradium's library knows
/// it by, the voice id in settings and in the audio's cache key. A different file is a different
/// voice, so audio made in one is never replayed as another; renaming keeps its audio.
/// </param>
/// <param name="Name">What the reader called it.</param>
/// <param name="Accent">As <c>voices.tsv</c> writes it: <c>en-gb</c>, <c>en-us</c>, or <c>en</c> for another.</param>
/// <param name="Gender"><c>female</c>, <c>male</c>, or null when the reader did not say.</param>
/// <param name="Sha256">The file's digest, in full.</param>
/// <param name="Signature">The model it names (<see cref="PhononVoiceFile.Signature"/>), or null.</param>
/// <param name="SourceFileName">The file it was added from, without its folder.</param>
/// <param name="Added">When (UTC).</param>
public sealed record AddedVoice(
    string Id, string Name, string Accent, string? Gender, string Sha256, string? Signature, string SourceFileName, DateTime Added)
{
    public const string IdPrefix = "added-";

    public static string IdFor(string sha256) => IdPrefix + sha256[..16].ToLowerInvariant();

    /// <summary>The accents a reader chooses from, as <c>voices.tsv</c> writes them.</summary>
    public static IReadOnlyList<string> Accents { get; } = ["en-gb", "en-us", "en"];

    public static IReadOnlyList<string> Genders { get; } = ["female", "male"];

    /// <summary>For the reader: "British", "American" or "English".</summary>
    public static string AccentName(string accent) => accent switch
    {
        "en-gb" => "British",
        "en-us" => "American",
        _ => "English",
    };
}

/// <summary>
/// The voices the reader added to Phonon (ADR-0022): their files and their list, in
/// <c>$XDG_DATA_HOME/rail-narrator/phonon/added-voices/</c> (<c>%LOCALAPPDATA%</c> on Windows), apart
/// from the model's folder, which a release carries read-only and a download replaces.
/// </summary>
/// <remarks>
/// <c>voices.json</c> is the list; each voice's file is <c>&lt;id&gt;.safetensors</c> beside it. Both
/// are written whole and moved into place. A list that cannot be parsed is set aside, its voices'
/// files kept, and the store starts empty; an entry whose file is gone is not listed.
/// </remarks>
public sealed class AddedVoiceStore
{
    public const int MaxNameLength = 40;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _list;
    private readonly object _gate = new();

    public AddedVoiceStore(string? directory = null)
    {
        Directory = directory ?? DefaultDirectory;
        _list = Path.Combine(Directory, "voices.json");
    }

    public static string DefaultDirectory => Path.Combine(XdgPaths.Data, "phonon", "added-voices");

    public string Directory { get; }

    public string FileOf(AddedVoice voice) => Path.Combine(Directory, voice.Id + ".safetensors");

    /// <summary>The voices added, in the order they were added; never throws for a damaged list.</summary>
    public IReadOnlyList<AddedVoice> Load()
    {
        lock (_gate) return LoadUnlocked().Where(v => File.Exists(FileOf(v))).ToList();
    }

    /// <summary>
    /// Why <paramref name="name"/> cannot name a voice, or null. <paramref name="id"/> is the voice
    /// being named, which may keep its own name; <paramref name="reserved"/> the names already
    /// listed otherwise (Phonon's own voices).
    /// </summary>
    public string? CheckName(string? name, string? id, IEnumerable<string> reserved)
    {
        string trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0) return "Give the voice a name.";
        if (trimmed.Length > MaxNameLength) return $"A name of at most {MaxNameLength} characters.";
        if (trimmed.Any(char.IsControl)) return "A name of letters, digits, spaces and punctuation.";
        if (reserved.FirstOrDefault(r => string.Equals(r, trimmed, StringComparison.OrdinalIgnoreCase)) is { } taken)
            return $"Phonon already has a voice called {taken}.";
        if (Load().FirstOrDefault(v => v.Id != id && string.Equals(v.Name, trimmed, StringComparison.OrdinalIgnoreCase)) is { } other)
            return $"You already added a voice called {other.Name}.";
        return null;
    }

    /// <summary>
    /// Copies <paramref name="source"/> in as a voice and lists it. The same file added again is
    /// the same voice: its entry takes the new name, accent and gender, and its file is kept.
    /// </summary>
    public AddedVoice Add(string source, string sha256, string name, string accent, string? gender, string? signature, DateTime? now = null)
    {
        if (!AddedVoice.Accents.Contains(accent)) throw new ArgumentException($"Unknown accent '{accent}'.", nameof(accent));
        if (gender is not null && !AddedVoice.Genders.Contains(gender)) throw new ArgumentException($"Unknown gender '{gender}'.", nameof(gender));
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            var list = LoadUnlocked();
            string id = AddedVoice.IdFor(sha256);
            var existing = list.FirstOrDefault(v => v.Id == id);
            var voice = new AddedVoice(id, name.Trim(), accent, gender, sha256.ToLowerInvariant(), signature,
                Path.GetFileName(source), existing?.Added ?? now ?? DateTime.UtcNow);
            string file = FileOf(voice);
            if (!File.Exists(file) || new FileInfo(file).Length != new FileInfo(source).Length)
            {
                string temp = file + ".part";
                File.Copy(source, temp, overwrite: true);
                File.Move(temp, file, overwrite: true);
            }
            int at = list.FindIndex(v => v.Id == id);
            if (at >= 0) list[at] = voice; else list.Add(voice);
            Save(list);
            return voice;
        }
    }

    /// <summary>Forgets the voice and deletes its file; false when it was not there.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            var list = LoadUnlocked();
            var voice = list.FirstOrDefault(v => v.Id == id);
            if (voice is null) return false;
            list.Remove(voice);
            Save(list);
            try { File.Delete(FileOf(voice)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unlisted, so unused; the folder is rebuilt without it */ }
            return true;
        }
    }

    private List<AddedVoice> LoadUnlocked()
    {
        if (!File.Exists(_list)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<AddedVoice>>(File.ReadAllText(_list), Json)?
                .Where(v => v is { Id: { Length: > 0 }, Name: { Length: > 0 } } && v.Id.StartsWith(AddedVoice.IdPrefix, StringComparison.Ordinal)
                            && v.Id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                .ToList() ?? [];
        }
        catch (JsonException)
        {
            SetAside();
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];   // unreadable now; never saved over (Save is reached only through a read that worked)
        }
    }

    private void SetAside()
    {
        try
        {
            File.Move(_list, Path.Combine(Directory, $"voices.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}.json"), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Save(List<AddedVoice> list)
    {
        string temp = _list + ".part";
        File.WriteAllText(temp, JsonSerializer.Serialize(list, Json), new UTF8Encoding(false));
        File.Move(temp, _list, overwrite: true);
    }
}

/// <summary>
/// The folder Gradium's library is given when the reader has added voices (ADR-0022): the model's
/// files and voices, and the added ones, as links, with a <c>voices.tsv</c> naming them all.
/// </summary>
/// <remarks>
/// <para>
/// A stopgap: <c>ptts_new</c> takes voices only from the checkpoint folder's <c>voices/</c> and
/// <c>embeddings/</c>, and a release's checkpoint folder is read-only. Asked of Gradium as
/// gradium-ai/xn-ptts#441 (a voice loaded from a file, or a second voices folder); when the C API
/// offers it, this class goes.
/// </para>
/// <para>
/// Links are symbolic where the system allows them, copies where it does not (Windows without
/// Developer Mode: about 65 MB, once). Each folder is named by a digest of everything it is made
/// from (the model folder's files with their sizes and times, the added voices and their names),
/// so a change makes a new folder and a folder another running copy of the application has open is
/// never rebuilt under it; older ones are deleted when they can be. The provider's revision, which
/// keys cached audio, is taken from the model folder itself, not from these links.
/// </para>
/// </remarks>
public static class PhononVoiceFolder
{
    /// <summary>Regenerable: cleared, it is made again at the next start.</summary>
    public static string DefaultRoot => Path.Combine(XdgPaths.Cache, "phonon-voices");

    private const string ReadyMarker = ".ready";

    /// <summary>
    /// The folder to open: <paramref name="modelDirectory"/> itself when nothing is added, else a
    /// folder under <paramref name="root"/> holding the model and every voice.
    /// </summary>
    /// <param name="added">Each voice with the file it is read from.</param>
    /// <param name="link">Makes a link at the first path to the second; a copy when null and the system refuses links.</param>
    public static string Prepare(string modelDirectory, IReadOnlyList<(AddedVoice Voice, string File)> added, string? root = null,
        Action<string, string>? link = null)
    {
        ArgumentNullException.ThrowIfNull(added);
        if (added.Count == 0) return modelDirectory;
        root ??= DefaultRoot;
        modelDirectory = Path.GetFullPath(modelDirectory);
        link ??= LinkOrCopy;

        var model = ModelFiles(modelDirectory);
        string index = VoiceIndex(modelDirectory, added);
        string key = Digest(model, added, index, modelDirectory);
        string target = Path.Combine(root, key);
        if (File.Exists(Path.Combine(target, ReadyMarker))) return target;

        Directory.CreateDirectory(root);
        string building = Path.Combine(root, $"{key}.part-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(building);
            foreach (var (relative, _, _) in model)
            {
                string at = Path.Combine(building, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(at)!);
                link(at, Path.Combine(modelDirectory, relative));
            }
            Directory.CreateDirectory(Path.Combine(building, "voices"));
            foreach (var (voice, file) in added)
                link(Path.Combine(building, "voices", voice.Id + ".safetensors"), Path.GetFullPath(file));
            File.WriteAllText(Path.Combine(building, "voices.tsv"), index, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(building, ReadyMarker), "");
            try { Directory.Move(building, target); }
            catch (IOException) when (File.Exists(Path.Combine(target, ReadyMarker))) { /* another start made it first */ }
        }
        finally
        {
            if (Directory.Exists(building)) TryDelete(building);
        }
        foreach (string other in Directory.EnumerateDirectories(root))
            if (!string.Equals(Path.GetFileName(other), key, StringComparison.Ordinal)) TryDelete(other);
        return target;
    }

    /// <summary>
    /// The model folder's files the library reads, relative to it: the files at its top (its own
    /// <c>voices.tsv</c> aside, which is merged), and the voices in <c>voices/</c> and <c>embeddings/</c>.
    /// </summary>
    private static List<(string Relative, long Length, long Ticks)> ModelFiles(string modelDirectory)
    {
        var files = new List<(string, long, long)>();
        void Add(string path)
        {
            var info = new FileInfo(path);
            files.Add((Path.GetRelativePath(modelDirectory, path), info.Length, info.LastWriteTimeUtc.Ticks));
        }
        foreach (string file in Directory.EnumerateFiles(modelDirectory).Order(StringComparer.Ordinal))
            if (!string.Equals(Path.GetFileName(file), "voices.tsv", StringComparison.Ordinal)) Add(file);
        foreach (string sub in new[] { "voices", "embeddings" })
        {
            string dir = Path.Combine(modelDirectory, sub);
            if (!Directory.Exists(dir)) continue;
            foreach (string file in Directory.EnumerateFiles(dir, "*.safetensors").Order(StringComparer.Ordinal)) Add(file);
        }
        return files;
    }

    /// <summary>The model's <c>voices.tsv</c>, then a line for each added voice with its name in a fourth column.</summary>
    private static string VoiceIndex(string modelDirectory, IReadOnlyList<(AddedVoice Voice, string File)> added)
    {
        var text = new StringBuilder();
        string own = Path.Combine(modelDirectory, "voices.tsv");
        if (File.Exists(own))
            foreach (string line in File.ReadLines(own))
                if (line.Length > 0) text.Append(line).Append('\n');
        foreach (var (voice, _) in added)
            text.Append(voice.Id).Append('\t').Append(voice.Accent).Append('\t').Append(voice.Gender ?? "")
                .Append('\t').Append(Clean(voice.Name)).Append('\n');
        return text.ToString();
    }

    private static string Clean(string name) => new(name.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private static string Digest(List<(string Relative, long Length, long Ticks)> model, IReadOnlyList<(AddedVoice Voice, string File)> added,
        string index, string modelDirectory)
    {
        var text = new StringBuilder(modelDirectory).Append('\n');
        foreach (var (relative, length, ticks) in model) text.Append(relative).Append('|').Append(length).Append('|').Append(ticks).Append('\n');
        foreach (var (voice, file) in added) text.Append(voice.Id).Append('|').Append(Path.GetFullPath(file)).Append('\n');
        text.Append(index);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    /// <summary>A symbolic link; a copy where the system does not allow one.</summary>
    public static void LinkOrCopy(string at, string target)
    {
        try { File.CreateSymbolicLink(at, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            File.Copy(target, at, overwrite: true);
        }
    }

    private static void TryDelete(string directory)
    {
        // Deleting a folder of links deletes the links, never what they point at.
        try { Directory.Delete(directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* in use by another copy, or gone */ }
    }
}
