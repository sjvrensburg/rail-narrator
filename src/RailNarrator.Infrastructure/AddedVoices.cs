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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* unlisted, so never given to the library */ }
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
