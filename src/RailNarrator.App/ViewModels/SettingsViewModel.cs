using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using RailNarrator.App.Composition;
using RailNarrator.Domain;
using RailNarrator.Inference;
using RailNarrator.Infrastructure;
using RailNarrator.Speech;

namespace RailNarrator.App.ViewModels;

/// <summary>A choice in a settings list: the value saved, its name, and what it does.</summary>
public sealed record SettingOption<T>(T Value, string Name, string Description = "")
{
    public override string ToString() => Name;
}

/// <summary>Where an endpoint's API key comes from.</summary>
public enum ApiKeySource
{
    /// <summary>Read from an environment variable when Rail Narrator starts. Not stored.</summary>
    EnvironmentVariable,

    /// <summary>Typed into the dialogue and stored in the settings file (owner-only).</summary>
    Stored,
}

/// <summary>
/// One model endpoint's settings in the dialogue: which API it speaks (OpenAI-compatible, or Claude
/// through Anthropic's), address, model and key, and a test that checks them as typed, before they
/// are used.
/// </summary>
public sealed class EndpointSettingsViewModel : ViewModelBase
{
    private readonly Action<Func<RailNarratorSettings, RailNarratorSettings>> _save;
    private readonly Func<RailNarratorSettings, LlmProvider, RailNarratorSettings> _withProvider;
    private readonly Func<RailNarratorSettings, string?, RailNarratorSettings> _withUrl, _withModel, _withVariable, _withKey;
    private LlmProvider _provider;
    private readonly bool _claudeLoginProfiles;
    private string _url, _model, _variable, _key;
    private ApiKeySource _source;
    private string _testResult = "";
    private bool _testing;
    private bool? _testPassed;

    public EndpointSettingsViewModel(
        LlmProvider provider, string? url, string? model, string? variable, string? key,
        Action<Func<RailNarratorSettings, RailNarratorSettings>> save,
        Func<RailNarratorSettings, LlmProvider, RailNarratorSettings> withProvider,
        Func<RailNarratorSettings, string?, RailNarratorSettings> withUrl,
        Func<RailNarratorSettings, string?, RailNarratorSettings> withModel,
        Func<RailNarratorSettings, string?, RailNarratorSettings> withVariable,
        Func<RailNarratorSettings, string?, RailNarratorSettings> withKey,
        bool offerNone = true, bool claudeLoginProfiles = true)
    {
        // The vision endpoint's Claude client is Core's, which since 0.96.0 reads ANTHROPIC_API_KEY or
        // ANTHROPIC_AUTH_TOKEN but no 'ant auth login' profile; the maths client is Anthropic's SDK, which does.
        _claudeLoginProfiles = claudeLoginProfiles;
        // The set-up window asks "a language model or none" with its own choice, so it leaves None out here.
        if (!offerNone) Providers = [.. Providers.Where(o => o.Value != LlmProvider.None)];
        _provider = provider;
        _withProvider = withProvider;
        _url = url ?? "";
        _model = model ?? "";
        _variable = variable ?? "";
        _key = key ?? "";
        _source = string.IsNullOrWhiteSpace(key) ? ApiKeySource.EnvironmentVariable : ApiKeySource.Stored;
        _save = save;
        (_withUrl, _withModel, _withVariable, _withKey) = (withUrl, withModel, withVariable, withKey);
        Test = new RelayCommand(TestAsync, () => !_testing);
    }

    /// <summary>
    /// The services, hosted ones first: Claude is the default (decided 30 November 2026), OpenAI the
    /// other hosted choice, a server of the reader's own third, and none last.
    /// </summary>
    public IReadOnlyList<SettingOption<LlmProvider>> Providers { get; private set; } =
    [
        new(LlmProvider.Anthropic, "Claude (Anthropic)",
            "Claude, through Anthropic's API. Each passage is sent to Anthropic: its page image and the text around it, paid for through your Anthropic account. " +
            $"Leave the address empty unless you use a gateway; an empty model means {ClaudeEndpointSettings.DefaultModel}."),
        new(LlmProvider.OpenAi, "OpenAI",
            "OpenAI's API. Each passage is sent to OpenAI: its page image and the text around it, paid for through your OpenAI account. " +
            $"Leave the address empty unless you use a gateway; an empty model means {OpenAiPlatform.DefaultModel}."),
        new(LlmProvider.OpenAiCompatible, "Another OpenAI-compatible server",
            "A server of your own (llama.cpp, Ollama, LM Studio, vLLM) or another hosted one that speaks OpenAI's chat API. Give its address and the model's name."),
        new(LlmProvider.None, "None",
            "No model: nothing is asked and nothing is sent. Without a language model, sentences with maths are read as printed, and equations by the formula model when it is installed."),
    ];

    public SettingOption<LlmProvider>? Provider
    {
        get => Providers.First(o => o.Value == _provider);
        set
        {
            if (value is null || !Set(ref _provider, value.Value)) return;
            _save(s => _withProvider(s, value.Value));
            OnPropertyChanged(nameof(UsesClaude));
            OnPropertyChanged(nameof(UsesOpenAi));
            OnPropertyChanged(nameof(HasService));
            OnPropertyChanged(nameof(UrlPlaceholder));
            OnPropertyChanged(nameof(ModelPlaceholder));
            OnPropertyChanged(nameof(VariablePlaceholder));
            OnPropertyChanged(nameof(KeyStatus));
            OnPropertyChanged(nameof(KeyLink));
            OnPropertyChanged(nameof(KeyUri));
            OnPropertyChanged(nameof(HasKeyLink));
            OnPropertyChanged(nameof(KeyLinkText));
            // What the other API offered and answered says nothing about this one.
            OfferedModels.Clear();
            TestResult = "";
            TestPassed = null;
        }
    }

    public bool UsesClaude => _provider == LlmProvider.Anthropic;

    public bool UsesOpenAi => _provider == LlmProvider.OpenAi;

    /// <summary>A service is chosen: the address, model, key and test apply.</summary>
    public bool HasService => _provider != LlmProvider.None;

    public string UrlPlaceholder => UsesClaude ? "empty for Anthropic's own API" : UsesOpenAi ? "empty for OpenAI's own API" : "https://…/v1";

    public string ModelPlaceholder => UsesClaude ? ClaudeEndpointSettings.DefaultModel : UsesOpenAi ? OpenAiPlatform.DefaultModel : "model name";

    public string VariablePlaceholder => UsesClaude ? "variable name, e.g. ANTHROPIC_API_KEY" : "variable name, e.g. OPENAI_API_KEY";

    /// <summary>Where the chosen hosted service's keys are made; empty for a server of the reader's own.</summary>
    public string KeyLink => UsesClaude ? ProjectLinks.AnthropicKeys : UsesOpenAi ? ProjectLinks.OpenAiKeys : "";

    public Uri? KeyUri => HasKeyLink ? new Uri(KeyLink) : null;

    public bool HasKeyLink => KeyLink.Length > 0;

    public string KeyLinkText => UsesClaude ? "Make a key in Anthropic's console" : UsesOpenAi ? "Make a key in OpenAI's dashboard" : "";

    public string Url
    {
        get => _url;
        set { if (Set(ref _url, value ?? "")) _save(s => _withUrl(s, Blank(value))); }
    }

    public string Model
    {
        get => _model;
        set { if (Set(ref _model, value ?? "")) _save(s => _withModel(s, Blank(value))); }
    }

    public ApiKeySource Source
    {
        get => _source;
        set
        {
            if (!Set(ref _source, value)) return;
            OnPropertyChanged(nameof(UsesVariable));
            OnPropertyChanged(nameof(UsesStoredKey));
            // Choosing the variable removes a stored key from the file rather than leaving it there
            // unused: the reader chose not to keep it on disk.
            if (value == ApiKeySource.EnvironmentVariable && _key.Length > 0)
            {
                _key = "";
                OnPropertyChanged(nameof(Key));
                _save(s => _withKey(s, null));
            }
            OnPropertyChanged(nameof(KeyStatus));
        }
    }

    public bool UsesVariable { get => _source == ApiKeySource.EnvironmentVariable; set { if (value) Source = ApiKeySource.EnvironmentVariable; } }

    public bool UsesStoredKey { get => _source == ApiKeySource.Stored; set { if (value) Source = ApiKeySource.Stored; } }

    public string Variable
    {
        get => _variable;
        set
        {
            if (!Set(ref _variable, value ?? "")) return;
            _save(s => _withVariable(s, Blank(value)));
            OnPropertyChanged(nameof(KeyStatus));
        }
    }

    public string Key
    {
        get => _key;
        set
        {
            if (!Set(ref _key, value ?? "")) return;
            _save(s => _withKey(s, Blank(value)));
            OnPropertyChanged(nameof(KeyStatus));
        }
    }

    /// <summary>What the key will be, said without showing it.</summary>
    public string KeyStatus
    {
        get
        {
            // Without a key from here, Anthropic's SDK finds its own, and OPENAI_API_KEY is read for OpenAI.
            string claudeFindsItsOwn = _claudeLoginProfiles
                ? "so Claude's own key is looked for: ANTHROPIC_API_KEY in Rail Narrator's environment, or a profile from 'ant auth login'."
                : "so Claude's own key is looked for: ANTHROPIC_API_KEY or ANTHROPIC_AUTH_TOKEN in Rail Narrator's environment (not an 'ant auth login' profile).";
            string openAiFindsItsOwn = string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable))
                ? $"and {RailNarratorSettings.OpenAiKeyVariable} is not set in Rail Narrator's environment: paste a key to use OpenAI."
                : $"so {RailNarratorSettings.OpenAiKeyVariable} from Rail Narrator's environment is used.";
            if (_source == ApiKeySource.Stored && _key.Trim().Length == 0 && _variable.Trim().Length > 0)
                return string.IsNullOrEmpty(Environment.GetEnvironmentVariable(_variable.Trim()))
                    ? $"No key is stored, and {_variable.Trim()}, still named, is not set in Rail Narrator's environment" + (UsesClaude ? ", " + claudeFindsItsOwn : ".")
                    : $"No key is stored, so {_variable.Trim()}, still named, is used from Rail Narrator's environment.";
            if (_source == ApiKeySource.Stored)
                return _key.Trim().Length == 0
                    ? UsesClaude ? "No key is stored, " + claudeFindsItsOwn
                        : UsesOpenAi ? "No key is stored, " + openAiFindsItsOwn
                        : "No key is stored. Leave it empty for an endpoint that needs none."
                    : "Stored in the settings file, which only you can read.";
            if (_variable.Trim().Length == 0)
                return UsesClaude ? "No variable is named, " + claudeFindsItsOwn
                    : UsesOpenAi ? "No variable is named, " + openAiFindsItsOwn
                    : "No variable is named, so no key is sent.";
            return string.IsNullOrEmpty(Environment.GetEnvironmentVariable(_variable.Trim()))
                ? $"{_variable.Trim()} is not set in Rail Narrator's environment. A variable exported in ~/.bashrc is not seen when the app is started from the desktop menu; store the key instead, or set the variable in ~/.profile."
                : $"{_variable.Trim()} is set in Rail Narrator's environment.";
        }
    }

    /// <summary>Model names the endpoint offered when last tested, for the model box's suggestions.</summary>
    public ObservableCollection<string> OfferedModels { get; } = [];

    public RelayCommand Test { get; }

    public string TestResult { get => _testResult; private set => Set(ref _testResult, value); }

    /// <summary>True when the last test passed, false when it failed, null before any test.</summary>
    public bool? TestPassed
    {
        get => _testPassed;
        private set
        {
            if (!Set(ref _testPassed, value)) return;
            OnPropertyChanged(nameof(TestSucceeded));
            OnPropertyChanged(nameof(TestFailed));
        }
    }

    public bool TestSucceeded => _testPassed == true;

    public bool TestFailed => _testPassed == false;

    public bool Testing { get => _testing; private set { if (Set(ref _testing, value)) Test.RaiseCanExecuteChanged(); } }

    private async Task TestAsync()
    {
        Testing = true;
        TestResult = UsesClaude ? "Asking for Claude's models…" : UsesOpenAi ? "Asking OpenAI for its models…" : "Asking the endpoint for its models…";
        TestPassed = null;
        try
        {
            // As the engine will resolve it: a stored key wins, else a variable still named in the
            // file (choosing to store a key leaves it there), else OpenAI's own variable.
            string? key = RailNarratorSettings.ResolveApiKey(
                _source == ApiKeySource.Stored ? _key : null, _variable, _provider);
            var result = UsesClaude
                ? await ClaudeEndpointProbe.ProbeAsync(_url, _model, key)
                : UsesOpenAi
                    ? await EndpointProbe.ProbeAsync(OpenAiPlatform.AddressOr(_url), OpenAiPlatform.ModelOr(_model), key)
                    : await EndpointProbe.ProbeAsync(_url, _model, key);
            Dispatcher.UIThread.Post(() =>
            {
                TestResult = result.Message;
                // A server that lists no models may still serve the one named: not a failure.
                TestPassed = result.IsReady || (result.Status == EndpointProbeStatus.ModelNotListed && result.Models.Count == 0);
                OfferedModels.Clear();
                foreach (string m in result.Models) OfferedModels.Add(m);
            });
        }
        finally { Dispatcher.UIThread.Post(() => Testing = false); }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// The Settings dialogue. Every change is saved as it is made, as in RailReader2. Reading and
/// highlighting preferences apply at once; the engines (speech, maths, layout, what is read) are
/// built when the application starts, so a change to them is saved and applies after a restart,
/// which the dialogue offers.
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly ServiceRegistry _services;
    private readonly string _startupEngine;
    private RailNarratorSettings _s;
    private bool _restartPending;
    private bool _reloadPending;
    private string? _saveError;
    private bool _advanced;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main ?? throw new ArgumentNullException(nameof(main));
        _services = main.Services;
        _services.Settings.Flush();   // a preference the window is still saving
        _s = _services.Settings.Load();
        _startupEngine = EngineSignature(_services.CurrentSettings);
        _restartPending = NeedsRestart();
        ShowAddedVoices();
        NewVoiceAccent = VoiceAccents[0];
        NewVoiceGender = VoiceGenders[0];
        _namedModelFolder = PhononModel.Named(_s) is null ? _s.PhononModelDirectory : null;
        VoiceModels = VoiceModelOptions(_namedModelFolder);
        DownloadModel = new RelayCommand(DownloadModelAsync, null, ex => SetModelMessage($"The download failed: {ex.Message}", problem: true));
        StopModelDownload = new RelayCommand(() => _modelDownload?.Cancel());
        AddVoice = new RelayCommand(AddVoiceAsync, () => NewVoiceFile is not null && !AddingVoice,
            ex => SetVoiceMessage($"The voice could not be added: {ex.Message}", problem: true));

        MathEndpoint = new EndpointSettingsViewModel(_s.MathLlmProvider, _s.MathLlmBaseUrl, _s.MathLlmModel, _s.MathLlmApiKeyEnvVar, _s.MathLlmApiKey, Save,
            (s, v) => s with { MathLlmProvider = v }, (s, v) => s with { MathLlmBaseUrl = v }, (s, v) => s with { MathLlmModel = v },
            (s, v) => s with { MathLlmApiKeyEnvVar = v }, (s, v) => s with { MathLlmApiKey = v });
        VisionEndpoint = new EndpointSettingsViewModel(_s.VlmProvider, _s.VlmBaseUrl, _s.VlmModel, _s.VlmApiKeyEnvVar, _s.VlmApiKey, Save,
            (s, v) => s with { VlmProvider = v }, (s, v) => s with { VlmBaseUrl = v }, (s, v) => s with { VlmModel = v },
            (s, v) => s with { VlmApiKeyEnvVar = v }, (s, v) => s with { VlmApiKey = v }, claudeLoginProfiles: false);
        RestartNow = new RelayCommand(() => RestartRequested?.Invoke());
        ReloadNow = new RelayCommand(() =>
        {
            ReloadPending = false;
            if (_main.ReloadDocument.CanExecute(null)) _main.ReloadDocument.Execute(null);
        });
    }

    /// <summary>Opens the open document again, so a change to what is read aloud applies to it.</summary>
    public RelayCommand ReloadNow { get; }

    /// <summary>What is read aloud changed while a document is open; it applies when that document is reloaded.</summary>
    public bool ReloadPending { get => _reloadPending; private set => Set(ref _reloadPending, value); }

    /// <summary>A narration saved with the document plays as it was recorded, whatever the filters say.</summary>
    public bool OpenDocumentPlaysSavedNarration => _main.PlaysSavedNarration;

    /// <summary>The reader asked to restart now, to apply engine changes.</summary>
    public event Action? RestartRequested;

    public RelayCommand RestartNow { get; }

    /// <summary>Engine settings on disk differ from the ones the application started with.</summary>
    public bool RestartPending { get => _restartPending; private set => Set(ref _restartPending, value); }

    /// <summary>Set when a change could not be written; shown in the dialogue's footer.</summary>
    public string? SaveError { get => _saveError; private set => Set(ref _saveError, value); }

    public bool Advanced { get => _advanced; set => Set(ref _advanced, value); }

    public string SettingsFile => _services.Settings.FilePath;

    // ---- Appearance: applies at once ---------------------------------------------------------

    public bool DarkMode
    {
        get => _s.DarkMode;
        set
        {
            SaveLive(s => s with { DarkMode = value });
            App.ApplyAppearance(_s.DarkMode, _s.UiFontScale);
        }
    }

    /// <summary>The set-up window is offered at start while no voice is installed.</summary>
    public bool OfferSetup
    {
        get => !_s.SkipSetup;
        set => Save(s => s with { SkipSetup = !value });
    }

    /// <summary>Menu, toolbar and panel text size as a percentage, 75 to 200.</summary>
    public double UiTextSizePercent
    {
        get => Math.Round(_s.UiFontScale * 100);
        set
        {
            SaveLive(s => s with { UiFontScale = Math.Clamp(Math.Round(value / 5) * 5, 75, 200) / 100.0 });
            App.ApplyAppearance(_s.DarkMode, _s.UiFontScale);
            OnPropertyChanged();
        }
    }

    // ---- Annotations: apply at once ----------------------------------------------------------

    /// <summary>The name annotations are signed with; empty for none.</summary>
    public string AnnotationAuthor
    {
        get => _s.AnnotationAuthor ?? "";
        set => SaveLive(s => s with { AnnotationAuthor = Blank(value) });
    }

    /// <summary>The five colours and what each means, for the dialogue to name them.</summary>
    public IReadOnlyList<ColourNameSetting> AnnotationColours => _annotationColours ??= Enumerable.Range(0, ReviewPalette.Count)
        .Select(i => new ColourNameSetting(i, ReviewPalette.Hex(i), ReviewPalette.NameOf(_s, i), SetColourName)).ToList();

    private IReadOnlyList<ColourNameSetting>? _annotationColours;

    private void SetColourName(int index, string name)
    {
        var names = Enumerable.Range(0, ReviewPalette.Count).Select(i => ReviewPalette.NameOf(_s, i)).ToArray();
        names[index] = string.IsNullOrWhiteSpace(name) ? ReviewPalette.DefaultNames[index] : name.Trim();
        SaveLive(s => s with { AnnotationColourNames = names.SequenceEqual(ReviewPalette.DefaultNames) ? null : names });
        _main.RefreshPalette();
        OnPropertyChanged(nameof(QuickHighlightColours));
        OnPropertyChanged(nameof(QuickHighlightColour));
    }

    // ---- Annotations while listening: apply at once ------------------------------------------

    public IReadOnlyList<SettingOption<string>> MarkupSnapOptions { get; } =
    [
        new("Word", "Whole words", "A drag marks every word it touches, whole, however roughly it starts and ends."),
        new("Sentence", "Whole sentences", "A drag marks every sentence it touches, as the narration reads it, on as many pages as the sentence runs to. Text the narration does not read (a running head) is marked by whole words."),
        new("Character", "Exactly what is dragged over", "A drag marks the characters it passes over and no more."),
    ];

    /// <summary>What a drag over text marks in annotate mode.</summary>
    public SettingOption<string>? MarkupSnap
    {
        get => MarkupSnapOptions.FirstOrDefault(o => o.Value == _s.MarkupSnap) ?? MarkupSnapOptions[0];
        set
        {
            if (value is null) return;
            SaveLive(s => s with { MarkupSnap = value.Value });
            OnPropertyChanged();
        }
    }

    public bool SpellCheck
    {
        get => _s.SpellCheck;
        set
        {
            SaveLive(s => s with { SpellCheck = value });
            _services.Spelling.Enabled = _s.SpellCheck;
        }
    }

    /// <summary>The dictionaries found: carried with the application, the reader's own, the system's.</summary>
    public IReadOnlyList<string> SpellCheckLanguages => _spellCheckLanguages ??= _services.Spelling.AvailableLanguages();

    private IReadOnlyList<string>? _spellCheckLanguages;

    public string? SpellCheckLanguage
    {
        get => _services.Spelling.Language;
        set
        {
            if (value is null || value == _services.Spelling.Language) return;
            SaveLive(s => s with { SpellCheckLanguage = value });
            _services.Spelling.Language = value;
        }
    }

    /// <summary>Where a dictionary of the reader's own goes, said in the dialogue.</summary>
    public string SpellCheckHint =>
        $"Misspelt words in a note are underlined; right-click one (or press F7) for suggestions, to add it to your words or to ignore it. Formulae, acronyms, names in mixed case and web addresses are passed over. For another language, put its Hunspell .aff and .dic files (LibreOffice's dictionaries are these) in {SpellCheckService.UserDictionariesDirectory}.";

    public bool MergeOverlappingMarks
    {
        get => _s.MergeOverlappingMarks;
        set => SaveLive(s => s with { MergeOverlappingMarks = value });
    }

    public bool ClickMarksSentence
    {
        get => _s.ClickMarksSentence;
        set => SaveLive(s => s with { ClickMarksSentence = value });
    }

    /// <summary>Seconds into a new sentence during which N and H still go on the sentence before; 0 is off.</summary>
    public double NoteLookBackSeconds
    {
        get => _s.NoteLookBackSeconds;
        set => SaveLive(s => s with { NoteLookBackSeconds = Math.Clamp(Math.Round(value * 2) / 2, 0, 10) });
    }

    /// <summary>The colours H may highlight with, named as the reader named them.</summary>
    public IReadOnlyList<SettingOption<int>> QuickHighlightColours => Enumerable.Range(0, ReviewPalette.Count)
        .Select(i => new SettingOption<int>(i, $"{ReviewPalette.ColourWords[i]} ({ReviewPalette.NameOf(_s, i)})")).ToList();

    public SettingOption<int>? QuickHighlightColour
    {
        get => QuickHighlightColours.FirstOrDefault(o => o.Value == _s.QuickHighlightColourIndex) ?? QuickHighlightColours[0];
        set
        {
            if (value is null) return;
            SaveLive(s => s with { QuickHighlightColourIndex = value.Value });
            OnPropertyChanged();
        }
    }

    /// <summary>Seconds Play goes back after a pause for a note; 0 carries on where it stopped.</summary>
    public double StepBackAfterNoteSeconds
    {
        get => _s.StepBackAfterNoteSeconds;
        set => SaveLive(s => s with { StepBackAfterNoteSeconds = Math.Clamp(Math.Round(value), 0, 30) });
    }

    // ---- Reading: applies at once ------------------------------------------------------------

    public double FollowAutoResumeSeconds
    {
        get => _s.FollowAutoResumeSeconds;
        set => SaveLive(s => s with { FollowAutoResumeSeconds = Math.Clamp(Math.Round(value), 0, 120) });
    }

    /// <summary>The reading line's height as a fraction of the reading area, from the top (0.2 to 0.8).</summary>
    public double ReadingLineFraction
    {
        get => FollowOptions.ClampVerticalBias(_s.ReadingLineFraction);
        set => SaveLive(s => s with { ReadingLineFraction = Math.Round(FollowOptions.ClampVerticalBias(value), 3) });
    }

    public double ReadingLineMinimum => FollowOptions.MinVerticalBias;
    public double ReadingLineMaximum => FollowOptions.MaxVerticalBias;

    public bool ReadingLineAtPageEdges
    {
        get => _s.ReadingLineAtPageEdges;
        set => SaveLive(s => s with { ReadingLineAtPageEdges = value });
    }

    public bool ReduceMotion
    {
        get => _s.ReduceMotion;
        set => SaveLive(s => s with { ReduceMotion = value });
    }

    /// <summary>Highlight opacity as a percentage, 10 to 80.</summary>
    public double HighlightOpacityPercent
    {
        get => Math.Round(_s.HighlightAlpha / 2.55);
        set
        {
            byte alpha = (byte)Math.Clamp(Math.Round(value * 2.55), 25, 205);
            SaveLive(s => s with { HighlightAlpha = alpha });
            _main.HighlightAlpha = alpha;
        }
    }

    public bool HighlightHighContrast
    {
        get => _s.HighlightHighContrast;
        set
        {
            SaveLive(s => s with { HighlightHighContrast = value });
            _main.HighlightHighContrast = value;
        }
    }

    public bool WordHighlighting
    {
        get => _s.WordHighlighting;
        set => Save(s => s with { WordHighlighting = value });
    }

    // ---- Speech: after a restart -------------------------------------------------------------

    public IReadOnlyList<SettingOption<string>> SpeechProviders { get; } =
    [
        new(SpeechProviderIds.Auto, "Automatic", "Phonon, the voice on this computer."),
        new(SpeechProviderIds.Phonon, "Phonon (on this computer)", "Gradium's speech model, run in Rail Narrator itself on the processor, faster than real time, British and American voices. Which model, and its licence, is chosen below."),
        new(SpeechProviderIds.Zonos, "ZONOS3 (local server)", "A ZONOS3 sidecar on this computer, reached over HTTP. Set its address and speaker below (advanced)."),
        new(SpeechProviderIds.OpenAiSpeech, "Speech server (OpenAI's speech route)", "Any server that answers OpenAI's /v1/audio/speech: OpenAI itself, or one on this computer or your network. Each passage's text is sent to it. Set its address, model and voices below (advanced). Words are highlighted only with the aligner installed."),
    ];

    public SettingOption<string>? SpeechProvider
    {
        // "zonos3" is what this dialogue saved for ZONOS3 before it used the provider's own id.
        get => SpeechProviders.FirstOrDefault(o => o.Value == (_s.SpeechProviderId == "zonos3" ? SpeechProviderIds.Zonos : _s.SpeechProviderId))
               ?? SpeechProviders[0];
        set
        {
            if (value is null) return;
            SaveChoice(s => s with { SpeechProviderId = value.Value });
            // Until the reader chooses, these follow the engine.
            OnPropertyChanged(nameof(EvenLoudness));
            OnPropertyChanged(nameof(SmoothJoins));
            OnPropertyChanged(nameof(ChoosesVoiceModel));
        }
    }

    // ---- Which of Phonon's models speaks: after a restart ------------------------------------

    private const string SmallModel = "small", LargerModel = "larger", NamedFolder = "folder";

    private readonly string? _namedModelFolder;
    private bool _wantsLargerModel;
    private CancellationTokenSource? _modelDownload;
    private double _modelProgress;
    private string? _modelProgressText;
    private string? _modelMessage;
    private bool _modelMessageIsProblem;

    /// <summary>Phonon is the engine, so there is a model to choose.</summary>
    public bool ChoosesVoiceModel => SpeechProviderIds.Resolve(_s.SpeechProviderId) == PhononTtsProvider.Id;

    /// <summary>The small model, the larger one, and a folder named by hand in the settings file when there is one.</summary>
    public IReadOnlyList<SettingOption<string>> VoiceModels { get; }

    private static IReadOnlyList<SettingOption<string>> VoiceModelOptions(string? namedFolder)
    {
        List<SettingOption<string>> options =
        [
            new(SmallModel, "Small: comes with Rail Narrator", $"Gradium's {PhononModel.Carried.Name}, which answers fastest. CC BY-NC 4.0: not for commercial use."),
            new(LargerModel, "Larger: higher quality", $"Gradium's {PhononModel.Larger.Name}, the higher-quality of the two, in the same voices. It is about two and a half times the work for the processor, so a slow or busy computer may keep you waiting after a click. Apache 2.0: commercial use is allowed."),
        ];
        if (namedFolder is not null)
            options.Add(new(NamedFolder, "The folder named in the settings file", namedFolder));
        return options;
    }

    /// <summary>
    /// The model chosen. The larger one is saved once its files are here, so choosing it and not
    /// downloading it changes nothing.
    /// </summary>
    public SettingOption<string>? VoiceModel
    {
        get
        {
            string value = _wantsLargerModel || PhononModel.Named(_s) == PhononModel.Larger ? LargerModel
                : PhononModel.Named(_s) is null ? NamedFolder : SmallModel;
            return VoiceModels.FirstOrDefault(o => o.Value == value) ?? VoiceModels[0];
        }
        set
        {
            if (value is null || value == VoiceModel) return;
            SetModelMessage(null, problem: false);
            _wantsLargerModel = value.Value == LargerModel && !LargerModelInstalled;
            if (!_wantsLargerModel) SaveVoiceModel(value.Value);
            VoiceModelChanged();
        }
    }

    private void SaveVoiceModel(string model) => Save(s => s with
    {
        PhononModelId = model == LargerModel ? PhononModel.Larger.Name : null,
        PhononModelDirectory = model == NamedFolder ? _namedModelFolder : null,
    });

    private static bool LargerModelInstalled => PhononModel.Larger.IsInstalled(PhononModel.Larger.DefaultDirectory);

    /// <summary>The larger model is chosen and its files are not here: the line and the button that fetch them.</summary>
    public bool OffersModelDownload => VoiceModel?.Value == LargerModel && !LargerModelInstalled && !DownloadingModel;

    public string ModelDownloadText => $"To download: {PhononModel.Larger.HumanSize} with its 25 voices, {PhononModel.Larger.LicenceName}, from huggingface.co. Until then the model in use stays.";

    public string ModelDownloadLabel => $"Download ({PhononModel.Larger.HumanSize})";

    public bool DownloadingModel => _modelDownload is not null;

    public bool CanChooseVoiceModel => !DownloadingModel;

    public double ModelProgress { get => _modelProgress; private set => Set(ref _modelProgress, value); }

    public string? ModelProgressText { get => _modelProgressText; private set => Set(ref _modelProgressText, value); }

    /// <summary>What the last download came to.</summary>
    public string? ModelMessage { get => _modelMessage; private set => Set(ref _modelMessage, value); }

    public bool ModelMessageIsProblem { get => _modelMessageIsProblem; private set => Set(ref _modelMessageIsProblem, value); }

    public RelayCommand DownloadModel { get; }

    public RelayCommand StopModelDownload { get; }

    private void SetModelMessage(string? message, bool problem)
    {
        ModelMessage = message;
        ModelMessageIsProblem = problem && message is not null;
    }

    private void VoiceModelChanged()
    {
        OnPropertyChanged(nameof(VoiceModel));
        OnPropertyChanged(nameof(OffersModelDownload));
        OnPropertyChanged(nameof(DownloadingModel));
        OnPropertyChanged(nameof(CanChooseVoiceModel));
    }

    private async Task DownloadModelAsync()
    {
        if (DownloadingModel) return;
        using var cts = new CancellationTokenSource();
        _modelDownload = cts;
        SetModelMessage(null, problem: false);
        ModelProgress = 0;
        ModelProgressText = "Connecting…";
        VoiceModelChanged();
        var download = FirstRunSetup.Phonon(PhononModel.Larger, "Larger voice model");
        var models = new ModelDownloader();
        try
        {
            var progress = new Progress<SetupProgress>(p =>
            {
                // Reports arrive through the window's queue, some after the download has ended.
                if (_modelDownload != cts || p.BytesTotal <= 0 || (double)p.BytesDone / p.BytesTotal < ModelProgress) return;
                ModelProgress = (double)p.BytesDone / p.BytesTotal;
                ModelProgressText = $"{p.BytesDone / 1_000_000.0:F0} of {p.BytesTotal / 1_000_000.0:F0} MB";
            });
            await Task.Run(() => FirstRunSetup.InstallAsync([download], models, PhononModel.Larger.DefaultDirectory, progress, cts.Token));
            _wantsLargerModel = false;
            SaveVoiceModel(LargerModel);
            SetModelMessage("Downloaded and checked. Restart to hear it.", problem: false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SetModelMessage("The download was stopped, and the model in use stays. Files fetched completely are kept.", problem: false);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Names a host or a file: a plain download, with no key in it.
            SetModelMessage($"The download failed, and the model in use stays: {ex.Message}", problem: true);
        }
        finally
        {
            models.Dispose();
            _modelDownload = null;
            VoiceModelChanged();
        }
    }

    /// <summary>The dialogue is closing: a download it shows is stopped rather than left running unseen.</summary>
    public void Closed() => _modelDownload?.Cancel();

    // ---- Voices you added to Phonon (ADR-0022): after a restart --------------------------------

    private readonly AddedVoiceStore _addedVoiceStore = new();
    private string? _newVoiceFile;
    private string _newVoiceName = "";
    private SettingOption<string>? _newVoiceAccent;
    private SettingOption<string>? _newVoiceGender;
    private string? _voiceMessage;
    private bool _voiceMessageIsProblem;
    private bool _addingVoice;

    /// <summary>A voice the reader added, as the list shows it.</summary>
    public sealed record AddedVoiceRow(AddedVoice Voice, string Title, string Detail, RelayCommand Remove);

    public ObservableCollection<AddedVoiceRow> AddedVoices { get; } = [];

    public bool HasAddedVoices => AddedVoices.Count > 0;

    public IReadOnlyList<SettingOption<string>> VoiceAccents { get; } =
    [
        new("en-gb", "British"),
        new("en-us", "American"),
        new("en", "Other English"),
    ];

    /// <summary>"" for a voice whose gender the reader does not give.</summary>
    public IReadOnlyList<SettingOption<string>> VoiceGenders { get; } =
    [
        new("", "Not said"),
        new("female", "Female"),
        new("male", "Male"),
    ];

    /// <summary>The voice file chosen or dropped, not yet added.</summary>
    public string? NewVoiceFile
    {
        get => _newVoiceFile;
        private set
        {
            if (!Set(ref _newVoiceFile, value)) return;
            OnPropertyChanged(nameof(NewVoiceFileName));
            AddVoice.RaiseCanExecuteChanged();
        }
    }

    public string NewVoiceFileName => _newVoiceFile is null ? "No file chosen" : Path.GetFileName(_newVoiceFile);

    public string NewVoiceName { get => _newVoiceName; set => Set(ref _newVoiceName, value ?? ""); }

    public SettingOption<string>? NewVoiceAccent { get => _newVoiceAccent; set => Set(ref _newVoiceAccent, value); }

    public SettingOption<string>? NewVoiceGender { get => _newVoiceGender; set => Set(ref _newVoiceGender, value); }

    /// <summary>What the last attempt came to, or a reason the file was refused.</summary>
    public string? VoiceMessage { get => _voiceMessage; private set => Set(ref _voiceMessage, value); }

    public bool VoiceMessageIsProblem { get => _voiceMessageIsProblem; private set => Set(ref _voiceMessageIsProblem, value); }

    public bool AddingVoice
    {
        get => _addingVoice;
        private set
        {
            if (Set(ref _addingVoice, value)) AddVoice.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand AddVoice { get; }

    /// <summary>Takes <paramref name="path"/> (chosen in the dialogue or dropped on the window) as the voice to add, with a name suggested.</summary>
    public void BeginAddVoice(string path)
    {
        NewVoiceFile = path;
        if (NewVoiceName.Trim().Length == 0 || AddedVoices.Any(v => v.Voice.Name == NewVoiceName.Trim()))
            NewVoiceName = Composition.AddedVoices.SuggestName(_addedVoiceStore);
        SetVoiceMessage(null, problem: false);
    }

    /// <summary>A file dialogue opened from this window, held as the main window's are (its keys wait while it is up).</summary>
    public Task<T> InPicker<T>(Task<T> picker) => _main.InPicker(picker);

    public void BeginAddVoiceFailed(string message) => SetVoiceMessage(message, problem: true);

    private async Task AddVoiceAsync()
    {
        if (NewVoiceFile is not { } file) return;
        AddingVoice = true;
        SetVoiceMessage("Checking the file and trying it in Phonon…", problem: false);
        try
        {
            string? gender = NewVoiceGender?.Value is { Length: > 0 } g ? g : null;
            var outcome = await Composition.AddedVoices.AddAsync(file, NewVoiceName, NewVoiceAccent?.Value ?? "en", gender,
                _services.CurrentSettings, _addedVoiceStore);
            if (outcome.Voice is not { } voice)
            {
                SetVoiceMessage(outcome.Problem, problem: true);
                return;
            }
            NewVoiceFile = null;
            NewVoiceName = "";
            ShowAddedVoices();
            SetVoiceMessage(string.Join(" ", [$"Added {voice.Name}. Restart to choose it in the toolbar.", .. outcome.Notes]), problem: false);
        }
        finally { AddingVoice = false; }
    }

    private void RemoveAddedVoice(AddedVoice voice)
    {
        try { _addedVoiceStore.Remove(voice.Id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetVoiceMessage($"{voice.Name} could not be removed: {ex.Message}", problem: true);
            return;
        }
        // The voice in use goes back to the default rather than being asked for and missing.
        if (_s.PhononVoiceId == voice.Id) Write(s => s with { PhononVoiceId = null });
        ShowAddedVoices();
        SetVoiceMessage($"Removed {voice.Name}.", problem: false);
    }

    private void ShowAddedVoices()
    {
        AddedVoices.Clear();
        foreach (var v in _addedVoiceStore.Load())
        {
            string about = AddedVoice.AccentName(v.Accent) + (v.Gender is null ? "" : ", " + v.Gender);
            AddedVoices.Add(new AddedVoiceRow(v, $"{v.Name} ({about})", $"From {v.SourceFileName}, added {v.Added.ToLocalTime():d MMMM yyyy}",
                new RelayCommand(() => RemoveAddedVoice(v))));
        }
        OnPropertyChanged(nameof(HasAddedVoices));
        RestartPending = NeedsRestart();
    }

    /// <summary>What is saved is not what the engines were built with.</summary>
    private bool NeedsRestart()
        => EngineSignature(_s) != _startupEngine || VoicesChangedSinceStart()
           || PhononModel.Choose(_s).Directory != _services.PhononModelAtStart;

    /// <summary>The voices added now are not the ones Phonon was built with: listed after a restart.</summary>
    private bool VoicesChangedSinceStart()
        => !_addedVoiceStore.Load().Select(v => v.Id).Order(StringComparer.Ordinal)
            .SequenceEqual(_services.AddedVoicesAtStart.Order(StringComparer.Ordinal));

    private void SetVoiceMessage(string? message, bool problem)
    {
        VoiceMessage = message;
        VoiceMessageIsProblem = problem && message is not null;
    }

    // ---- Between passages: any engine, after a restart ----------------------------------------

    /// <summary>What the engine that will speak gets until the reader chooses (chosen as at start-up, fallback included).</summary>
    private (bool Loudness, bool Joins) EngineDefaults
        => ClipShape.DefaultsFor(ServiceRegistry.SpeakingProviderId(_s, _services.SpeechProviders));

    public bool EvenLoudness { get => _s.EvenLoudness ?? EngineDefaults.Loudness; set => SaveChoice(s => s with { EvenLoudness = value }); }

    public bool SmoothJoins { get => _s.SmoothJoins ?? EngineDefaults.Joins; set => SaveChoice(s => s with { SmoothJoins = value }); }

    public double PauseBetweenPassagesMs
    {
        get => _s.PauseBetweenPassagesMs;
        // Raised after saving so the box shows the value kept (rounded to 10 ms), not the one typed.
        set => SaveChoice(s => s with { PauseBetweenPassagesMs = (int)Math.Clamp(Math.Round(value / 10) * 10, 0, 2000) });
    }

    /// <summary>The word aligner's files are where the application looks for them.</summary>
    public bool AlignerInstalled => CohereForcedAligner.IsInstalled(ServiceRegistry.WordAlignerDirectory());

    /// <summary>Seconds of listening prepared ahead of the passage being read.</summary>
    public double LookaheadSeconds
    {
        get => _s.LookaheadSeconds;
        set => Save(s => s with { LookaheadSeconds = Math.Clamp(Math.Round(value), 10, 600) });
    }

    public string ZonosBaseUrl { get => _s.ZonosBaseUrl ?? ""; set => Save(s => s with { ZonosBaseUrl = Blank(value) }); }

    public string ZonosSpeakerId { get => _s.ZonosSpeakerId ?? ""; set => Save(s => s with { ZonosSpeakerId = Blank(value) }); }

    public string OpenAiSpeechBaseUrl { get => _s.OpenAiSpeechBaseUrl ?? ""; set => Save(s => s with { OpenAiSpeechBaseUrl = Blank(value) }); }

    public string OpenAiSpeechModel { get => _s.OpenAiSpeechModel ?? ""; set => Save(s => s with { OpenAiSpeechModel = Blank(value) }); }

    public string OpenAiSpeechVoices { get => _s.OpenAiSpeechVoices ?? ""; set => Save(s => s with { OpenAiSpeechVoices = Blank(value) }); }

    public string OpenAiSpeechApiKeyEnvVar { get => _s.OpenAiSpeechApiKeyEnvVar ?? ""; set => Save(s => s with { OpenAiSpeechApiKeyEnvVar = Blank(value) }); }

    public string OpenAiSpeechApiKey { get => _s.OpenAiSpeechApiKey ?? ""; set => Save(s => s with { OpenAiSpeechApiKey = Blank(value) }); }


    // ---- Maths: after a restart --------------------------------------------------------------

    public IReadOnlyList<SettingOption<MathMode>> MathModes { get; } =
    [
        new(MathMode.Interpret, "Say what it means", "A language model says what each equation and each sentence with maths means, from the page image and the text around it. Needs a language model below."),
        new(MathMode.NaturalFaithful, "Read it faithfully", "Read the expression as a mathematician would say it, keeping every operator, bound and index."),
        new(MathMode.DetailedSymbolic, "Read every symbol", "Speak every component, in natural syntax."),
        new(MathMode.Explain, "Read it, then explain", "A faithful reading followed by a short interpretation, marked as generated."),
    ];

    public SettingOption<MathMode>? SelectedMathMode
    {
        get => MathModes.FirstOrDefault(o => o.Value == _s.MathMode) ?? MathModes[0];
        set { if (value is not null) SaveChoice(s => s with { MathMode = value.Value }); }
    }

    public IReadOnlyList<SettingOption<MathThinkingPolicy>> ThinkingPolicies { get; } =
    [
        new(MathThinkingPolicy.EquationsOnly, "For equations", "A reasoning model thinks before interpreting display equations and the sentences that lead into them; other sentences are answered directly. Claude and OpenAI are asked for medium effort on those and low on the rest."),
        new(MathThinkingPolicy.Always, "Always", "Think before every passage: most faithful, about ten times slower. Claude and OpenAI: medium effort throughout."),
        new(MathThinkingPolicy.Off, "Never", "Answer directly: fastest. Endpoints without a thinking switch ignore this. Claude and OpenAI: low effort throughout."),
    ];

    // The formula model (ADR-0011): what the language model is given for a display equation.
    public IReadOnlyList<SettingOption<MathEvidence>> EvidenceOptions { get; } =
    [
        new(MathEvidence.Both, "The page image and the formula model's LaTeX", "The language model sees the equation and is given the transcription, and is told the image is right where they differ. Needs a model that accepts images."),
        new(MathEvidence.Image, "The page image only", "As without the formula model, which is then used only when no language model is configured. Needs a model that accepts images."),
        new(MathEvidence.Formula, "The formula model's LaTeX only", "No image is sent, so a model that cannot see will do and less goes to a hosted service. A sentence with maths in its line has no formula to transcribe and is interpreted from its text alone."),
    ];

    public SettingOption<MathEvidence>? Evidence
    {
        get => EvidenceOptions.First(o => o.Value == _s.MathLlmEvidence);
        set { if (value is not null) SaveChoice(s => s with { MathLlmEvidence = value.Value }); }
    }

    public bool UseFormulaModel
    {
        get => _s.UseFormulaModel;
        set => Save(s => s with { UseFormulaModel = value });
    }

    /// <summary>Whether the formula model's two files are where the application looks for them.</summary>
    public string FormulaModelStatus
    {
        get
        {
            string model = _s.FormulaModelPath ?? Path.Combine(XdgPaths.Models, ModelManifest.FormulaModel.FileName);
            string config = _s.FormulaModelConfigPath ?? Path.Combine(XdgPaths.Models, ModelManifest.FormulaModelConfig.FileName);
            return File.Exists(model) && File.Exists(config)
                ? $"Installed ({model}). It reads each display equation to LaTeX on this computer, in about a second, and its Greek letters and numbers are checked against the page's text."
                : $"Not installed. Models and endpoints ▸ Download formula model fetches it ({ModelManifest.FormulaModel.HumanSize}, {ModelManifest.FormulaModel.Licence}). " +
                  "Until then the language model is sent the page image.";
        }
    }

    public SettingOption<MathThinkingPolicy>? Thinking
    {
        get => ThinkingPolicies.First(o => o.Value == _s.EffectiveMathThinking);
        // The older switch would override the choice, so it is cleared when a choice is made.
        set { if (value is not null) SaveChoice(s => s with { MathLlmThinking = value.Value, MathLlmDisableThinking = false }); }
    }

    public EndpointSettingsViewModel MathEndpoint { get; }

    public EndpointSettingsViewModel VisionEndpoint { get; }

    // ---- Document: after a restart -----------------------------------------------------------

    public bool ExcludeRunningHeaders { get => _s.Filters.ExcludeRunningHeaders; set => SaveFilters(f => f with { ExcludeRunningHeaders = value }); }
    public bool ExcludeFooters { get => _s.Filters.ExcludeFooters; set => SaveFilters(f => f with { ExcludeFooters = value }); }
    public bool ExcludePageNumbers { get => _s.Filters.ExcludePageNumbers; set => SaveFilters(f => f with { ExcludePageNumbers = value }); }
    public bool IncludeCitations { get => _s.Filters.IncludeCitations; set => SaveFilters(f => f with { IncludeCitations = value }); }
    public bool IncludeFootnotes { get => _s.Filters.IncludeFootnotes; set => SaveFilters(f => f with { IncludeFootnotes = value }); }
    public bool IncludeCaptions { get => _s.Filters.IncludeCaptions; set => SaveFilters(f => f with { IncludeCaptions = value }); }
    public bool IncludeReferences { get => _s.Filters.IncludeReferences; set => SaveFilters(f => f with { IncludeReferences = value }); }
    public bool IncludeEquations { get => _s.Filters.IncludeEquations; set => SaveFilters(f => f with { IncludeEquations = value }); }
    public bool IncludeTables { get => _s.Filters.IncludeTables; set => SaveFilters(f => f with { IncludeTables = value }); }

    public IReadOnlyList<SettingOption<string>> LayoutAnalyzers { get; } =
    [
        new("auto", "Automatic", "PP-DocLayoutV4 if installed, else Docling Heron, else PP-DocLayoutV3, else no model."),
        new(LayoutModelResolver.PPDocLayoutV4, "PP-DocLayoutV4", "Finds titles, references and equation numbers itself, and gives its own reading order. A release carries it; otherwise download it from the Models and endpoints menu."),
        new(LayoutModelResolver.Heron, "Docling Heron", "The layout model RailReader2 uses, and Rail Narrator's before PP-DocLayoutV4. Used when its file is installed."),
        new(LayoutModelResolver.PPDocLayoutV3, "PP-DocLayoutV3", "The older layout model, with its own reading order. Used when its file is installed."),
        new("none", "No model", "Geometry only: fast, but tables, captions and headings are not recognised."),
    ];

    public SettingOption<string>? LayoutAnalyzer
    {
        get => LayoutAnalyzers.FirstOrDefault(o => o.Value == _s.LayoutAnalyzer) ?? LayoutAnalyzers[0];
        set { if (value is not null) SaveChoice(s => s with { LayoutAnalyzer = value.Value }); }
    }

    public IReadOnlyList<SettingOption<LayoutAcceleration>> LayoutAccelerations { get; } =
    [
        new(LayoutAcceleration.Auto, "GPU when available", "Layout analysis on the graphics card (WebGPU) when it works, else the processor."),
        new(LayoutAcceleration.Cpu, "Processor only", "Never use the graphics card for layout."),
    ];

    public SettingOption<LayoutAcceleration>? SelectedLayoutAcceleration
    {
        get => LayoutAccelerations.First(o => o.Value == _s.LayoutAcceleration);
        set { if (value is not null) SaveChoice(s => s with { LayoutAcceleration = value.Value }); }
    }

    public IReadOnlyList<SettingOption<OcrPolicy>> OcrPolicies { get; } =
    [
        new(OcrPolicy.Full, "Scanned pages and broken text", "Recognise text on scanned pages, and on lines whose text layer is missing or garbled."),
        new(OcrPolicy.LinesOnly, "Broken text only", "Recognise only lines whose text layer is missing or garbled."),
        new(OcrPolicy.Off, "Never", "Use the PDF's text layer only. A scanned page is read as silence."),
    ];

    public SettingOption<OcrPolicy>? Ocr
    {
        get => OcrPolicies.First(o => o.Value == _s.Ocr);
        set { if (value is not null) SaveChoice(s => s with { Ocr = value.Value }); }
    }

    public string LayoutModelPath { get => _s.LayoutModelPath ?? ""; set => Save(s => s with { LayoutModelPath = Blank(value) }); }

    // ---- saving ------------------------------------------------------------------------------

    /// <summary>
    /// Saves a change to what is read aloud and applies it to the next document opened: the unit
    /// builder, the planner and the extraction request take the filters when a document opens, so
    /// a reload applies them and no restart is needed.
    /// </summary>
    private void SaveFilters(Func<NarrationFilterSettings, NarrationFilterSettings> update)
    {
        if (!Write(s => s with { Filters = update(s.Filters) })) return;
        _services.CurrentSettings = _services.CurrentSettings with { Filters = _s.Filters };
        ReloadPending = _main.HasDocument;
    }

    /// <summary>Saves a change to the engines: it applies after a restart.</summary>
    /// <summary>
    /// Saves a choice from a list and says that it changed: the line under the list describes the
    /// choice made (bound as <c>Choice.Description</c>), and kept describing the one before.
    /// </summary>
    private void SaveChoice(Func<RailNarratorSettings, RailNarratorSettings> update,
        [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        Save(update);
        OnPropertyChanged(property);
    }

    private void Save(Func<RailNarratorSettings, RailNarratorSettings> update)
    {
        if (!Write(update)) return;
        RestartPending = NeedsRestart();
    }

    /// <summary>Saves a reading preference and applies it now.</summary>
    private void SaveLive(Func<RailNarratorSettings, RailNarratorSettings> update)
    {
        if (!Write(update)) return;
        // Only the live fields: the engines keep the settings they were built with.
        _services.CurrentSettings = _services.CurrentSettings with
        {
            FollowAutoResumeSeconds = _s.FollowAutoResumeSeconds,
            ReduceMotion = _s.ReduceMotion,
            ReadingLineFraction = _s.ReadingLineFraction,
            ReadingLineAtPageEdges = _s.ReadingLineAtPageEdges,
            HighlightAlpha = _s.HighlightAlpha,
            HighlightHighContrast = _s.HighlightHighContrast,
            DarkMode = _s.DarkMode,
            UiFontScale = _s.UiFontScale,
            AnnotationAuthor = _s.AnnotationAuthor,
            AnnotationColourNames = _s.AnnotationColourNames,
            MarkupSnap = _s.MarkupSnap,
            ClickMarksSentence = _s.ClickMarksSentence,
            NoteLookBackSeconds = _s.NoteLookBackSeconds,
            QuickHighlightColourIndex = _s.QuickHighlightColourIndex,
            StepBackAfterNoteSeconds = _s.StepBackAfterNoteSeconds,
            SpellCheck = _s.SpellCheck,
            SpellCheckLanguage = _s.SpellCheckLanguage,
            MergeOverlappingMarks = _s.MergeOverlappingMarks,
        };
    }

    /// <summary>Read, change and write the file, so a preference the main window saved meanwhile survives.</summary>
    private bool Write(Func<RailNarratorSettings, RailNarratorSettings> update)
    {
        try
        {
            _main.PersistSettings(current => _s = update(current));
            SaveError = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"Could not save the settings file: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// The settings the engines are built from, as one comparable string. The reader's own
    /// preferences, which apply at once or are only remembered (zoom, rate, colour, position),
    /// are left out.
    /// </summary>
    private static string EngineSignature(RailNarratorSettings settings)
        => JsonSerializer.Serialize(settings with
        {
            LastDocumentPath = null,
            // Applied when a document opens (SaveFilters), so a reload rather than a restart.
            Filters = NarrationFilterSettings.Default,
            PlaybackRate = 1,
            FollowMode = FollowMode.Follow,
            PreferredZoom = 1,
            FitWidth = true,
            ReduceMotion = false,
            ReadingLineFraction = 0,
            ReadingLineAtPageEdges = false,
            ColourEffect = "None",
            ColourEffectIntensity = 1,
            FollowAutoResumeSeconds = 0,
            HighlightAlpha = 0,
            HighlightHighContrast = false,
            PhononVoiceId = null,
            OpenAiSpeechVoiceId = null,
            DarkMode = false,
            UiFontScale = 1,
            SkipSetup = false,
            SidebarVisible = false,
            SidebarWidth = 300,
            WindowWidth = 0,
            WindowHeight = 0,
            WindowMaximized = false,
            SidebarSection = "Outline",
            ShowAnnotations = true,
            ExpandAllNotes = false,
            ShowPdfAnnotations = true,
            AnnotationAuthor = null,
            AnnotationColourNames = null,
            AnnotationColourIndices = null,
            AnnotationThicknessIndices = null,
            MarkupSnap = "Word",
            ClickMarksSentence = true,
            NoteLookBackSeconds = 2,
            QuickHighlightColourIndex = 0,
            StepBackAfterNoteSeconds = 0,
            SpellCheck = true,
            SpellCheckLanguage = null,
            MergeOverlappingMarks = true,
        });

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
