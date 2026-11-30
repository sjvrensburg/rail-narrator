using System.Collections.ObjectModel;
using RailNarrator.Inference;
using RailNarrator.Infrastructure;
using RailNarrator.Speech;

namespace RailNarrator.App.ViewModels;

/// <summary>
/// The set-up window: a voice, the layout model and what reads maths, chosen in three steps and
/// downloaded in a fourth. Shown at start while nothing can speak, before the engines are built
/// (so what it installs is used at once), and from Help at any time (then a restart applies it).
/// </summary>
/// <remarks>
/// Nothing is fetched and no setting is written until the last step's button: the reader sees
/// every download's size, licence and source first (models are never fetched implicitly). What a
/// choice downloads and changes is decided in <see cref="FirstRunSetup"/>, which is tested; this
/// class only shows it.
/// </remarks>
public sealed class SetupViewModel : ViewModelBase
{
    private const int LastStep = 3;

    private readonly Action<Func<RailNarratorSettings, RailNarratorSettings>> _persist;
    private readonly RailNarratorSettings _initial;
    private readonly string _phononLibrary;
    private readonly string _phononModelDirectory;
    private readonly SetupState _opened;
    private SetupState _state;
    private RailNarratorSettings _mathsDraft;
    private SetupVoice _voice;
    private bool _kokoroWordTiming, _layoutModel, _formulaModel, _wantsMathsModel, _dontShowAgain;
    private int _step;
    private bool _downloading, _failed;
    private double _progress;
    private string _progressText = "";
    private string? _error;
    private CancellationTokenSource? _download;

    /// <param name="atStart">Shown before the main window: what is installed is used as soon as this closes.</param>
    /// <param name="persist">Reads, changes and writes the settings file; throws if it cannot.</param>
    /// <param name="settingsProblem">Why the settings file could not be read, if it could not.</param>
    public SetupViewModel(RailNarratorSettings settings, bool atStart,
        Action<Func<RailNarratorSettings, RailNarratorSettings>> persist, string? settingsProblem = null)
    {
        _initial = settings;
        _persist = persist;
        AtStart = atStart;
        (_phononLibrary, _phononModelDirectory) = Composition.ServiceRegistry.PhononPaths(settings);
        _state = _opened = ReadState();
        var recommended = FirstRunSetup.Recommended(_state);
        _voice = recommended.Voice;
        _kokoroWordTiming = recommended.KokoroWordTiming;
        _layoutModel = recommended.LayoutModel;
        _formulaModel = recommended.FormulaModel;
        _error = settingsProblem;

        // A hosted model is the default (Claude; decided 30 November 2026), so the choice opens on
        // using one unless the reader chose none; choosing to use one after none starts at Claude.
        _wantsMathsModel = FirstRunSetup.HasMathsModel(settings) || settings.MathLlmProvider != LlmProvider.None;
        // An OpenAI-compatible server with neither address nor model (a file from before the choice,
        // with nothing set up) is no choice made either.
        bool unchosen = settings.MathLlmProvider == LlmProvider.None
                        || (settings.MathLlmProvider == LlmProvider.OpenAiCompatible
                            && string.IsNullOrWhiteSpace(settings.MathLlmBaseUrl) && string.IsNullOrWhiteSpace(settings.MathLlmModel));
        _mathsDraft = unchosen ? settings with { MathLlmProvider = LlmProvider.Anthropic } : settings;
        MathEndpoint = new EndpointSettingsViewModel(_mathsDraft.MathLlmProvider, settings.MathLlmBaseUrl, settings.MathLlmModel,
            settings.MathLlmApiKeyEnvVar, settings.MathLlmApiKey, update => _mathsDraft = update(_mathsDraft),
            (s, v) => s with { MathLlmProvider = v }, (s, v) => s with { MathLlmBaseUrl = v }, (s, v) => s with { MathLlmModel = v },
            (s, v) => s with { MathLlmApiKeyEnvVar = v }, (s, v) => s with { MathLlmApiKey = v }, offerNone: false);

        Next = new RelayCommand(() => Step++, () => Step < LastStep && !Downloading);
        Back = new RelayCommand(() => Step--, () => Step > 0 && !Downloading);
        Skip = new RelayCommand(SkipSetup, () => !Downloading);
        Finish = new RelayCommand(FinishAsync, () => !Downloading);
        ContinueWithout = new RelayCommand(() => Complete(), () => !Downloading);
        CancelDownload = new RelayCommand(() => _download?.Cancel(), () => Downloading);
        RefreshDownloads();
    }

    /// <summary>The window is done: true when something was installed or a setting changed.</summary>
    public event Action<bool>? Done;

    public bool AtStart { get; }

    public EndpointSettingsViewModel MathEndpoint { get; }

    public RelayCommand Next { get; }
    public RelayCommand Back { get; }
    public RelayCommand Skip { get; }
    public RelayCommand Finish { get; }
    public RelayCommand ContinueWithout { get; }
    public RelayCommand CancelDownload { get; }

    // ---- steps -----------------------------------------------------------------------------

    public int Step
    {
        get => _step;
        private set
        {
            if (!Set(ref _step, Math.Clamp(value, 0, LastStep))) return;
            if (_step == LastStep) RefreshDownloads();
            OnPropertyChanged(nameof(StepLabel));
            OnPropertyChanged(nameof(IsVoiceStep));
            OnPropertyChanged(nameof(IsLayoutStep));
            OnPropertyChanged(nameof(IsMathsStep));
            OnPropertyChanged(nameof(IsDownloadStep));
            OnPropertyChanged(nameof(IsNotDownloadStep));
            RefreshCommands();
        }
    }

    private static readonly string[] StepNames = ["A voice", "Reading the page", "Maths", "Download"];

    public string StepLabel => $"Step {_step + 1} of {LastStep + 1} · {StepNames[_step]}";

    public bool IsVoiceStep => _step == 0;
    public bool IsLayoutStep => _step == 1;
    public bool IsMathsStep => _step == 2;
    public bool IsDownloadStep => _step == LastStep;
    public bool IsNotDownloadStep => _step != LastStep;

    // ---- a voice ---------------------------------------------------------------------------

    public bool PhononAvailable => _state.PhononRuntime;
    public bool PhononUnavailable => !_state.PhononRuntime;

    public bool IsPhonon { get => _voice == SetupVoice.Phonon; set { if (value) Voice = SetupVoice.Phonon; } }
    public bool IsKokoro { get => _voice == SetupVoice.Kokoro; set { if (value) Voice = SetupVoice.Kokoro; } }
    public bool IsNoVoice { get => _voice == SetupVoice.None; set { if (value) Voice = SetupVoice.None; } }

    private SetupVoice Voice
    {
        set
        {
            if (_voice == value) return;
            _voice = value;
            OnPropertyChanged(nameof(IsPhonon));
            OnPropertyChanged(nameof(IsKokoro));
            OnPropertyChanged(nameof(IsNoVoice));
        }
    }

    public string PhononTitle => "Phonon (recommended) · " + Installed(_state.PhononUsable, $"{PhononModel.TotalBytes / 1_000_000.0:F0} MB");

    public string KokoroTitle => "Kokoro · " + Installed(_state.KokoroModel, ModelManifest.KokoroFp16.HumanSize);

    public string KokoroWordTimingText => _state.KokoroTimedModel
        ? "Highlight each word as it is spoken (installed)"
        : $"Highlight each word as it is spoken ({ModelManifest.KokoroTimed.HumanSize} more)";

    public bool KokoroWordTiming { get => _kokoroWordTiming; set => Set(ref _kokoroWordTiming, value); }

    public string NoVoiceTitle => _state.HasVoice ? "Keep the voice in use" : "No voice for now";

    public string NoVoiceText => _state.HasVoice
        ? "Nothing about speech is changed."
        : "Documents open and can be browsed, and a narration saved with a document plays. Nothing else is read aloud. " +
          "A voice can be downloaded later from the Models and endpoints menu.";

    private static string Installed(bool installed, string size) => installed ? "installed" : size;

    // ---- the layout model ------------------------------------------------------------------

    public bool LayoutInstalled => _state.LayoutModel;
    public bool LayoutNotInstalled => !_state.LayoutModel;

    public bool LayoutModel { get => _layoutModel; set => Set(ref _layoutModel, value); }

    public string LayoutChoiceText => $"Download the layout model (Docling Heron, {ModelManifest.LayoutHeronInt8.HumanSize}): recommended";

    // ---- maths -----------------------------------------------------------------------------

    public bool FormulaInstalled => _state.FormulaModel;
    public bool FormulaNotInstalled => !_state.FormulaModel;

    public bool FormulaModel { get => _formulaModel; set => Set(ref _formulaModel, value); }

    public string FormulaChoiceText
        => $"Download the formula model ({(ModelManifest.FormulaModel.Bytes + ModelManifest.FormulaModelConfig.Bytes) / 1_000_000.0:F0} MB)";

    public bool WantsMathsModel
    {
        get => _wantsMathsModel;
        set { if (Set(ref _wantsMathsModel, value)) OnPropertyChanged(nameof(NoMathsModel)); }
    }

    public bool NoMathsModel { get => !_wantsMathsModel; set { if (value) WantsMathsModel = false; } }

    public string NoMathsModelText => "No language model";

    public string WantsMathsModelText => "A language model (Claude unless you choose another service)";

    // ---- download --------------------------------------------------------------------------

    public ObservableCollection<SetupDownload> Downloads { get; } = [];

    public bool HasDownloads => Downloads.Count > 0;
    public bool NoDownloads => Downloads.Count == 0;

    public string DownloadLead => _downloading
        ? "Downloading. Each is checked once it has arrived:"
        : Failed
            ? "Still to download:"
            : "Nothing has been downloaded yet. These are fetched when you press the button, and each is checked once it has arrived:";

    public string TotalText => $"In all: {Downloads.Sum(d => d.Bytes) / 1_000_000.0:F0} MB, kept in {XdgPaths.Data}.";

    /// <summary>What will change besides downloads, said before it is done.</summary>
    public string SettingsSummary
    {
        get
        {
            var lines = new List<string>();
            if (_voice == SetupVoice.Phonon && _state.PhononRuntime) lines.Add("Voice: Phonon.");
            if (_voice == SetupVoice.Kokoro) lines.Add(_kokoroWordTiming ? "Voice: Kokoro, with its own word timing." : "Voice: Kokoro.");
            if (_wantsMathsModel)
                lines.Add(_mathsDraft.MathLlmProvider switch
                {
                    LlmProvider.Anthropic => "Maths: Claude. Each passage with maths is sent to Anthropic." + MissingKey(
                        "ANTHROPIC_API_KEY", ProjectLinks.AnthropicKeys, "unless you signed in with 'ant auth login'"),
                    LlmProvider.OpenAi => $"Maths: OpenAI ({OpenAiPlatform.ModelOr(_mathsDraft.MathLlmModel)}). Each passage with maths is sent to OpenAI."
                        + MissingKey(RailNarratorSettings.OpenAiKeyVariable, ProjectLinks.OpenAiKeys, null),
                    LlmProvider.None => "Maths: no language model.",
                    _ => FirstRunSetup.HasMathsModel(_mathsDraft)
                        ? $"Maths: the model {_mathsDraft.MathLlmModel!.Trim()} at {HostOf(_mathsDraft.MathLlmBaseUrl)}."
                        : "Maths: no language model yet. A server needs an address and a model name (the step before this one).",
                });
            else if (_initial.MathLlmProvider != LlmProvider.None)
                lines.Add("Maths: no language model.");
            return string.Join("\n", lines);
        }
    }

    public bool HasSettingsSummary => SettingsSummary.Length > 0;

    /// <summary>A pointer to a key, said when the maths service chosen has none to use yet.</summary>
    private string MissingKey(string variable, string keysPage, string? otherwise)
    {
        if (_mathsDraft.ResolveMathApiKey() is not null) return "";
        if (_mathsDraft.MathLlmProvider == LlmProvider.Anthropic
            && (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable))
                || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANTHROPIC_AUTH_TOKEN")))) return "";
        // A variable the reader named is the one read (OpenAI's own is looked for only when none is).
        string named = string.IsNullOrWhiteSpace(_mathsDraft.MathLlmApiKey) ? _mathsDraft.MathLlmApiKeyEnvVar?.Trim() ?? "" : "";
        if (named.Length > 0) variable = named;
        return $" No API key is set yet{(otherwise is null ? "" : $" ({otherwise})")}: make one at {keysPage} and paste it in the step before, " +
               $"or set {variable}. Until then each maths passage falls back, and the status bar says why once.";
    }

    private static string HostOf(string? url)
        => Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) ? uri.Host : url?.Trim() ?? "";

    public string FinishLabel => Failed ? "Try again" : (HasDownloads, AtStart) switch
    {
        (true, true) => "Download and start",
        (true, false) => "Download and restart",
        (false, true) => "Start Rail Narrator",
        (false, false) => HasSettingsSummary ? "Save and restart" : "Close",
    };

    public bool Downloading
    {
        get => _downloading;
        private set
        {
            if (!Set(ref _downloading, value)) return;
            OnPropertyChanged(nameof(NotDownloading));
            OnPropertyChanged(nameof(DownloadLead));
            RefreshCommands();
        }
    }

    public bool NotDownloading => !_downloading;

    /// <summary>0 to 1 over every download together.</summary>
    public double Progress { get => _progress; private set => Set(ref _progress, value); }

    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    public string? Error
    {
        get => _error;
        private set { if (Set(ref _error, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => _error is not null;

    /// <summary>A download failed: the reader may try again or go on with what is installed.</summary>
    public bool Failed { get => _failed; private set { if (Set(ref _failed, value)) { OnPropertyChanged(nameof(FinishLabel)); OnPropertyChanged(nameof(DownloadLead)); } } }

    public bool DontShowAgain { get => _dontShowAgain; set => Set(ref _dontShowAgain, value); }

    private SetupChoices Choices => new(_voice, _kokoroWordTiming, _layoutModel, _formulaModel);

    private void RefreshDownloads()
    {
        Downloads.Clear();
        foreach (var download in FirstRunSetup.Downloads(Choices, _state)) Downloads.Add(download);
        OnPropertyChanged(nameof(HasDownloads));
        OnPropertyChanged(nameof(NoDownloads));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(SettingsSummary));
        OnPropertyChanged(nameof(HasSettingsSummary));
        OnPropertyChanged(nameof(FinishLabel));
    }

    private void RefreshCommands()
    {
        Next.RaiseCanExecuteChanged();
        Back.RaiseCanExecuteChanged();
        Skip.RaiseCanExecuteChanged();
        Finish.RaiseCanExecuteChanged();
        ContinueWithout.RaiseCanExecuteChanged();
        CancelDownload.RaiseCanExecuteChanged();
    }

    private async Task FinishAsync()
    {
        var downloads = Downloads.ToList();
        if (downloads.Count > 0)
        {
            Error = null;
            Failed = false;
            Downloading = true;
            Progress = 0;
            ProgressText = "Connecting…";
            using var cts = new CancellationTokenSource();
            _download = cts;
            var models = new ModelDownloader();
            try
            {
                double shown = 0;
                var progress = new Progress<SetupProgress>(p =>
                {
                    // Reports of one file arrive through the pool and may overtake each other: never backwards.
                    double fraction = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : 0;
                    if (fraction < shown) return;
                    shown = fraction;
                    Progress = fraction;
                    ProgressText = $"{p.Name} ({p.Index + 1} of {p.Count}): {p.BytesDone / 1_000_000.0:F0} of {p.BytesTotal / 1_000_000.0:F0} MB";
                });
                await Task.Run(() => FirstRunSetup.InstallAsync(downloads, models, _phononModelDirectory, progress, cts.Token));
                Progress = 1;
                ProgressText = "Downloaded and checked.";
            }
            catch (OperationCanceledException)
            {
                Stopped("The download was stopped. What was fetched completely is kept, and the rest can be downloaded again.");
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                // The message names a host or a file, never a key: these are plain downloads.
                Stopped($"A download failed: {ex.Message}");
                return;
            }
            finally
            {
                models.Dispose();
                _download = null;
                Downloading = false;
            }
        }
        Complete();
    }

    private void Stopped(string why)
    {
        Error = why;
        Failed = true;
        // What did arrive is installed: the list is what is still missing.
        _state = ReadState();
        RefreshDownloads();
    }

    private SetupState ReadState() => FirstRunSetup.Read(_initial, _phononLibrary, _phononModelDirectory);

    /// <summary>
    /// Writes the settings the choices change and closes. A voice is chosen in the settings only
    /// when its files are there: one whose download failed must not become the engine in use.
    /// </summary>
    private void Complete()
    {
        _state = ReadState();
        var voice = _voice switch
        {
            SetupVoice.Phonon when _state.PhononUsable => SetupVoice.Phonon,
            SetupVoice.Kokoro when _state.KokoroModel => SetupVoice.Kokoro,
            _ => SetupVoice.None,
        };
        var choices = new SetupChoices(voice, _kokoroWordTiming && _state.KokoroTimedModel, _layoutModel, _formulaModel);
        bool maths = _wantsMathsModel;
        var draft = _mathsDraft;
        bool skip = _dontShowAgain;
        RailNarratorSettings Change(RailNarratorSettings s)
        {
            s = FirstRunSetup.Apply(s, choices, SpeechProviderIds.Phonon, SpeechProviderIds.Kokoro);
            if (maths)
                s = s with
                {
                    MathLlmProvider = draft.MathLlmProvider, MathLlmBaseUrl = draft.MathLlmBaseUrl, MathLlmModel = draft.MathLlmModel,
                    MathLlmApiKeyEnvVar = draft.MathLlmApiKeyEnvVar, MathLlmApiKey = draft.MathLlmApiKey,
                };
            else
                s = s with { MathLlmProvider = LlmProvider.None };   // said so: nothing is asked, and nothing is missed
            return skip ? s with { SkipSetup = true } : s;
        }
        // Not being asked again is no reason to restart; an engine setting or a new model is.
        bool engines = Change(_initial) with { SkipSetup = _initial.SkipSetup } != _initial;
        if (!TryPersist(Change)) return;
        Done?.Invoke(engines || _state != _opened);
    }

    /// <summary>Leaves without changing anything but, if asked, whether set-up is offered again.</summary>
    private void SkipSetup()
    {
        if (_dontShowAgain && !TryPersist(s => s with { SkipSetup = true })) return;
        Done?.Invoke(ReadState() != _opened);   // a download that finished before the reader gave up is installed
    }

    private bool TryPersist(Func<RailNarratorSettings, RailNarratorSettings> change)
    {
        try
        {
            _persist(change);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"The settings file could not be written: {ex.Message}";
            return false;
        }
    }
}
