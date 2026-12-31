using RailNarrator.Domain;

namespace RailNarrator.Infrastructure;

/// <summary>What is installed and configured, as the set-up window and the start-up check see it.</summary>
/// <param name="PhononRuntime">Phonon's library is where the application looks for it (a release carries it).</param>
/// <param name="PhononModel">Phonon's model and voices are installed.</param>
/// <param name="OtherVoice">An engine the reader set up by hand (a ZONOS3 speaker, or a speech server with OpenAI's speech route).</param>
/// <param name="LayoutModel">A layout model the settings would use is installed.</param>
/// <param name="FormulaModel">Both files of the formula model are installed.</param>
/// <param name="MathsModel">A language model is chosen for maths.</param>
public sealed record SetupState(
    bool PhononRuntime, bool PhononModel,
    bool OtherVoice, bool LayoutModel, bool FormulaModel, bool MathsModel)
{
    public bool PhononUsable => PhononRuntime && PhononModel;

    /// <summary>Something can speak. Without it the application opens and reads nothing aloud.</summary>
    public bool HasVoice => PhononUsable || OtherVoice;
}

/// <summary>The voice chosen in the set-up window.</summary>
public enum SetupVoice { None, Phonon }

/// <summary>What the reader chose to download in the set-up window.</summary>
public sealed record SetupChoices(SetupVoice Voice, bool LayoutModel, bool FormulaModel);

/// <summary>One line of what will be downloaded: what it is, how big, under which licence, from where.</summary>
/// <param name="Phonon">The Phonon model these files are; they go to a folder of its own through <see cref="PhononSpeechModel.InstallAsync"/>.</param>
public sealed record SetupDownload(string Name, long Bytes, string Licence, string Host, IReadOnlyList<ModelAsset> Assets, PhononSpeechModel? Phonon = null)
{
    public string HumanSize => $"{Bytes / 1_000_000.0:F0} MB";
}

/// <summary>Progress over a whole set-up: which download, and bytes of all of them.</summary>
public sealed record SetupProgress(string Name, int Index, int Count, long BytesDone, long BytesTotal, string Phase);

/// <summary>
/// The decisions behind the set-up window: whether to offer it, what a choice downloads and
/// which settings it changes. The window itself (App) only shows these and asks.
/// </summary>
/// <remarks>
/// Models are never fetched implicitly. Nothing here downloads until <see cref="InstallAsync"/> is
/// called with the list the reader was shown, sizes, licences and hosts included.
/// </remarks>
public static class FirstRunSetup
{
    /// <summary>Set to 1 to start without the set-up window whatever is installed (tests that drive the window).</summary>
    public const string SkipVariable = "RN_SKIP_SETUP";

    /// <summary>Reads what is installed. Only files' presence: the downloads verify their digests.</summary>
    /// <param name="phononLibrary">Where the application looks for Phonon's library.</param>
    /// <param name="phononModelDirectory">Where it looks for Phonon's model.</param>
    public static SetupState Read(RailNarratorSettings settings, string phononLibrary, string phononModelDirectory,
        string? modelsDirectory = null, IReadOnlyList<string>? layoutDirectories = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string models = modelsDirectory ?? XdgPaths.Models;
        return new SetupState(
            PhononRuntime: File.Exists(phononLibrary),
            PhononModel: PhononModel.IsInstalled(phononModelDirectory),
            OtherVoice: settings.ZonosSpeakerId is { Length: > 0 } || settings.HasOpenAiSpeech(),
            LayoutModel: LayoutModelResolver.Resolve(settings.LayoutAnalyzer, settings.LayoutModelPath,
                layoutDirectories ?? [models, XdgPaths.RailReader2Models, LayoutModelResolver.BundledDirectory]) is not null,
            FormulaModel: File.Exists(settings.FormulaModelPath ?? Path.Combine(models, ModelManifest.FormulaModel.FileName))
                && File.Exists(settings.FormulaModelConfigPath ?? Path.Combine(models, ModelManifest.FormulaModelConfig.FileName)),
            MathsModel: HasMathsModel(settings));
    }

    /// <summary>
    /// A language model is chosen: Claude or OpenAI (choosing one is the configuration), or another
    /// server with an address and a model.
    /// </summary>
    public static bool HasMathsModel(RailNarratorSettings settings)
        => settings.MathLlmProvider switch
        {
            LlmProvider.Anthropic or LlmProvider.OpenAi => true,
            LlmProvider.None => false,
            _ => !string.IsNullOrWhiteSpace(settings.MathLlmBaseUrl) && !string.IsNullOrWhiteSpace(settings.MathLlmModel),
        };

    /// <summary>
    /// Offered at start while nothing can speak, until the reader installs a voice or says not to
    /// be asked again. A reader with a voice is never interrupted, whatever else is missing.
    /// </summary>
    public static bool ShouldOffer(RailNarratorSettings settings, SetupState state, string? skipVariable = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(state);
        if (skipVariable is "1" or "true") return false;
        return !settings.SkipSetup && !state.HasVoice;
    }

    /// <summary>The choices the window opens with: the recommended ones among what is missing.</summary>
    public static SetupChoices Recommended(SetupState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        // Without Phonon's runtime (a build from the source code that has not made it) there is no voice to download.
        var voice = !state.HasVoice && state.PhononRuntime ? SetupVoice.Phonon : SetupVoice.None;
        return new SetupChoices(voice, LayoutModel: !state.LayoutModel, FormulaModel: false);
    }

    /// <summary>What the choices would fetch, leaving out what is already installed. Empty when nothing is needed.</summary>
    public static IReadOnlyList<SetupDownload> Downloads(SetupChoices choices, SetupState state)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(state);
        var list = new List<SetupDownload>();
        if (choices.Voice == SetupVoice.Phonon && state.PhononRuntime && !state.PhononModel)
            list.Add(Phonon(PhononModel.Carried, "Phonon speech model and 25 voices"));
        if (choices.LayoutModel && !state.LayoutModel) list.Add(One("Layout model (PP-DocLayoutV4)", ModelManifest.Layout));
        if (choices.FormulaModel && !state.FormulaModel)
        {
            // The vocabulary first: the model is not usable without it, and it is the small one.
            ModelAsset[] files = [ModelManifest.FormulaModelConfig, ModelManifest.FormulaModel];
            list.Add(new SetupDownload("Formula model (PP-FormulaNet_plus-M)", files.Sum(f => f.Bytes),
                ModelManifest.FormulaModel.Licence, Host(ModelManifest.FormulaModel), files));
        }
        return list;

        static SetupDownload One(string name, ModelAsset asset) => new(name, asset.Bytes, asset.Licence, Host(asset), [asset]);
    }

    /// <summary>A Phonon model with its voices, as one download.</summary>
    public static SetupDownload Phonon(PhononSpeechModel model, string name)
        => new(name, model.TotalBytes, model.Licence, Host(model.Assets[0]), model.Assets, model);

    private static string Host(ModelAsset asset)
        => Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) ? uri.Host : asset.Url;

    /// <summary>
    /// The settings a choice of voice changes: the engine chosen is the one used, whatever the
    /// settings named before. Nothing else is touched, and no voice chosen changes nothing.
    /// </summary>
    /// <param name="phononId">The speech provider's id, which the Speech project owns.</param>
    public static RailNarratorSettings Apply(RailNarratorSettings settings, SetupChoices choices, string phononId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(choices);
        return choices.Voice switch
        {
            SetupVoice.Phonon => settings with { SpeechProviderId = phononId },
            _ => settings,
        };
    }

    /// <summary>
    /// Downloads and verifies what the reader was shown, in order. A file already there and
    /// verified is kept, so a set-up stopped half way goes on from where it was.
    /// </summary>
    /// <param name="models">Where the application's own models go.</param>
    /// <param name="phononDirectory">Where Phonon's model goes.</param>
    public static async Task InstallAsync(IReadOnlyList<SetupDownload> downloads, ModelDownloader models, string phononDirectory,
        IProgress<SetupProgress>? progress = null, CancellationToken ct = default, HttpClient? http = null)
    {
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(models);
        long total = downloads.Sum(d => d.Bytes);
        long before = 0;
        for (int i = 0; i < downloads.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var download = downloads[i];
            int index = i;
            long start = before;
            if (download.Phonon is { } phonon)
            {
                // Its files are reported one at a time: the bytes of those already done are added up here.
                long[] sizes = [.. download.Assets.Select(a => a.Bytes)];
                await phonon.InstallAsync(phononDirectory, http,
                    new SynchronousProgress<(int Done, int Total, DownloadProgress File)>(p =>
                        progress?.Report(new SetupProgress(download.Name, index, downloads.Count,
                            start + sizes.Take(p.Done).Sum() + Math.Min(p.File.BytesReceived, sizes[Math.Min(p.Done, sizes.Length - 1)]),
                            total, p.File.Phase))), ct).ConfigureAwait(false);
            }
            else
            {
                long doneInThis = 0;
                foreach (var asset in download.Assets)
                {
                    long fileStart = start + doneInThis;
                    await models.DownloadAsync(asset, new SynchronousProgress<DownloadProgress>(p =>
                        progress?.Report(new SetupProgress(download.Name, index, downloads.Count,
                            fileStart + Math.Min(p.BytesReceived, asset.Bytes), total, p.Phase))), ct).ConfigureAwait(false);
                    doneInThis += asset.Bytes;
                }
            }
            before += download.Bytes;
            progress?.Report(new SetupProgress(download.Name, index, downloads.Count, before, total, "complete"));
        }
    }
}

/// <summary>Reports on the calling thread, in order: the bytes of several files must not go backwards.</summary>
internal sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
