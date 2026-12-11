using RailNarrator.Infrastructure;

namespace RailNarrator.App.Composition;

/// <summary>
/// <c>rail-narrator voice</c>: the voices added to Phonon (ADR-0022), without the window. The same
/// checks and store as Settings ▸ Speech ▸ Voices you added.
/// </summary>
/// <remarks>
/// <code>
/// rail-narrator voice list
/// rail-narrator voice add <voice.safetensors> [--name NAME] [--accent british|american|other] [--gender female|male]
/// rail-narrator voice remove <name or id>
/// </code>
/// Runs before Avalonia starts, as <see cref="HeadlessNarration"/> does.
/// </remarks>
public static class HeadlessVoices
{
    public static string Usage =>
        $"       {HeadlessNarration.CommandName} voice list\n" +
        $"       {HeadlessNarration.CommandName} voice add <voice.safetensors> [--name NAME] [--accent british|american|other] [--gender female|male]\n" +
        $"       {HeadlessNarration.CommandName} voice remove <name or id>\n" +
        "voice:   adds a voice made in Gradium Studio to Phonon, lists or removes the voices added; Rail Narrator\n" +
        "         lists a voice added or removed when it next starts.";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter errors, CancellationToken ct = default)
    {
        var store = new AddedVoiceStore();
        string action = args.Length > 1 ? args[1] : "";
        switch (action)
        {
            case "list" when args.Length == 2:
            {
                var voices = store.Load();
                if (voices.Count == 0) { output.WriteLine("No voices added. Phonon speaks in its own 25."); return 0; }
                foreach (var v in voices)
                    output.WriteLine($"{v.Id}  {v.Name} ({AddedVoice.AccentName(v.Accent)}{(v.Gender is null ? "" : ", " + v.Gender)}), from {v.SourceFileName}");
                return 0;
            }
            case "add" when args.Length >= 3:
            {
                string file = Path.GetFullPath(args[2]);
                string? name = null, accent = "en", gender = null;
                for (int i = 3; i < args.Length; i++)
                {
                    string? value = i + 1 < args.Length ? args[i + 1] : null;
                    switch (args[i])
                    {
                        case "--name" when value is not null: name = value; i++; break;
                        case "--accent" when value is not null:
                            accent = value.ToLowerInvariant() switch { "british" or "en-gb" => "en-gb", "american" or "en-us" => "en-us", "other" or "en" => "en", _ => "" };
                            if (accent.Length == 0) { errors.WriteLine($"--accent is british, american or other, not {value}."); return 2; }
                            i++;
                            break;
                        case "--gender" when value is not null:
                            gender = value.ToLowerInvariant() switch { "female" => "female", "male" => "male", _ => "" };
                            if (gender.Length == 0) { errors.WriteLine($"--gender is female or male, not {value}."); return 2; }
                            i++;
                            break;
                        default:
                            errors.WriteLine($"Unknown or incomplete option {args[i]}.\n" + Usage);
                            return 2;
                    }
                }
                var settings = new SettingsStore().Load();
                output.WriteLine($"Checking {Path.GetFileName(file)} and trying it in Phonon…");
                var outcome = await AddedVoices.AddAsync(file, name ?? AddedVoices.SuggestName(store), accent, gender, settings, store, ct).ConfigureAwait(false);
                foreach (string note in outcome.Notes) output.WriteLine("note: " + note);
                if (outcome.Voice is not { } voice) { errors.WriteLine(outcome.Problem); return 1; }
                output.WriteLine($"Added {voice.Name} as {voice.Id}. Rail Narrator lists it when it next starts; '{HeadlessNarration.CommandName} narrate --voice {voice.Id}' speaks in it.");
                return 0;
            }
            case "remove" when args.Length == 3:
            {
                string which = args[2];
                var voice = store.Load().FirstOrDefault(v => v.Id == which)
                            ?? store.Load().FirstOrDefault(v => string.Equals(v.Name, which, StringComparison.OrdinalIgnoreCase));
                if (voice is null) { errors.WriteLine($"No added voice is called {which}. '{HeadlessNarration.CommandName} voice list' lists them."); return 1; }
                store.Remove(voice.Id);
                var settings = new SettingsStore();
                if (settings.Load().PhononVoiceId == voice.Id) settings.Update(s => s with { PhononVoiceId = null });
                output.WriteLine($"Removed {voice.Name}.");
                return 0;
            }
            default:
                errors.WriteLine("usage:\n" + Usage);
                return 2;
        }
    }
}
