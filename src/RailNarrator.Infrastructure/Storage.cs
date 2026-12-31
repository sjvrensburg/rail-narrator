using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using RailNarrator.Domain;

namespace RailNarrator.Infrastructure;

/// <summary>
/// Rail Narrator's own directories: the XDG ones on Linux, the user's application-data folders on
/// Windows.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately separate from RailReaderCore's <c>AppConfig</c>, whose <c>ConfigDir</c> is hard-coded
/// to <c>~/.config/railreader2</c> and which creates that directory on first access. This application
/// is a companion, not a rewrite: sharing a settings directory would mean one product silently
/// reading and overwriting the other's configuration.
/// </para>
/// <para>
/// On Windows settings go to the roaming <c>%APPDATA%\rail-narrator</c> and everything large or
/// machine-specific (models, caches, logs) to <c>%LOCALAPPDATA%\rail-narrator</c>, so a roaming
/// profile does not carry gigabytes of models and cached speech. An <c>XDG_*</c> variable that is
/// set wins on every platform: the tests and the GUI harness isolate a run with them.
/// </para>
/// </remarks>
public static class XdgPaths
{
    public const string ApplicationId = "rail-narrator";

    private static string? Override(string envVar)
    {
        string? value = Environment.GetEnvironmentVariable(envVar);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string RoamingAppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>
    /// Settings and small state. <c>$XDG_CONFIG_HOME/rail-narrator</c>; on Windows
    /// <c>%APPDATA%\rail-narrator</c>.
    /// </summary>
    public static string Config => Override("XDG_CONFIG_HOME") is { } xdg ? Path.Combine(xdg, ApplicationId)
        : OperatingSystem.IsWindows() ? Path.Combine(RoamingAppData, ApplicationId)
        : Path.Combine(Home, ".config", ApplicationId);

    /// <summary>
    /// Models, cached speech and extraction snapshots. <c>$XDG_DATA_HOME/rail-narrator</c>; on
    /// Windows <c>%LOCALAPPDATA%\rail-narrator</c>.
    /// </summary>
    public static string Data => Override("XDG_DATA_HOME") is { } xdg ? Path.Combine(xdg, ApplicationId)
        : OperatingSystem.IsWindows() ? Path.Combine(LocalAppData, ApplicationId)
        : Path.Combine(Home, ".local", "share", ApplicationId);

    /// <summary>
    /// Regenerable caches that may be cleared freely. <c>$XDG_CACHE_HOME/rail-narrator</c>; on
    /// Windows <c>%LOCALAPPDATA%\rail-narrator\cache</c>.
    /// </summary>
    public static string Cache => Override("XDG_CACHE_HOME") is { } xdg ? Path.Combine(xdg, ApplicationId)
        : OperatingSystem.IsWindows() ? Path.Combine(LocalAppData, ApplicationId, "cache")
        : Path.Combine(Home, ".cache", ApplicationId);

    /// <summary>
    /// Logs and diagnostics. <c>$XDG_STATE_HOME/rail-narrator</c>; on Windows
    /// <c>%LOCALAPPDATA%\rail-narrator\state</c>.
    /// </summary>
    public static string State => Override("XDG_STATE_HOME") is { } xdg ? Path.Combine(xdg, ApplicationId)
        : OperatingSystem.IsWindows() ? Path.Combine(LocalAppData, ApplicationId, "state")
        : Path.Combine(Home, ".local", "state", ApplicationId);

    public static string Models => Path.Combine(Data, "models");

    /// <summary>
    /// Where RailReader2 keeps the layout models it downloads: Core's <c>AppConfig.ConfigDir</c>
    /// (<c>$XDG_CONFIG_HOME/railreader2</c>, on Windows <c>%APPDATA%\railreader2</c>) plus
    /// <c>models</c>. Read, never written: a reader who already has Heron for RailReader2 need not
    /// download it again.
    /// </summary>
    public static string RailReader2Models => Path.Combine(
        Override("XDG_CONFIG_HOME") ?? (OperatingSystem.IsWindows() ? RoamingAppData : Path.Combine(Home, ".config")),
        "railreader2", "models");
    public static string SpeechCache => Path.Combine(Cache, "speech");
    public static string ExtractionCache => Path.Combine(Cache, "extraction");
    public static string Logs => Path.Combine(State, "logs");

    private static string Home
        => Override("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Creates every directory the application needs. Safe to call repeatedly.</summary>
    public static void EnsureCreated()
    {
        foreach (var dir in new[] { Config, Data, Cache, State, Models, SpeechCache, ExtractionCache, Logs })
            Directory.CreateDirectory(dir);
    }

    public static IReadOnlyDictionary<string, string> Describe() => new Dictionary<string, string>
    {
        ["config"] = Config,
        ["data"] = Data,
        ["cache"] = Cache,
        ["state"] = State,
        ["models"] = Models,
        ["speech-cache"] = SpeechCache,
        ["extraction-cache"] = ExtractionCache,
        ["logs"] = Logs,
    };
}

/// <summary>Persisted application settings.</summary>
/// <remarks>
/// An API key may be stored here when the reader types one into the Settings dialogue
/// (<see cref="MathLlmApiKey"/>, <see cref="VlmApiKey"/>); the file is then written readable by its
/// owner only (<see cref="SettingsStore"/>). Naming an environment variable instead keeps the key
/// out of the file, which is safer when the file is copied for a bug report.
/// </remarks>
public sealed record RailNarratorSettings
{
    /// <summary>Schema version, so a future change can migrate rather than silently reset.</summary>
    public int Version { get; init; } = 1;

    public string? LastDocumentPath { get; init; }
    // Infrastructure deliberately does not reference the Speech assembly, so the default id is
    // the literal rather than SpeechProviderIds.Auto. Keep the two in sync.
    /// <summary>
    /// The speech engine: <c>phonon</c>, <c>zonos3-mini</c>, <c>openai-speech</c>, or <c>auto</c> (the
    /// default): Phonon when installed. ADR-0009. An id no longer known (<c>kokoro</c>) is read as <c>auto</c>.
    /// </summary>
    public string SpeechProviderId { get; init; } = "auto";

    /// <summary>Phonon's C library; defaults to the one beside the application, then the setup script's.</summary>
    public string? PhononLibraryPath { get; init; }

    /// <summary>
    /// Phonon's voice model: <c>phonon-31m-en</c>, the larger one the reader downloads
    /// (<see cref="PhononModel.Larger"/>), or null for the one a release carries, as an id not known is read.
    /// </summary>
    public string? PhononModelId { get; init; }

    /// <summary>A model folder named by hand, used before <see cref="PhononModelId"/> when it holds a model.</summary>
    public string? PhononModelDirectory { get; init; }

    /// <summary>The Phonon voice; Maeve (British English) when not chosen.</summary>
    public string? PhononVoiceId { get; init; }

    /// <summary>CPU threads for Phonon. 4 was as fast as 8 on the reference laptop.</summary>
    public int PhononThreads { get; init; } = 4;
    public string? ZonosBaseUrl { get; init; } = "http://127.0.0.1:19191";
    public string? ZonosSpeakerId { get; init; }
    public double ZonosSpeakerCfgScale { get; init; } = 1.5;
    public double? ZonosLoudnessLufs { get; init; } = -18;
    public string? ZonosExecutable { get; init; }
    public string? ZonosModelDirectory { get; init; }

    /// <summary>
    /// A speech server with OpenAI's <c>/v1/audio/speech</c> route: its base address, the part
    /// before <c>/audio/speech</c> (<c>https://api.openai.com/v1</c>, <c>http://127.0.0.1:19191/v1</c>).
    /// The engine is offered when this, <see cref="OpenAiSpeechModel"/> and a voice are set.
    /// </summary>
    public string? OpenAiSpeechBaseUrl { get; init; }

    /// <summary>The <c>model</c> field sent to that server.</summary>
    public string? OpenAiSpeechModel { get; init; }

    /// <summary>The voices offered for that server, comma-separated: the contract has no route that lists them.</summary>
    public string? OpenAiSpeechVoices { get; init; }

    /// <summary>The voice chosen in the toolbar for that server; the first of <see cref="OpenAiSpeechVoices"/> when not chosen.</summary>
    public string? OpenAiSpeechVoiceId { get; init; }

    /// <summary>Name of an environment variable holding the speech server's key, used when <see cref="OpenAiSpeechApiKey"/> is empty.</summary>
    public string? OpenAiSpeechApiKeyEnvVar { get; init; }

    /// <summary>The speech server's key, stored here (the file is written readable by its owner only). Wins over the variable.</summary>
    public string? OpenAiSpeechApiKey { get; init; }

    /// <summary>
    /// Bring every passage to one loudness (−23 LUFS), for any engine. Null: the engine's default, on
    /// for a speech server and Phonon (5.6 and 5.8 LU apart by passage), off for the others.
    /// </summary>
    public bool? EvenLoudness { get; init; }

    /// <summary>
    /// Fade each passage in and out and keep at least <see cref="PauseBetweenPassagesMs"/> after it, for
    /// any engine. Null: the engine's default, on for a speech server only.
    /// </summary>
    public bool? SmoothJoins { get; init; }

    /// <summary>The least pause after a passage when the joins are smoothed; a longer pause of the engine's own is kept.</summary>
    public int PauseBetweenPassagesMs { get; init; } = 500;

    /// <summary>The speech server is configured: an address, a model and at least one voice.</summary>
    public bool HasOpenAiSpeech() => !string.IsNullOrWhiteSpace(OpenAiSpeechBaseUrl) && !string.IsNullOrWhiteSpace(OpenAiSpeechModel)
        && (OpenAiSpeechVoices ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length > 0;

    /// <summary>
    /// The speech server's key: the stored key, else the named variable's value; for OpenAI's own
    /// address with neither, OPENAI_API_KEY, as for maths.
    /// </summary>
    public string? ResolveOpenAiSpeechApiKey()
    {
        bool openAisOwn = Uri.TryCreate(OpenAiSpeechBaseUrl?.Trim(), UriKind.Absolute, out var uri)
            && uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase);
        return ResolveApiKey(OpenAiSpeechApiKey, OpenAiSpeechApiKeyEnvVar, openAisOwn ? LlmProvider.OpenAi : LlmProvider.OpenAiCompatible);
    }
    public bool WordHighlighting { get; init; } = true;

    public MathMode MathMode { get; init; } = MathMode.Interpret;
    public MathFallbackPolicy MathFallback { get; init; } = MathFallbackPolicy.AnnounceUnreadable;

    /// <summary>
    /// Which language model reads maths: Claude through Anthropic's API (the default), OpenAI's
    /// own API, any other OpenAI-compatible server (a local one: address and model needed), or none.
    /// With Claude and OpenAI the address is optional (a gateway) and the model has a default, so
    /// choosing one is the configuration and only a key is needed; without one, the first maths
    /// passage says so once. A hosted service is the default by the maintainer's decision
    /// (30 November 2026): a reader running a local model sets the address themselves. Settings
    /// files store the value, so the default reaches only a new installation.
    /// </summary>
    public LlmProvider MathLlmProvider { get; init; } = LlmProvider.Anthropic;

    /// <summary>The language model's address: needed for an OpenAI-compatible server, optional (a gateway) for Claude and OpenAI.</summary>
    public string? MathLlmBaseUrl { get; init; }
    public string? MathLlmModel { get; init; }
    /// <summary>Name of an environment variable holding the key, used when <see cref="MathLlmApiKey"/> is empty.</summary>
    public string? MathLlmApiKeyEnvVar { get; init; }

    /// <summary>The key itself, typed into the Settings dialogue. Takes precedence over the variable.</summary>
    public string? MathLlmApiKey { get; init; }

    /// <summary>
    /// When a reasoning model may think before interpreting maths: <c>Off</c>, <c>EquationsOnly</c>
    /// (the default: display equations and their lead-ins, where meaning matters most; sentences with
    /// inline maths are answered directly) or <c>Always</c>. Thinking is about ten times slower per
    /// passage on Ornith-35B and more faithful; endpoints without the switch ignore it. Claude decides
    /// its own thinking, so there the policy sets the effort: medium where it says think, low elsewhere.
    /// </summary>
    public MathThinkingPolicy MathLlmThinking { get; init; } = MathThinkingPolicy.EquationsOnly;

    /// <summary>Older setting: <c>true</c> means <see cref="MathLlmThinking"/> <c>Off</c>.</summary>
    public bool MathLlmDisableThinking { get; init; }

    [JsonIgnore]
    public MathThinkingPolicy EffectiveMathThinking => MathLlmDisableThinking ? MathThinkingPolicy.Off : MathLlmThinking;

    /// <summary>
    /// What the language model is given for a display equation when the formula model is installed:
    /// the page image, the formula model's LaTeX, or both (the default). <c>Formula</c> sends no
    /// image at all, so a model that cannot see will do; a sentence with maths in its line is then
    /// interpreted from its text layer. Without the formula model it is always the image. ADR-0011.
    /// </summary>
    public MathEvidence MathLlmEvidence { get; init; } = MathEvidence.Both;

    /// <summary>
    /// Use the formula model (PP-FormulaNet_plus-M) when its two files are installed. It reads
    /// display equations to LaTeX on the CPU; loaded, it holds about 1.1 GB of memory.
    /// </summary>
    public bool UseFormulaModel { get; init; } = true;

    /// <summary>The formula model's ONNX file; defaults to the manifest's name in the models directory.</summary>
    public string? FormulaModelPath { get; init; }

    /// <summary>The formula model's <c>inference.yml</c> (its vocabulary); defaults likewise.</summary>
    public string? FormulaModelConfigPath { get; init; }

    /// <summary>Which API the vision model speaks; see <see cref="MathLlmProvider"/>.</summary>
    public LlmProvider VlmProvider { get; init; } = LlmProvider.OpenAiCompatible;

    /// <summary>Vision endpoint for equation transcription, configured separately from the text LLM.</summary>
    public string? VlmBaseUrl { get; init; }
    public string? VlmModel { get; init; }
    public string? VlmApiKeyEnvVar { get; init; }
    public string? VlmApiKey { get; init; }

    public NarrationFilterSettings Filters { get; init; } = NarrationFilterSettings.Default;
    public OcrPolicy Ocr { get; init; } = OcrPolicy.Full;
    /// <summary>
    /// Which layout model to use: <c>pp-doclayout-v4</c>, <c>heron</c> (Docling Heron), <c>pp-doclayout-v3</c>,
    /// <c>none</c> (the model-free analyzer), or anything else for automatic: PP-DocLayoutV4 if
    /// installed, else Heron, else PP-DocLayoutV3, else none. <c>text-layout</c>, the old default
    /// that older settings files still carry, means automatic. See ADR-0020 and
    /// <see cref="LayoutModelResolver"/>.
    /// </summary>
    public string LayoutAnalyzer { get; init; } = "auto";
    public string? LayoutModelPath { get; init; }
    public LayoutAcceleration LayoutAcceleration { get; init; } = LayoutAcceleration.Auto;

    public string? AudioDeviceId { get; init; }
    public double PlaybackRate { get; init; } = 1.0;
    public FollowMode FollowMode { get; init; } = FollowMode.Follow;
    /// <summary>The magnification the reader last chose. Used when <see cref="FitWidth"/> is off.</summary>
    public double PreferredZoom { get; init; } = 1.0;

    /// <summary>
    /// Fit the page's width to the reading area, following page turns and resizes. On until the
    /// reader chooses a magnification; then <see cref="PreferredZoom"/> is used, for the next
    /// document and the next session as well.
    /// </summary>
    public bool FitWidth { get; init; } = true;
    public bool ReduceMotion { get; init; }

    /// <summary>
    /// Where the line being read sits while the view follows the reading, as a fraction of the
    /// reading area's height from the top (0.2 to 0.8; read through
    /// <see cref="FollowOptions.ClampVerticalBias"/>). Slightly above the middle by default.
    /// </summary>
    public double ReadingLineFraction { get; init; } = FollowOptions.Default.VerticalBias;

    /// <summary>
    /// Keep the reading line at that height on the first and last lines of a page as well, by
    /// letting the following camera move a tall page past its top or bottom edge. Off: the page
    /// stops at its edges, so those lines sit nearer the edge. Scrolling by hand always stops there.
    /// </summary>
    public bool ReadingLineAtPageEdges { get; init; } = true;

    /// <summary>The sidebar (outline, script, maths review, notes) is shown. Hidden by default: a listener needs none of it.</summary>
    public bool SidebarVisible { get; init; }

    /// <summary>The sidebar's width in pixels, as the reader last dragged it (200 to 600).</summary>
    public double SidebarWidth { get; init; } = 300;

    /// <summary>The main window's size when last closed, in device-independent pixels; 0 for the default.</summary>
    public double WindowWidth { get; init; }

    /// <summary>See <see cref="WindowWidth"/>.</summary>
    public double WindowHeight { get; init; }

    /// <summary>The main window was maximised when last closed.</summary>
    public bool WindowMaximized { get; init; }

    /// <summary>The sidebar section left open: Outline, Script, MathsReview or Notes.</summary>
    public string SidebarSection { get; init; } = "Outline";

    /// <summary>The reader's own annotations are drawn on the page (ADR-0014). On by default.</summary>
    public bool ShowAnnotations { get; init; } = true;

    /// <summary>Annotations the PDF itself carries (a co-reviewer's, say) are shown, read-only. On by default.</summary>
    public bool ShowPdfAnnotations { get; init; } = true;

    /// <summary>Every note's text is shown on the page, not only the open ones. Off by default.</summary>
    public bool ExpandAllNotes { get; init; }

    /// <summary>The name annotations are signed with (a PDF annotation's author). None by default.</summary>
    public string? AnnotationAuthor { get; init; }

    /// <summary>
    /// What each of the five annotation colours means to the reader (yellow, green, red, blue,
    /// black), shown beside them and in exported notes; null for the defaults.
    /// </summary>
    public IReadOnlyList<string>? AnnotationColourNames { get; init; }

    /// <summary>Each markup tool's colour, by tool name, as an index into the five; a tool not named has Core's default.</summary>
    public IReadOnlyDictionary<string, int>? AnnotationColourIndices { get; init; }

    /// <summary>The pen's and the rectangle's line, by tool name, as an index into Core's three thicknesses (thin, normal, thick).</summary>
    public IReadOnlyDictionary<string, int>? AnnotationThicknessIndices { get; init; }

    /// <summary>
    /// What a drag over text marks in annotate mode: <c>Word</c> (every word it touches, whole; the
    /// default), <c>Sentence</c> (every sentence it touches, as the narration reads them) or
    /// <c>Character</c> (exactly the characters dragged over). Ctrl held while dragging marks the
    /// characters, whatever this says.
    /// </summary>
    public string MarkupSnap { get; init; } = "Word";

    /// <summary>
    /// In annotate mode, a click on text with a markup tool marks the sentence there, and a double
    /// click its passage. On by default; off, a click only selects.
    /// </summary>
    public bool ClickMarksSentence { get; init; } = true;

    /// <summary>
    /// N or H pressed less than this many seconds after a new sentence began goes on the sentence
    /// before it (with Shift, the passage before), the one the reader was most likely reacting to.
    /// 2 by default; 0 is off.
    /// </summary>
    public double NoteLookBackSeconds { get; init; } = 2;

    /// <summary>Misspelt words in a note are underlined as it is written (right click or F7 for suggestions). On by default.</summary>
    public bool SpellCheck { get; init; } = true;

    /// <summary>
    /// The spelling dictionary by its Hunspell name (<c>en_GB</c>); null for the one that suits the
    /// system's language. A name with no dictionary behind it is read as null.
    /// </summary>
    public string? SpellCheckLanguage { get; init; }

    /// <summary>
    /// A text markup made by hand joins the marks of the same kind and colour it overlaps, as
    /// RailReader2's "merge automatically when drawing". On by default; marks whose notes differ
    /// are never joined.
    /// </summary>
    public bool MergeOverlappingMarks { get; init; } = true;

    /// <summary>The colour H highlights with, as an index into the five; yellow (0) by default.</summary>
    public int QuickHighlightColourIndex { get; init; }

    /// <summary>
    /// After a pause for a note (N), the next Play goes back this many seconds within the passage, so
    /// the reader hears the words again before the new ones. 0 by default: reading carries on.
    /// </summary>
    public double StepBackAfterNoteSeconds { get; init; }

    /// <summary>Dark theme for the window. Light by default, as RailReader2.</summary>
    public bool DarkMode { get; init; }

    /// <summary>Size of menu, toolbar and panel text, as a multiple of 14 px (0.75 to 2), as RailReader2.</summary>
    public double UiFontScale { get; init; } = 1.0;

    /// <summary>
    /// The reader asked not to be offered the set-up window at start. It is otherwise shown while
    /// no voice is installed (<see cref="FirstRunSetup.ShouldOffer"/>); Help ▸ Set up Rail Narrator…
    /// opens it whatever this says.
    /// </summary>
    public bool SkipSetup { get; init; }

    /// <summary>RailReader colour filter for the page, by name: None, HighContrast, HighVisibility, Amber or Invert.</summary>
    public string ColourEffect { get; init; } = "None";

    /// <summary>Strength of the colour filter, 0 to 1.</summary>
    public double ColourEffectIntensity { get; init; } = 1.0;

    /// <summary>
    /// Seconds without scrolling, dragging or turning pages after which following resumes by itself.
    /// 0 keeps it paused until the reader resumes it (F9). A silent, indefinite pause was easy to miss:
    /// the reading moved on while the view stayed put.
    /// </summary>
    public double FollowAutoResumeSeconds { get; init; } = 6;
    public byte HighlightAlpha { get; init; } = 72;
    public bool HighlightHighContrast { get; init; }

    /// <summary>The fewest passages prepared ahead of the one being read.</summary>
    public int LookaheadSegments { get; init; } = 4;

    /// <summary>Listening time prepared ahead of the passage being read, in seconds (at most 40 passages).</summary>
    public double LookaheadSeconds { get; init; } = 60;

    public IReadOnlyDictionary<string, string> PronunciationDictionary { get; init; }
        = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The maths endpoint's key: the stored key, else the named environment variable's value, else null.</summary>
    public string? ResolveMathApiKey() => ResolveApiKey(MathLlmApiKey, MathLlmApiKeyEnvVar, MathLlmProvider);

    public string? ResolveVlmApiKey() => ResolveApiKey(VlmApiKey, VlmApiKeyEnvVar, VlmProvider);

    /// <summary>
    /// As <see cref="ResolveApiKey(string?, string?)"/>, and for OpenAI with neither, OPENAI_API_KEY,
    /// where OpenAI's own tools look (Claude's SDK looks for ANTHROPIC_API_KEY itself).
    /// </summary>
    public static string? ResolveApiKey(string? stored, string? environmentVariable, LlmProvider provider)
    {
        string? key = ResolveApiKey(stored, environmentVariable);
        if (key is not null || provider != LlmProvider.OpenAi
            || !string.IsNullOrWhiteSpace(stored) || !string.IsNullOrWhiteSpace(environmentVariable)) return key;
        return ResolveApiKey(null, OpenAiKeyVariable);
    }

    /// <summary>The variable OpenAI's own tools read a key from.</summary>
    public const string OpenAiKeyVariable = "OPENAI_API_KEY";

    /// <summary>A stored key wins; otherwise the variable is read from this process's environment.</summary>
    public static string? ResolveApiKey(string? stored, string? environmentVariable)
    {
        if (!string.IsNullOrWhiteSpace(stored)) return stored.Trim();
        if (string.IsNullOrWhiteSpace(environmentVariable)) return null;
        string? value = Environment.GetEnvironmentVariable(environmentVariable.Trim());
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static RailNarratorSettings Default => new();
}

/// <summary>
/// Loads and saves settings as JSON in the XDG config directory.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new FollowModeJsonConverter(), new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;
    private readonly object _gate = new();

    public SettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(XdgPaths.Config, "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
    }

    /// <summary>Absolute path of the settings file.</summary>
    public string FilePath => _path;

    /// <summary>Whether the file's top level names <paramref name="name"/>, in any case (as it is read).</summary>
    private static bool HasProperty(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object
               && document.RootElement.EnumerateObject().Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The defaults in place of a file that exists but could not be read: it may have named a local
    /// model, so maths is not moved to a hosted service (Claude is the default for a new
    /// installation only, ADR-0015).
    /// </summary>
    private static RailNarratorSettings Unread => RailNarratorSettings.Default with { MathLlmProvider = LlmProvider.OpenAiCompatible };

    public RailNarratorSettings Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path)) { _saveBlocked = false; return RailNarratorSettings.Default; }
                string text = File.ReadAllText(_path);
                var loaded = JsonSerializer.Deserialize<RailNarratorSettings>(text, Options);
                // Read after all (a read that failed once, a file set aside): saving may go on.
                _saveBlocked = false;
                // A file from before the maths provider was a setting meant an OpenAI-compatible
                // server, the default then. Claude is the default now (for a new installation only):
                // reading it into such a file would send a local model's reader's pages to Anthropic.
                if (loaded is not null && !HasProperty(text, nameof(RailNarratorSettings.MathLlmProvider)))
                    loaded = loaded with { MathLlmProvider = LlmProvider.OpenAiCompatible };
                // A hand-edited or truncated file must not stop the application starting; the defaults
                // are usable and the corruption is reported rather than hidden.
                return loaded ?? Unread;
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                // Not settings any more, but it may hold endpoints and an API key: set aside, never
                // written over by the defaults' first save (it keeps its 0600 mode through the rename).
                string aside = Path.Combine(Path.GetDirectoryName(_path)!,
                    $"{Path.GetFileNameWithoutExtension(_path)}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}{Path.GetExtension(_path)}");
                try
                {
                    File.Move(_path, aside);
                    LastError = $"Could not read settings ({ex.GetType().Name}: {ex.Message}); using defaults. The file was kept as {aside}.";
                }
                catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
                {
                    _saveBlocked = true;
                    LastError = $"Could not read settings ({ex.GetType().Name}: {ex.Message}), nor set the file aside; using defaults, and changes are not saved over it.";
                }
                return Unread;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // There but not readable now: it may be readable next time, so it is not saved over.
                _saveBlocked = true;
                LastError = $"Could not read settings ({ex.GetType().Name}: {ex.Message}); using defaults, and changes are not saved over the file.";
                return Unread;
            }
        }
    }

    private bool _saveBlocked;

    /// <summary>Set when <see cref="Load"/> fell back to defaults, so the UI can say so.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Writes the settings, readable and writable by their owner only (mode 0600), because the file
    /// may hold an API key.
    /// </summary>
    public void Save(RailNarratorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            if (_saveBlocked) return;   // the file could not be read: nothing is written over it (LastError says so)
            // Write to a temporary file and rename, so a crash mid-write cannot leave a truncated
            // settings file that resets every preference on next start. The temporary file is
            // created with the final mode, so the key is never on disk readable by others, not even
            // for the moment before a chmod.
            string temp = _path + ".tmp";
            File.Delete(temp);   // a stale one from a crash may have a wider mode
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnly;
            using (var stream = new FileStream(temp, options))
            using (var writer = new StreamWriter(stream))
                writer.Write(JsonSerializer.Serialize(settings, Options));
            File.Move(temp, _path, overwrite: true);
            // A file written by an older version keeps its mode through the rename above only if
            // the rename replaced it; make sure, so an existing world-readable file is narrowed.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_path, OwnerOnly);
        }
    }

    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    // ---- changes written in the background ----------------------------------------------------

    private readonly object _queueGate = new();
    private List<Func<RailNarratorSettings, RailNarratorSettings>> _queued = [];
    private Task _writing = Task.CompletedTask;

    /// <summary>Raised, on a thread-pool thread, when a change queued by <see cref="UpdateLater"/> could not be written.</summary>
    public event Action<Exception>? BackgroundWriteFailed;

    /// <summary>
    /// Reads, changes and writes the file on the thread pool, in the order changes are asked for;
    /// changes asked for while one is being written are written together. For a preference the
    /// window changes: done on the UI thread, every change of speed, zoom or sidebar read, parsed
    /// and wrote the file there, which a slow disk or a virus scanner makes a visible pause.
    /// </summary>
    public void UpdateLater(Func<RailNarratorSettings, RailNarratorSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        lock (_queueGate)
        {
            _queued.Add(update);
            // A write already waiting to run takes this change with it.
            if (_queued.Count > 1) return;
            _writing = _writing.ContinueWith(_ => WriteQueued(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>
    /// Reads, changes and writes the file now, after every change still queued, and returns what was
    /// written. A failure is thrown to the caller.
    /// </summary>
    public RailNarratorSettings Update(Func<RailNarratorSettings, RailNarratorSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        Flush();
        lock (_gate)
        {
            var changed = update(Load());
            Save(changed);
            return changed;
        }
    }

    /// <summary>Returns once every change queued so far has been written (or has failed and been reported).</summary>
    public void Flush()
    {
        while (true)
        {
            Task writing;
            lock (_queueGate) writing = _writing;
            writing.Wait();
            // Done when nothing is queued and no write was scheduled behind the one just waited for;
            // a change queued meanwhile always has one, since the first change queued schedules it.
            lock (_queueGate)
                if (_queued.Count == 0 && ReferenceEquals(writing, _writing)) return;
        }
    }

    private void WriteQueued()
    {
        List<Func<RailNarratorSettings, RailNarratorSettings>> batch;
        lock (_queueGate)
        {
            if (_queued.Count == 0) return;
            batch = _queued;
            _queued = [];
        }
        try
        {
            lock (_gate)
            {
                var settings = Load();
                foreach (var update in batch) settings = update(settings);
                Save(settings);
            }
        }
        catch (Exception ex)
        {
            // Nobody awaits a queued change, so whatever stopped it is reported, never left in a
            // faulted task that would stop the changes queued behind it from being waited for.
            BackgroundWriteFailed?.Invoke(ex);
        }
    }
}

/// <summary>
/// Speech assets on disk, keyed by the content-addressed cache key.
/// </summary>
/// <remarks>
/// Audio and its timings are written together and deleted together. Splitting them is how a clip ends
/// up paired with another clip's word boundaries — a highlight that is confidently, smoothly wrong.
/// </remarks>
public sealed class DiskSpeechAssetStore : ISpeechAssetStore
{
    private static readonly JsonSerializerOptions JsonOptions = CacheJson.Options(new FollowModeJsonConverter(), new JsonStringEnumConverter());

    private readonly string _root;

    public DiskSpeechAssetStore(string? root = null)
    {
        _root = root ?? XdgPaths.SpeechCache;
        Directory.CreateDirectory(_root);
    }

    public string Root => _root;

    private string AssetDirectory(string assetId) => Path.Combine(_root, Bucket(assetId), DirectoryName(assetId));

    /// <summary>Where versions before 0.1.15 kept an asset: every id's first two characters, "rn".</summary>
    private string LegacyAssetDirectory(string assetId)
        => Path.Combine(_root, assetId.Length >= 2 ? assetId[..2] : "00", DirectoryName(assetId));

    /// <summary>
    /// The folder to read an asset from. One still in the folder an earlier version used is moved to
    /// its bucket first (a rename within the cache), so speech already synthesised is kept without a
    /// pass over the whole cache at start-up. If the move fails (another reader moved it a moment
    /// before, or the folder is in use) whichever folder holds it is read.
    /// </summary>
    private string ReadDirectory(string assetId)
    {
        string dir = AssetDirectory(assetId);
        if (Directory.Exists(dir)) return dir;
        string legacy = LegacyAssetDirectory(assetId);
        if (legacy == dir || !Directory.Exists(legacy)) return dir;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dir)!);
            Directory.Move(legacy, dir);
            return dir;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Directory.Exists(dir) ? dir : legacy;
        }
    }

    /// <summary>
    /// The folder an asset is kept in. An asset id is <c>rn1:&lt;hex&gt;</c>, and Windows does not allow a
    /// colon in a file name (NTFS reads it as a stream name), so there it becomes an underscore.
    /// Elsewhere the id is used as it is, which keeps the speech already cached on Linux.
    /// </summary>
    internal static string DirectoryName(string assetId)
        => OperatingSystem.IsWindows() ? assetId.Replace(':', '_') : assetId;
    /// <summary>
    /// Two hex characters of the id's digest, after its scheme (<c>rn1:</c>), so the cache is spread
    /// over 256 folders rather than gathered in one. The id's own first two characters, used before,
    /// were the scheme's and the same for every asset.
    /// </summary>
    private static string Bucket(string assetId)
    {
        int colon = assetId.IndexOf(':');
        string digest = colon >= 0 ? assetId[(colon + 1)..] : assetId;
        return digest.Length >= 2 ? digest[..2] : "00";
    }

    public Task<SpeechAsset?> TryGetAsync(string assetId, CancellationToken ct = default)
        => Task.Run(() =>
        {
            try
            {
                string dir = ReadDirectory(assetId);
                string meta = Path.Combine(dir, "asset.json");
                string pcm = Path.Combine(dir, "audio.pcm");
                // Both halves must exist. A metadata file without audio, or audio without metadata, is
                // a partial write and must be treated as a miss.
                if (!File.Exists(meta) || !File.Exists(pcm)) return null;
                var asset = JsonSerializer.Deserialize<SpeechAsset>(File.ReadAllText(meta), JsonOptions);
                if (asset is null) return null;
                long frames = new FileInfo(pcm).Length / Math.Max(1, asset.Format.BytesPerFrame);
                // The stored length must still agree with the file. If it does not, the cache is stale
                // or corrupt and must not be trusted to time a highlight.
                return frames == asset.FrameCount ? asset : null;
            }
            catch { return null; }
        }, ct);

    public Task StoreAsync(SpeechAsset asset, ReadOnlyMemory<byte> pcm, CancellationToken ct = default)
        => Task.Run(() =>
        {
            string dir = AssetDirectory(asset.Id);
            Directory.CreateDirectory(dir);
            // PCM first via a unique temp + rename, metadata last: the meta file is the commit
            // point, and TryGet's length check rejects anything torn. Unique temps keep concurrent
            // stores of the same asset from colliding mid-write.
            string pcmTemp = Path.Combine(dir, $"audio.{Guid.NewGuid():N}.tmp");
            string metaTemp = Path.Combine(dir, $"asset.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(pcmTemp, pcm.ToArray());
                File.Move(pcmTemp, Path.Combine(dir, "audio.pcm"), overwrite: true);
                File.WriteAllText(metaTemp, JsonSerializer.Serialize(asset, JsonOptions));
                File.Move(metaTemp, Path.Combine(dir, "asset.json"), overwrite: true);
            }
            finally
            {
                try { File.Delete(pcmTemp); } catch { }
                try { File.Delete(metaTemp); } catch { }
            }
        }, ct);

    public Task<ReadOnlyMemory<byte>?> TryLoadPcmAsync(string assetId, CancellationToken ct = default)
        => Task.Run<ReadOnlyMemory<byte>?>(() =>
        {
            try
            {
                // Validate against the metadata, as TryGet does: raw PCM whose length no longer
                // matches the asset must not be paired with that asset's timings.
                string dir = ReadDirectory(assetId);
                string meta = Path.Combine(dir, "asset.json");
                string path = Path.Combine(dir, "audio.pcm");
                if (!File.Exists(meta) || !File.Exists(path)) return null;
                var asset = JsonSerializer.Deserialize<SpeechAsset>(File.ReadAllText(meta), JsonOptions);
                if (asset is null) return null;
                var bytes = File.ReadAllBytes(path);
                long frames = bytes.Length / Math.Max(1, asset.Format.BytesPerFrame);
                // Not a ternary: byte[] converts implicitly to ReadOnlyMemory<byte>, which would
                // turn the null arm into a default (empty) memory instead of a null result.
                if (frames != asset.FrameCount || bytes.Length % Math.Max(1, asset.Format.BytesPerFrame) != 0) return null;
                if (asset.PcmHash is { } hash && CacheKey.Sha256Hex(bytes) != hash) return null;
                return bytes;
            }
            catch { return null; }
        }, ct);

    public Task InvalidateAsync(string documentContentHash, CancellationToken ct = default)
    {
        // Deliberately a no-op. Cache keys are content-addressed and fold in the segment's script
        // revision and spoken text, so an edited segment simply addresses a new asset and the old
        // one is orphaned, never reused. Assets carry no document hash to scope a deletion by, and
        // the previous behaviour — deleting every cached asset of every document on any edit —
        // forced a full re-synthesis for unrelated books. Orphan reclamation is a cache-GC concern,
        // not correctness. The coordinator still calls this (its contract test asserts the call).
        _ = documentContentHash;
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <summary>Total bytes held, for the settings panel's cache indicator.</summary>
    public long TotalBytes()
    {
        try
        {
            return Directory.Exists(_root)
                ? Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length)
                : 0;
        }
        catch { return 0; }
    }
}

/// <summary>Plans and reading positions on disk, keyed by document content hash.</summary>
public sealed class DiskPlanStore : IPlanStore
{
    private static readonly JsonSerializerOptions JsonOptions = CacheJson.Options(new FollowModeJsonConverter(), new JsonStringEnumConverter());

    private readonly string _root;

    public DiskPlanStore(string? root = null)
    {
        _root = root ?? Path.Combine(XdgPaths.Data, "plans");
        Directory.CreateDirectory(_root);
    }

    private string Dir(string hash) => Path.Combine(_root, hash);

    public Task<NarrationPlan?> TryGetPlanAsync(string documentContentHash, CancellationToken ct = default)
        => Task.Run(() => Read<NarrationPlan>(Path.Combine(Dir(documentContentHash), "plan.json")), ct);

    /// <remarks>
    /// <para>
    /// Written gzipped, under the same name: a plan is tens of megabytes of JSON for a long document
    /// and a small part of that compressed. <see cref="Read{T}"/> tells the two apart by gzip's magic
    /// bytes, so a plan written plain by an earlier version is still read; an earlier version reading
    /// a gzipped plan fails to parse it, which it treats as a miss, and plans again.
    /// </para>
    /// <para>
    /// Plans are written in the order they were given: an open stores its plan without waiting for
    /// the write, and a correction made soon after must not be overwritten by it finishing later.
    /// </para>
    /// </remarks>
    public Task StorePlanAsync(NarrationPlan plan, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        string path = Path.Combine(Dir(plan.Header.Extraction.DocumentContentHash), "plan.json");
        lock (_planWriteGate)
        {
            var previous = _planWrites;
            // Not given the token: a write cancelled before it started would let the next one run
            // beside the write still in progress before it.
            var write = Task.Run(async () =>
            {
                try { await previous.ConfigureAwait(false); }
                catch { /* the earlier write's failure was its caller's to see */ }
                ct.ThrowIfCancellationRequested();
                Write(path, plan, gzip: true);
            }, CancellationToken.None);
            _planWrites = write;
            return write;
        }
    }

    private readonly object _planWriteGate = new();
    private Task _planWrites = Task.CompletedTask;

    public Task<ReaderPosition?> TryGetPositionAsync(string documentContentHash, CancellationToken ct = default)
        => Task.Run(() => Read<ReaderPosition>(Path.Combine(Dir(documentContentHash), "position.json")), ct);

    public Task SavePositionAsync(ReaderPosition position, CancellationToken ct = default)
        => Task.Run(() => Write(Path.Combine(Dir(position.DocumentContentHash), "position.json"), position), ct);

    private static T? Read<T>(string path) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            // Streamed rather than read into one string: a long document's plan is tens of megabytes.
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            Span<byte> magic = stackalloc byte[2];
            int read = file.ReadAtLeast(magic, 2, throwOnEndOfStream: false);
            file.Position = 0;
            if (read == 2 && magic[0] == 0x1F && magic[1] == 0x8B)
            {
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                return JsonSerializer.Deserialize<T>(gzip, JsonOptions);
            }
            return JsonSerializer.Deserialize<T>(file, JsonOptions);
        }
        catch { return null; }   // a corrupt plan is a cache miss, not a startup failure
    }

    private static void Write<T>(string path, T value, bool gzip = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Unique temp: concurrent plan/position writes must not collide on a shared temp name.
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = File.Create(temp))
            {
                if (gzip)
                {
                    using var compressed = new GZipStream(file, CompressionLevel.Fastest);
                    JsonSerializer.Serialize(compressed, value, JsonOptions);
                }
                else
                {
                    JsonSerializer.Serialize(file, value, JsonOptions);
                }
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch { }
        }
    }
}

/// <summary>The API a language or vision model is reached through.</summary>
public enum LlmProvider
{
    /// <summary>Any server that speaks the OpenAI chat API: llama.cpp, Ollama, LM Studio, vLLM or a hosted one.</summary>
    OpenAiCompatible,

    /// <summary>Claude, through Anthropic's Messages API (or a gateway that speaks it).</summary>
    Anthropic,

    /// <summary>OpenAI's own API: the OpenAI-compatible client with OpenAI's address and a default model.</summary>
    OpenAi,

    /// <summary>No language model: chosen by the reader, so none is asked and none is missed.</summary>
    None,
}

/// <summary>Settings-side mirror of the interpreter's thinking policy (Infrastructure does not reference Inference).</summary>
public enum MathThinkingPolicy
{
    Off,
    EquationsOnly,
    Always,
}

/// <summary>
/// Reads <see cref="FollowMode"/> tolerantly. The two old following modes, <c>KeepVisible</c> and
/// <c>ReadingRail</c>, became one; a settings file or saved position naming either must still load
/// (as <see cref="FollowMode.Follow"/>) rather than fail and reset every preference to its default.
/// </summary>
public sealed class FollowModeJsonConverter : JsonConverter<FollowMode>
{
    public override FollowMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return reader.TryGetInt32(out int n) && n == 0 ? FollowMode.Off : FollowMode.Follow;
        string? name = reader.GetString();
        return string.Equals(name, nameof(FollowMode.Off), StringComparison.OrdinalIgnoreCase) ? FollowMode.Off : FollowMode.Follow;
    }

    public override void Write(Utf8JsonWriter writer, FollowMode value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

/// <summary>
/// A preference that could not be written while the application closed, kept for the next start
/// to tell the reader. Raised at closing, a failure reached only a window that was going away.
/// </summary>
/// <remarks>
/// Kept in the state directory (<see cref="XdgPaths.State"/>), not beside the settings, whose
/// directory is the one that just refused a write. Holds the failure's message only: no setting,
/// and so no API key, is ever written here.
/// </remarks>
public sealed class UnsavedPreferencesNote(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(XdgPaths.State, "unsaved-preferences.txt");

    /// <summary>Records why a preference was not saved. Never throws: the application is closing.</summary>
    public void Record(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, failure.Message);
        }
        catch (Exception) { /* nowhere left to say it: stderr has had it */ }
    }

    /// <summary>The reason recorded at the last closing, once; null when there is none.</summary>
    public string? Take()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            string reason = File.ReadAllText(_path).Trim();
            File.Delete(_path);
            return reason.Length == 0 ? "the reason was not recorded" : reason;
        }
        catch (Exception) { return null; }
    }
}
