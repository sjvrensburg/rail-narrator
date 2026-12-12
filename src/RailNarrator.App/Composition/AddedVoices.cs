using RailNarrator.Domain;
using RailNarrator.Infrastructure;
using RailNarrator.Speech;

namespace RailNarrator.App.Composition;

/// <summary>
/// Voices the reader adds to Phonon, made in Gradium Studio (ADR-0022): checked, tried in the
/// library, kept in <see cref="AddedVoiceStore"/>, and given to the library by file at start-up
/// (<c>ptts_add_voice</c>, <see cref="PhononProviderSettings.ExtraVoices"/>). Shared by the Settings dialogue and <c>rail-narrator voice</c>,
/// so neither touches Avalonia here.
/// </summary>
public static class AddedVoices
{
    /// <summary>What adding a voice came to: the voice, or why not; and anything the reader should know.</summary>
    public sealed record Outcome(AddedVoice? Voice, string? Problem, IReadOnlyList<string> Notes)
    {
        public bool Added => Voice is not null;
    }

    /// <summary>
    /// The added voices as Phonon's provider is given them at start-up. A list that cannot be read is
    /// a start-up note and no added voices, never a reason for Phonon not to speak.
    /// </summary>
    public static IReadOnlyList<PhononExtraVoice> ForPhonon(AddedVoiceStore store, ICollection<string> notes)
    {
        RemoveRetiredFolder();
        try
        {
            return store.Load().Select(v => ForPhonon(v, store.FileOf(v))).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add($"The voices you added to Phonon could not be read ({ex.Message}); Phonon speaks in its own voices only.");
            return [];
        }
    }

    private static PhononExtraVoice ForPhonon(AddedVoice voice, string file)
        => new(voice.Id, Path.GetFullPath(file), voice.Accent, voice.Gender ?? "", voice.Name);

    /// <summary>
    /// Before Gradium's library took a voice from a file (xn-ptts v0.8.5), it was shown a folder of
    /// links to the model and the added voices, kept in the cache. Nothing reads it now.
    /// </summary>
    private static void RemoveRetiredFolder()
    {
        string retired = Path.Combine(XdgPaths.Cache, "phonon-voices");
        // Deleting a folder of links deletes the links, never what they point at.
        try { if (Directory.Exists(retired)) Directory.Delete(retired, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* another copy has it open; next time */ }
    }

    /// <summary>
    /// Adds <paramref name="file"/> as a voice: refused, with a reason, when it is not a voice file,
    /// was made for another model, or the library cannot list it or speak a sentence in it. Nothing
    /// is copied before all of that has passed.
    /// </summary>
    /// <param name="accent">One of <see cref="AddedVoice.Accents"/>.</param>
    /// <param name="gender">One of <see cref="AddedVoice.Genders"/>, or null.</param>
    public static async Task<Outcome> AddAsync(string file, string name, string accent, string? gender,
        RailNarratorSettings settings, AddedVoiceStore? store = null, CancellationToken ct = default)
    {
        store ??= new AddedVoiceStore();
        var notes = new List<string>();
        Outcome Refused(string why) => new(null, why, notes);

        if (!File.Exists(file)) return Refused($"There is no file at {file}.");
        var (library, model) = ServiceRegistry.PhononPaths(settings);
        if (!PhononTtsProvider.IsInstalled(library, model))
            return Refused("Phonon is not installed, so a voice cannot be added to it. A release of Rail Narrator carries it; " +
                           "otherwise download its model from Models and endpoints ▸ Download Phonon speech model.");

        PhononVoiceFile voice;
        try { voice = await Task.Run(() => PhononVoiceFile.Read(file), ct).ConfigureAwait(false); }
        catch (InvalidDataException ex) { return Refused(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Refused($"The file could not be read: {ex.Message}"); }

        PhononVoiceFile? own = null;
        string ownVoice = Path.Combine(model, "default-voice.safetensors");
        try { if (File.Exists(ownVoice)) own = PhononVoiceFile.Read(ownVoice); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { /* nothing to compare with: the trial decides */ }
        if (PhononVoiceFile.Incompatibility(voice, own) is { } incompatible) return Refused(incompatible);

        string sha = await Task.Run(() => CacheKey.Sha256HexOfFile(file), ct).ConfigureAwait(false);
        string id = AddedVoice.IdFor(sha);
        if (store.CheckName(name, id, PhononModel.Voices.Select(v => v.Name)) is { } badName) return Refused(badName);
        if (!AddedVoice.Accents.Contains(accent)) return Refused($"Unknown accent '{accent}'.");
        if (gender is not null && !AddedVoice.Genders.Contains(gender)) return Refused($"Unknown gender '{gender}'.");

        var candidate = new AddedVoice(id, name.Trim(), accent, gender, sha, voice.Signature, Path.GetFileName(file), DateTime.UtcNow);
        if (await TryAsync(library, model, candidate, file, settings.PhononThreads, ct).ConfigureAwait(false) is { } failed)
            return Refused(failed);
        if (voice.Signature is null)
            notes.Add("The file names no model it was made for; it was added because its shape matches and Phonon spoke a sentence in it.");

        bool known = store.Load().Any(v => v.Id == id);
        var added = store.Add(file, sha, name, accent, gender, voice.Signature);
        if (known) notes.Add("This voice was already added; it now has the name and accent given.");
        return new Outcome(added, null, notes);
    }

    /// <summary>
    /// Opens the library on the model, gives it this one voice by file, and has it speak a sentence
    /// in it; the reason it could not, or null. The handle is the trial's own and is freed before
    /// returning, so the one reading aloud is untouched.
    /// </summary>
    private static async Task<string?> TryAsync(string library, string model, AddedVoice voice, string file, int threads, CancellationToken ct)
    {
        try
        {
            await using var phonon = new PhononTtsProvider(new PhononProviderSettings(
                library, model, Threads: threads, ExtraVoices: [ForPhonon(voice, file)]));
            var caps = await phonon.GetCapabilitiesAsync(ct).ConfigureAwait(false);
            if (!caps.IsAvailable) return $"Phonon could not be opened to try the voice: {caps.Unavailable}";
            if (await phonon.ExtraVoiceProblemAsync(voice.Id, ct).ConfigureAwait(false) is { } refused)
                return $"Phonon did not take the file as a voice: {refused}";
            var listed = await phonon.ListVoicesAsync(ct).ConfigureAwait(false);
            if (!listed.Any(v => v.Id == voice.Id)) return "Phonon did not take the file as a voice.";
            var test = await phonon.SelfTestAsync(voice.Id, ct).ConfigureAwait(false);
            return test.Succeeded ? null : $"Phonon could not speak in this voice: {test.Detail ?? "no reason given"}";
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return $"Phonon could not try the voice: {ex.Message}"; }
    }

    /// <summary>
    /// How to name a voice id to the reader: an added voice by the name they gave it (its id is a
    /// digest), any other as it is.
    /// </summary>
    public static string NameOf(string voiceId, AddedVoiceStore? store = null)
    {
        if (!voiceId.StartsWith(AddedVoice.IdPrefix, StringComparison.Ordinal)) return voiceId;
        try { return (store ?? new AddedVoiceStore()).Load().FirstOrDefault(v => v.Id == voiceId)?.Name ?? voiceId; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return voiceId; }
    }

    /// <summary>A name not yet used for a new voice: "My voice", else "My voice 2" and so on.</summary>
    public static string SuggestName(AddedVoiceStore store)
    {
        var used = store.Load().Select(v => v.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains("My voice")) return "My voice";
        for (int n = 2; ; n++)
            if (!used.Contains($"My voice {n}")) return $"My voice {n}";
    }
}
