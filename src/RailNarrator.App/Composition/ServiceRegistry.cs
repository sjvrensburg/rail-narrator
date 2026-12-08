using RailReader.Core.Services;
using RailReader.Renderer.Skia;
using RailNarrator.Audio;
using RailNarrator.Domain;
using RailNarrator.Infrastructure;
using RailNarrator.Inference;
using RailNarrator.Pdf;
using RailNarrator.Pdf.Annotations;
using RailNarrator.Speech;

namespace RailNarrator.App.Composition;

/// <summary>
/// The application's object graph, assembled once at startup and disposed on exit.
/// </summary>
/// <remarks>
/// <para>
/// A hand-written composition root rather than a container: the graph is small, every edge is a
/// decision worth being able to read, and a container would hide the one thing that matters here —
/// which provider is real, which is optional, and what happens when a model is missing.
/// </para>
/// <para>
/// Providers are registered only when they are implemented and configured. The UI offers exactly the
/// set that <see cref="SpeechProviderRegistry"/> holds, so there is no inert selector implying a
/// backend that cannot work.
/// </para>
/// </remarks>
public sealed class ServiceRegistry : IAsyncDisposable
{
    public required SettingsStore Settings { get; init; }

    /// <summary>A preference the last closing could not save, for the next start to say.</summary>
    public required UnsavedPreferencesNote UnsavedPreferences { get; init; }
    /// <summary>
    /// The settings the application started with. The Settings dialogue updates the reading
    /// preferences in it that apply at once; the engines were built from the rest, which change
    /// only with a restart.
    /// </summary>
    public required RailNarratorSettings CurrentSettings { get; set; }
    public required RailReaderExtractionSource Extraction { get; init; }

    /// <summary>Extraction through the on-disk snapshot cache. Use this to extract; <see cref="Extraction"/> for display.</summary>
    public required CachingExtractionSource CachedExtraction { get; init; }
    public required SpeechProviderRegistry SpeechProviders { get; init; }

    /// <summary>The engine the application speaks with: chosen in settings, else the first available.</summary>
    public required ITtsProvider SpeechProvider { get; init; }

    /// <summary>The saved voice for an engine: each keeps its own, so switching engines keeps both choices.</summary>
    public static string? VoiceFor(RailNarratorSettings settings, string providerId) => providerId switch
    {
        PhononTtsProvider.Id => settings.PhononVoiceId ?? PhononTtsProvider.DefaultVoice,
        "kokoro" => settings.KokoroVoiceId,
        OpenAiSpeechTtsProvider.Id => settings.OpenAiSpeechVoiceId is { Length: > 0 } chosen
                && OpenAiSpeechSettings.ParseVoices(settings.OpenAiSpeechVoices).Contains(chosen)
            ? chosen
            : OpenAiSpeechSettings.ParseVoices(settings.OpenAiSpeechVoices).FirstOrDefault(),
        _ => settings.ZonosSpeakerId,
    };

    /// <summary>
    /// "auto": Phonon when installed, else Kokoro (ADR-0009). "zonos3" is what the Settings
    /// dialogue saved for ZONOS3 before it used the provider's own id.
    /// </summary>
    /// <summary>The engine the settings name, "automatic" resolved as at start-up.</summary>
    public static string ResolveProviderId(RailNarratorSettings settings, SpeechProviderRegistry registry)
        => settings.SpeechProviderId switch
        {
            SpeechProviderIds.Auto or "" => registry.Get(SpeechProviderIds.Phonon) is not null ? SpeechProviderIds.Phonon : SpeechProviderIds.Kokoro,
            "zonos3" => SpeechProviderIds.Zonos,
            var id => id,
        };

    /// <summary>
    /// Phonon's library and model folder: the settings, else the library beside the application (the
    /// release archive ships it there) or the setup script's, and the setup script's model.
    /// </summary>
    public static (string Library, string Model) PhononPaths(RailNarratorSettings settings)
    {
        string installed = Path.Combine(XdgPaths.Data, "phonon");
        string beside = Path.Combine(AppContext.BaseDirectory, PhononTtsProvider.LibraryFileName);
        string library = settings.PhononLibraryPath ?? (File.Exists(beside) ? beside : Path.Combine(installed, PhononTtsProvider.LibraryFileName));
        // The same folder Models and endpoints ▸ Download Phonon fills (PhononModel), and tools/setup-phonon.sh.
        return (library, settings.PhononModelDirectory ?? PhononModel.DefaultDirectory);
    }
    public required IAudioOutputDevice AudioDevice { get; init; }
    public required AudioPlaybackEngine AudioEngine { get; init; }
    public required NarrationCoordinator Coordinator { get; init; }
    public required DiskSpeechAssetStore AssetStore { get; init; }
    public required DiskPlanStore PlanStore { get; init; }

    /// <summary>The reader's own annotations, kept by content hash in the data directory (ADR-0014).</summary>
    public required ReviewAnnotationStore ReviewAnnotations { get; init; }
    public required RecentDocumentsStore Recent { get; init; }
    public required ModelDownloader Models { get; init; }
    public required SidecarManager? Sidecar { get; init; }
    public required IMathVerbaliser? MathVerbaliser { get; init; }
    public required IMathTranscriber? MathTranscriber { get; init; }
    public required IMathInterpreter? MathInterpreter { get; init; }

    /// <summary>The formula model (ADR-0011) when it is installed and in use.</summary>
    public required PpFormulaNetRecogniser? FormulaModel { get; init; }

    /// <summary>
    /// Maths passages get their words during playback (a language model, or the formula model read
    /// by rule): the planner leaves them pending and Regenerate asks the resolver again.
    /// </summary>
    public required bool ResolvesMathsLate { get; init; }

    /// <summary>The word aligner, when word highlighting is on and its runtime is installed.</summary>
    public IForcedAligner? Aligner { get; init; }

    /// <summary>What resolves a maths passage just before it is spoken, when maths is interpreted during playback.</summary>
    public ISegmentResolver? SegmentResolver { get; init; }

    /// <summary>
    /// The engines for narrating a whole document to a file: the ones the reader hears, in the
    /// voice now chosen. They take one job at a time, so a narration and a reading share them.
    /// </summary>
    public NarrationEngines NarrationEngines(string? voiceId = null)
        => new(SpeechProvider, AssetStore, Aligner, SegmentResolver,
            Coordinator.Options with { VoiceId = voiceId ?? Coordinator.Options.VoiceId, PlaybackRate = 1.0 });

    /// <summary>The resolver that interprets maths during playback; it reports an endpoint that cannot be asked.</summary>
    public MathInterpretationResolver? MathResolver { get; init; }
    public required IReadOnlyList<string> StartupNotes { get; init; }

    /// <summary>The Kokoro provider when one is registered, for its device in the diagnostics.</summary>
    public required KokoroTtsProvider? Kokoro { get; init; }

    /// <summary>"Docling Heron (docling-layout-heron-int8.onnx)" from a backend's analyzer id.</summary>
    private static string LayoutModelName(string analyzerId)
    {
        int colon = analyzerId.IndexOf(':');
        string id = colon < 0 ? analyzerId : analyzerId[..colon];
        string file = colon < 0 ? "" : $" ({analyzerId[(colon + 1)..]})";
        return (id == LayoutModelResolver.Heron ? "Docling Heron" : id == LayoutModelResolver.PPDocLayoutV3 ? "PP-DocLayoutV3" : id) + file;
    }

    /// <summary>
    /// Kokoro on the GPU (ADR-0007): only with <c>KokoroAcceleration</c> Auto, the converted model
    /// installed and a WebGPU device found. The session hook is Core's, so Kokoro joins the one GPU
    /// binding per process that layout analysis uses. The provider still falls back to the CPU if the
    /// session will not build or a clip is not real audio.
    /// </summary>
    private static KokoroGpuOptions? KokoroGpu(RailNarratorSettings settings, List<string> notes)
    {
        if (settings.KokoroAcceleration != SpeechAcceleration.Auto) return null;
        string model = settings.KokoroGpuModelPath ?? Path.Combine(XdgPaths.Models, ModelManifest.KokoroWebGpu.FileName);
        if (!File.Exists(model)) return null;   // not installed: the CPU, as before, without a note
        var hook = RailReader.Core.Analysis.WebGpu.WebGpuAccelerator.TryBuildSessionHook();
        if (hook is null)
        {
            notes.Add("Kokoro runs on the CPU: no WebGPU device was found for the GPU model.");
            return null;
        }
        return new KokoroGpuOptions(model, hook, RailReader.Core.Analysis.WebGpu.WebGpuAccelerator.DeviceDescription);
    }

    /// <summary>Which layout analyzer extraction uses and on which device, for the side panel.</summary>
    public required string LayoutSummary { get; init; }

    /// <summary>Builds the object graph from persisted settings.</summary>
    public static ServiceRegistry Create()
    {
        XdgPaths.EnsureCreated();
        // Model files are hashed for the cache keys of their audio; unchanged, not again at every launch.
        FileDigests.UseMemo(Path.Combine(XdgPaths.Cache, "file-digests.tsv"));
        var settingsStore = new SettingsStore();
        var settings = settingsStore.Load();

        var notes = new List<string>();
        if (settingsStore.LastError is { } error) notes.Add(error);

        var extraction = new RailReaderExtractionSource();
        var backend = BuildBackend(settings, notes);
        extraction.WithBackend(backend);

        var assetStore = new DiskSpeechAssetStore();
        var planStore = new DiskPlanStore();
        var reviewAnnotations = new ReviewAnnotationStore(Path.Combine(XdgPaths.Data, "annotations"));
        var models = new ModelDownloader();

        // ---- speech --------------------------------------------------------------------
        var registry = new SpeechProviderRegistry();
        SidecarManager? sidecar = null;

        KokoroTtsProvider? kokoro = null;
        // The reader's own choice of file; else, when word timing is to come from the engine and
        // the export with durations is installed, that one; else the default export. The set-up
        // window asks the same question to know whether anything can speak.
        string kokoroModel = FirstRunSetup.KokoroModelPath(settings);
        if (File.Exists(kokoroModel))
        {
            kokoro = new KokoroTtsProvider(new KokoroProviderSettings(
                ModelPath: kokoroModel,
                VoicesDirectory: settings.KokoroVoicesDirectory,
                DefaultVoice: settings.KokoroVoiceId ?? "af_heart"),
                KokoroGpu(settings, notes));
            registry.Register(kokoro);
        }
        else
        {
            notes.Add($"Kokoro model not found at '{kokoroModel}'. Download it from Models and endpoints " +
                      $"({ModelManifest.KokoroFp16.HumanSize}, {ModelManifest.KokoroFp16.Licence}).");
        }

        // Phonon (ADR-0009), registered when its runtime and model are installed.
        var (phononLibrary, phononModel) = PhononPaths(settings);
        if (PhononTtsProvider.IsInstalled(phononLibrary, phononModel))
        {
            registry.Register(new PhononTtsProvider(new PhononProviderSettings(
                phononLibrary, phononModel, Threads: settings.PhononThreads)));
        }
        else if (settings.SpeechProviderId == PhononTtsProvider.Id)
        {
            // A release carries the runtime, so there the model is what is missing, and the menu fetches it.
            notes.Add(File.Exists(phononLibrary)
                ? $"Phonon is chosen but its model is not installed (looked in '{phononModel}'). Download it from Models and endpoints ▸ Download Phonon speech model."
                : $"Phonon is chosen but its runtime is not installed (looked for '{phononLibrary}'). A release of Rail Narrator carries it beside the application; a build from the source code makes it as {ProjectLinks.GettingStarted} describes.");
        }

        string zonosUrl = settings.ZonosBaseUrl ?? "http://127.0.0.1:19191";
        if (settings.ZonosSpeakerId is { Length: > 0 })
        {
            registry.Register(new ZonosHttpTtsProvider(new ZonosProviderSettings(
                BaseUrl: zonosUrl,
                SpeakerEmbeddingId: settings.ZonosSpeakerId,
                SpeakerCfgScale: settings.ZonosSpeakerCfgScale,
                LoudnessLufs: settings.ZonosLoudnessLufs)));
        }
        else
        {
            notes.Add("ZONOS3 is not configured. Set a speaker id to enable it; the sidecar must be running " +
                      $"and reachable at {zonosUrl}.");
        }

        // A speech server with OpenAI's /v1/audio/speech route, registered when it is configured.
        if (settings.HasOpenAiSpeech())
        {
            try
            {
                var openAiSpeech = new OpenAiSpeechTtsProvider(new OpenAiSpeechSettings(
                    settings.OpenAiSpeechBaseUrl!, settings.OpenAiSpeechModel!.Trim(),
                    OpenAiSpeechSettings.ParseVoices(settings.OpenAiSpeechVoices), settings.ResolveOpenAiSpeechApiKey(),
                    // With the joins smoothed the shaping trims, keeping 10 ms before the speech that its own trim would cut.
                    TrimLeadingSilence: ShapeFor(settings, OpenAiSpeechTtsProvider.Id) is not { RunInOrDefault.Ticks: > 0 }));
                registry.Register(openAiSpeech);
                notes.Add($"Speech server: each passage is sent to {settings.OpenAiSpeechBaseUrl!.Trim()} to be spoken by '{settings.OpenAiSpeechModel!.Trim()}' when that engine is chosen.");
            }
            catch (ArgumentException ex)
            {
                notes.Add($"The speech server is not used: {ex.Message}");
            }
        }
        else if (settings.SpeechProviderId == SpeechProviderIds.OpenAiSpeech)
        {
            notes.Add("The speech server is chosen but not configured: set its address, model and a voice in Settings ▸ Speech.");
        }

        if (registry.RegisteredIds.Count == 0)
            notes.Add("No speech provider is available. Narration is disabled until one is configured.");

        // ---- audio ---------------------------------------------------------------------
        IAudioOutputDevice audioDevice = new PortAudioOutputDevice();
        if (audioDevice.Enumerate().Count == 0)
            notes.Add("No audio output device was found. Playback will not be audible; " +
                      "extraction and planning still work.");

        var audioEngine = new AudioPlaybackEngine(audioDevice, new AudioEngineOptions(
            DeviceId: settings.AudioDeviceId));

        // ---- maths ---------------------------------------------------------------------
        IMathVerbaliser? verbaliser = null;
        IMathTranscriber? transcriber = null;
        IMathInterpreter? interpreter = null;
        ISegmentResolver? segmentResolver = null;
        var mathThinking = settings.EffectiveMathThinking switch
        {
            MathThinkingPolicy.Off => MathThinking.Off,
            MathThinkingPolicy.Always => MathThinking.Always,
            _ => MathThinking.EquationsOnly,
        };

        // The formula model (ADR-0011): a display equation's image to LaTeX, in-process. Used when
        // its two files are installed; never fetched from here.
        PpFormulaNetRecogniser? formulas = null;
        var formulaFiles = new FormulaModelFiles(
            settings.FormulaModelPath ?? Path.Combine(XdgPaths.Models, ModelManifest.FormulaModel.FileName),
            settings.FormulaModelConfigPath ?? Path.Combine(XdgPaths.Models, ModelManifest.FormulaModelConfig.FileName));
        if (settings.UseFormulaModel && formulaFiles.Exist)
            formulas = new PpFormulaNetRecogniser(formulaFiles);
        else if (settings.UseFormulaModel && (settings.FormulaModelPath is not null || settings.MathLlmEvidence == MathEvidence.Formula))
            notes.Add($"The formula model is not installed (looked for '{formulaFiles.ModelPath}' and '{formulaFiles.ConfigPath}'), " +
                      "so the language model is sent the page image. Download it from Models and endpoints " +
                      $"({ModelManifest.FormulaModel.HumanSize}, {ModelManifest.FormulaModel.Licence}).");
        IMathReader? formulaReader = formulas is null ? null : new FormulaMathReader();
        var evidence = formulas is null ? MathEvidence.Image : settings.MathLlmEvidence;
        string sent = evidence switch
        {
            MathEvidence.Formula => "as the formula model's LaTeX for a display equation and the text around it, without the page image",
            MathEvidence.Both => "as a page image, with the formula model's LaTeX for a display equation and the text around it",
            _ => "as a page image with the text around it",
        };

        if (settings.MathLlmProvider == LlmProvider.Anthropic)
        {
            // Claude: choosing it is the configuration. The address is optional (a gateway), the
            // model defaults, and without a key here the SDK looks for one itself.
            var claude = new ClaudeEndpointSettings(settings.MathLlmModel, settings.ResolveMathApiKey(), settings.MathLlmBaseUrl);
            verbaliser = new ClaudeMathVerbaliser(claude);
            var claudeInterpreter = new ClaudeMathInterpreter(claude, thinking: mathThinking);
            interpreter = claudeInterpreter;
            segmentResolver = new MathInterpretationResolver(interpreter, extraction, new DiskTextCache(),
                PlannerOptionsFor(settings, interpret: true), reader: claudeInterpreter,
                formulas: formulas, formulaReader: formulaReader, evidence: evidence);
            notes.Add($"Maths is interpreted by Claude ({claude.EffectiveModel}): each passage with maths is sent to {claude.Address} {sent}.");
        }
        else if (settings.MathLlmProvider == LlmProvider.OpenAi
                 || (settings.MathLlmProvider == LlmProvider.OpenAiCompatible
                     && !string.IsNullOrWhiteSpace(settings.MathLlmBaseUrl) && !string.IsNullOrWhiteSpace(settings.MathLlmModel)))
        {
            // OpenAI's own API: like Claude, choosing it is the configuration (its address, a default
            // model, and OPENAI_API_KEY when no key is given here).
            bool openAi = settings.MathLlmProvider == LlmProvider.OpenAi;
            string address = openAi ? OpenAiPlatform.AddressOr(settings.MathLlmBaseUrl) : settings.MathLlmBaseUrl!;
            string model = openAi ? OpenAiPlatform.ModelOr(settings.MathLlmModel) : settings.MathLlmModel!;
            verbaliser = new OpenAiCompatibleMathVerbaliser(new MathEndpointSettings(address, model, settings.ResolveMathApiKey(), OpenAiFields: openAi));
            // Interpretation: the same endpoint, sent the page image of each passage when it accepts
            // images. A reasoning model spends tokens thinking before it answers, hence the budget;
            // OpenAI's counts its reasoning in it, so it gets Claude's.
            interpreter = new OpenAiCompatibleMathInterpreter(new MathEndpointSettings(
                address, model, settings.ResolveMathApiKey(),
                Temperature: 0.2, MaxTokens: openAi || OpenAiPlatform.Is(address) ? 16000 : 4000, MaxRetries: 1, RequestTimeout: TimeSpan.FromMinutes(3),
                OpenAiFields: openAi),
                thinking: mathThinking);
            // A refused interpretation is read mechanically from the same model's transcription of
            // the passage image, rather than from the garbled text layer.
            segmentResolver = new MathInterpretationResolver(interpreter, extraction, new DiskTextCache(),
                PlannerOptionsFor(settings, interpret: true), reader: (IMathReader)interpreter,
                formulas: formulas, formulaReader: formulaReader, evidence: evidence);
            if (openAi)
                notes.Add($"Maths is interpreted by OpenAI ({model}): each passage with maths is sent to " +
                          $"{(Uri.TryCreate(address, UriKind.Absolute, out var host) ? host.Host : address)} {sent}.");
            else if (formulas is not null)
                notes.Add($"Each passage with maths is sent to the language model {sent}.");
        }
        else if (formulas is not null)
        {
            // No language model, but the formula model: a display equation is transcribed during
            // playback and read by rule; a sentence with maths keeps its printed reading.
            segmentResolver = new MathInterpretationResolver(null, extraction, new DiskTextCache(),
                PlannerOptionsFor(settings, interpret: true), formulas: formulas, formulaReader: formulaReader);
            notes.Add("No LLM is configured for maths. Display equations are read by rule from the formula model's " +
                      "transcription (the notation, not its meaning) and sentences with maths are read as printed; choose a " +
                      "language model in Settings ▸ Maths to have them interpreted.");
        }
        else
        {
            notes.Add("No LLM is configured for maths. Sentences with maths are read as printed and equations are " +
                      "announced as unreadable; choose a language model in Settings ▸ Maths (Claude, OpenAI, or a server of " +
                      "your own that speaks OpenAI's API, ideally one that accepts images) to have them interpreted.");
        }

        if (settings.VlmProvider == LlmProvider.Anthropic)
        {
            transcriber = new VlmMathTranscriber(new RailReader.Core.Vlm.Anthropic.AnthropicVlmClient(),
                new VlmEndpointConfig(ClaudeEndpointSettings.NormaliseAddress(settings.VlmBaseUrl), string.IsNullOrWhiteSpace(settings.VlmModel) ? ClaudeEndpointSettings.DefaultModel : settings.VlmModel,
                    settings.ResolveVlmApiKey()) { Provider = RailReader.Core.Models.VlmProvider.Anthropic },
                extraction);
        }
        else if (settings.VlmProvider == LlmProvider.OpenAi
                 || (settings.VlmProvider == LlmProvider.OpenAiCompatible
                     && !string.IsNullOrWhiteSpace(settings.VlmBaseUrl) && !string.IsNullOrWhiteSpace(settings.VlmModel)))
        {
            // Core's client goes through OpenAI's SDK, which already sends OpenAI's current fields.
            bool openAi = settings.VlmProvider == LlmProvider.OpenAi;
            var vlm = new RailReader.Core.Vlm.OpenAI.OpenAIVlmClient();
            transcriber = new VlmMathTranscriber(vlm,
                new VlmEndpointConfig(openAi ? OpenAiPlatform.AddressOr(settings.VlmBaseUrl) : settings.VlmBaseUrl!,
                    openAi ? OpenAiPlatform.ModelOr(settings.VlmModel) : settings.VlmModel!, settings.ResolveVlmApiKey()),
                extraction);
        }
        else if (formulas is not null)
        {
            // The older reading modes transcribe an equation before reading it: with no vision
            // model configured, the formula model is the transcriber.
            transcriber = new FormulaModelTranscriber(formulas);
        }

        // The word aligner (ADR-0018): Cohere's alignment heads, in process, when their files are
        // installed; the MFA environment otherwise.
        string alignmentRoot = Path.Combine(XdgPaths.Data, "alignment");
        string alignmentModel = Path.Combine(XdgPaths.Models, CohereForcedAligner.DirectoryName);
        bool alignsInProcess = settings.WordHighlighting && CohereForcedAligner.IsInstalled(alignmentModel);
        IForcedAligner? aligner = alignsInProcess ? new CohereForcedAligner(new CohereAlignerSettings(alignmentModel))
            : settings.WordHighlighting ? new MfaForcedAligner(new MfaAlignerSettings(
            settings.AlignerExecutable(),
            settings.MfaDictionaryPath ?? Path.Combine(alignmentRoot, "models", "dictionary", "english_uk_mfa.dict"),
            settings.MfaAcousticModelPath ?? Path.Combine(alignmentRoot, "models", "acoustic", "english_mfa.zip"),
            Path.Combine(XdgPaths.Cache, "alignment"), settings.MfaRuntimeRevision,
            G2pModelPath: settings.MfaG2pModelPath ?? Path.Combine(alignmentRoot, "models", "g2p", "english_uk_mfa.zip"))) : null;
        if (alignsInProcess)
            notes.Add(settings.WordTiming == WordTimingSource.Engine
                ? "Word highlighting uses the speech engine's own word timing; a passage it cannot time goes to the word alignment model."
                : "Word highlighting uses the word alignment model, and the speech engine's own word timing until its timing arrives.");
        else if (aligner is not null)
            notes.Add((settings.WordTiming == WordTimingSource.Engine
                          ? "Word highlighting uses the speech engine's own word timing; a passage it cannot time goes to the local aligner when one is installed. "
                          : "Word highlighting uses the local aligner when it is installed, and the speech engine's own word timing otherwise. ") +
                      $"The aligner is optional, Linux only and installed from the source code: {ProjectLinks.WordHighlighting}");

        // The configured provider, or a fake that reports unavailability. The coordinator and the
        // voice list both use this one.
        var speechProvider = SelectProvider(registry, ResolveProviderId(settings, registry), notes);
        // Loudness and joins, for whichever engine it is (ADR-0017); not wrapped when neither applies.
        if (ShapeFor(settings, speechProvider.ProviderId) is { } shape) speechProvider = new ShapedTtsProvider(speechProvider, shape);
        var coordinator = new NarrationCoordinator(
            speechProvider,
            audioEngine,
            assetStore,
            options: new NarrationCoordinatorOptions(
                LookaheadSegments: settings.LookaheadSegments,
                LookaheadSeconds: settings.LookaheadSeconds,
                VoiceId: VoiceFor(settings, speechProvider.ProviderId),
                PlaybackRate: settings.PlaybackRate,
                FollowMode: settings.FollowMode,
                RequestTimings: settings.WordHighlighting,
                WordTiming: settings.WordTiming,
                // A hosted service answers several passages at once; a local model serving one
                // request at a time would only queue them, and slow the passage being waited for.
                // By the address, not the provider: a hosted model reached as OpenAI-compatible
                // was asked one passage at a time, and fell behind the reading.
                InterpretConcurrency: EndpointLocality.MathsConcurrency(settings.MathLlmProvider, settings.MathLlmBaseUrl)),
            aligner: aligner,
            resolver: segmentResolver);
        if (PreparationLog.FromEnvironment() is { } preparationLog) coordinator.PreparationTrace += preparationLog.Write;

        return new ServiceRegistry
        {
            Recent = new RecentDocumentsStore(),
            Settings = settingsStore,
            UnsavedPreferences = new UnsavedPreferencesNote(),
            CurrentSettings = settings,
            Extraction = extraction,
            CachedExtraction = new CachingExtractionSource(
                extraction,
                backendFingerprint: ExtractionBackendFingerprint(settings, backend.ResolvedDevice),
                // A snapshot made after the layout GPU fell back to the CPU is not what the cache
                // key (device=webgpu) names, so it is not stored.
                isDegraded: () => extraction.OcrStartupError is not null || extraction.LayoutDeviceFellBack),
            SpeechProviders = registry,
            SpeechProvider = speechProvider,
            AudioDevice = audioDevice,
            AudioEngine = audioEngine,
            Coordinator = coordinator,
            AssetStore = assetStore,
            PlanStore = planStore,
            ReviewAnnotations = reviewAnnotations,
            Models = models,
            Sidecar = sidecar,
            MathVerbaliser = verbaliser,
            MathTranscriber = transcriber,
            MathInterpreter = interpreter,
            FormulaModel = formulas,
            ResolvesMathsLate = segmentResolver is not null,
            MathResolver = segmentResolver as MathInterpretationResolver,
            Aligner = aligner,
            SegmentResolver = segmentResolver,
            StartupNotes = notes,
            Kokoro = kokoro,
            LayoutSummary = backend.Capabilities.Classes.Count > 0
                ? $"{LayoutModelName(backend.AnalyzerId)} on {backend.ResolvedDevice.Description}"
                : "model-free (no layout model)",
        };
    }

    /// <summary>
    /// Identifies what shapes extraction but <see cref="ExtractionOptions"/> does not carry — the
    /// extractor and Core assembly versions, the layout model file an analyser id resolves to and
    /// the device it runs on — so replacing any of them does not reuse snapshots made by the old one.
    /// </summary>
    /// <remarks>
    /// The device is in the key because CPU and GPU snapshots are equivalent but not identical: on a
    /// 24-page chapter, blocks, roles and reading sequence matched while geometry differed by up to
    /// 0.02 pt (ADR-0006). A cached snapshot is meant to be what this configuration produces.
    /// </remarks>
    private static string ExtractionBackendFingerprint(RailNarratorSettings settings, LayoutDevice device)
    {
        // The extractor and the RailReaderCore packages it runs: upgrading either can change a
        // snapshot without anyone remembering to bump ExtractorVersions.Current.
        var pdfAssembly = typeof(RailReaderExtractionSource).Assembly;
        string code = string.Join(";", new[] { pdfAssembly.GetName() }
            .Concat(pdfAssembly.GetReferencedAssemblies().Where(a => a.Name?.StartsWith("RailReader", StringComparison.Ordinal) == true))
            .Select(a => $"{a.Name}/{a.Version}")
            .OrderBy(s => s, StringComparer.Ordinal));

        if (ResolveLayoutModel(settings) is not { } model) return code;
        // The file that actually runs: Heron's FP32 export on a GPU, its INT8 one on the CPU.
        string path = device.IsGpu && model.GpuModelPath is { } gpu ? gpu : model.CpuModelPath;
        var info = new FileInfo(path);
        return code + "|" + model.Id + "|" + (info.Exists ? $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : path)
            + "|device=" + device.Id;
    }

    /// <summary>Builds a planner from the current settings.</summary>
    public NarrationPlanner CreatePlanner()
    {
        var settings = CurrentSettings;
        MathScriptResolver? resolver = MathTranscriber is { } t
            ? new MathScriptResolver(Extraction, t)
            : null;

        return new NarrationPlanner(
            MathVerbaliser,
            resolver,
            PlannerOptionsFor(settings, interpret: ResolvesMathsLate),
            localMathReader: LocalMathReader.Reader);
    }

    private static NarrationPlannerOptions PlannerOptionsFor(RailNarratorSettings settings, bool interpret)
        => new(
            Language: "en-GB",
            MathMode: settings.MathMode,
            MathFallback: settings.MathFallback,
            PronunciationDictionary: settings.PronunciationDictionary,
            InterpretMaths: interpret);

    /// <summary>Builds a reading-unit builder from the current settings.</summary>
    public ReadingUnitBuilder CreateUnitBuilder(IReadOnlyList<MathsRegionOverride>? overrides = null)
        => new(new ReadingUnitBuilderOptions(
            CurrentSettings.Filters,
            PronunciationDictionary: CurrentSettings.PronunciationDictionary,
            Overrides: overrides));

    /// <summary>Builds the extraction request for a document under the current settings.</summary>
    public ExtractionRequest CreateExtractionRequest(string filePath, IReadOnlyList<int>? pages = null)
        => new(filePath, null, pages, BuildExtractionOptions(CurrentSettings), CurrentSettings.Filters);

    public static ExtractionOptions BuildExtractionOptions(RailNarratorSettings settings)
        => new(
            // The analyzer actually used, not the one named in settings: a discovered layout model
            // must change the extraction's identity, or its cached model-free snapshots are reused.
            ResolveLayoutModel(settings)?.Id ?? "text-layout",
            settings.Ocr,
            AnalysisRenderSize: settings.Ocr == OcrPolicy.Off ? 1024 : 1920,
            DeskewLines: false,
            ExtractorVersions.Current);

    /// <summary>
    /// The layout model to use and its files: Docling Heron when installed, else PP-DocLayoutV3,
    /// unless the <c>LayoutAnalyzer</c> setting names one (block roles are what let narration skip
    /// page furniture, footnotes, references, figures and table cells, and recognise formulas).
    /// Never fetched implicitly. See <see cref="LayoutModelResolver"/> and ADR-0008.
    /// </summary>
    public static LayoutModelChoice? ResolveLayoutModel(RailNarratorSettings settings)
        => LayoutModelResolver.Resolve(settings.LayoutAnalyzer, settings.LayoutModelPath);

    private static ExtractionBackend BuildBackend(RailNarratorSettings settings, List<string> notes)
    {
        // OCR is available out of the box: RailReader.Core.Ocr.RapidOcr ships PP-OCRv5 Latin models
        // beside the application. If they cannot be located, extraction continues and the missing
        // models are reported rather than a scan silently producing nothing.
        Func<IOcrService>? ocrFactory = settings.Ocr == OcrPolicy.Off
            ? null
            : () => new RailReader.Core.Ocr.RapidOcr.RapidOcrService();

        if (ResolveLayoutModel(settings) is { } model)
        {
            string modelPath = model.CpuModelPath;
            try
            {
                var architecture = model.Id == LayoutModelResolver.Heron
                    ? RailReader.Core.Models.LayoutModelArchitecture.Heron
                    : RailReader.Core.Models.LayoutModelArchitecture.PPDocLayoutV3;
                var backend = ExtractionBackend.OnnxLayout(
                    new LayoutModelFiles(architecture, model.Id, model.GpuModelPath, model.CpuModelPath),
                    ocrFactory, settings.LayoutAcceleration);
                if (backend.ResolvedDevice.FallbackReason is { } reason)
                    notes.Add($"Layout analysis runs on the CPU because {reason}. It is slower there but gives the same reading.");
                return backend;
            }
            catch (Exception ex)
            {
                notes.Add($"The layout model at '{modelPath}' could not be loaded ({ex.Message}); using the model-free analyzer.");
                return ExtractionBackend.ModelFree(ocrFactory);
            }
        }

        notes.Add("No layout model is installed, so every block is treated as plain text: headers, footnotes, " +
                  "references and tables cannot be told apart from prose. Models and endpoints > Download layout model " +
                  $"(Docling Heron, {ModelManifest.LayoutHeronInt8.HumanSize}) enables them.");
        return ExtractionBackend.ModelFree(ocrFactory);
    }

    /// <summary>How an engine's clips are shaped by the reader's settings, or null for not at all.</summary>
    /// <summary>
    /// The engine start-up will speak with: the one the settings name ("automatic" resolved), else,
    /// when that one is not registered, the first that is (as <see cref="SelectProvider"/> falls back).
    /// </summary>
    public static string SpeakingProviderId(RailNarratorSettings settings, SpeechProviderRegistry registry)
    {
        string preferred = ResolveProviderId(settings, registry);
        return registry.Get(preferred) is not null ? preferred : registry.RegisteredIds.FirstOrDefault() ?? preferred;
    }

    public static ClipShape? ShapeFor(RailNarratorSettings settings, string providerId)
        => ClipShape.For(settings.EvenLoudness, settings.SmoothJoins, settings.PauseBetweenPassagesMs, providerId);

    private static ITtsProvider SelectProvider(SpeechProviderRegistry registry, string preferredId, List<string> notes)
    {
        var provider = registry.Get(preferredId);
        if (provider is not null) return provider;
        var fallback = registry.RegisteredIds.Select(registry.Get).FirstOrDefault(p => p is not null);   // as SpeakingProviderId
        if (fallback is not null)
        {
            notes.Add($"Speech provider '{preferredId}' is not configured; using '{fallback.ProviderId}' instead.");
            return fallback;
        }
        // Nothing is installed. Report it as an unavailable provider so the UI explains the situation
        // instead of offering a control that does nothing.
        notes.Add("No speech provider could be selected.");
        return new FakeTtsProvider(new FakeTtsOptions(
            ProviderId: preferredId, UnavailableReason: "No voice is installed. Help ▸ Set up Rail Narrator… installs one."));
    }

    public async ValueTask DisposeAsync()
    {
        // ConfigureAwait(false) throughout: this is awaited at exit from the UI thread, and a
        // continuation that needs that thread back would wait on the very call that is blocking it.
        await Coordinator.DisposeAsync().ConfigureAwait(false);
        // Not the coordinator's to close: a narration job's coordinator shares it and ends first.
        (Aligner as IDisposable)?.Dispose();
        await AudioEngine.DisposeAsync().ConfigureAwait(false);
        AudioDevice.Dispose();
        if (Sidecar is not null) await Sidecar.DisposeAsync().ConfigureAwait(false);
        if (MathVerbaliser is IDisposable disposableVerbaliser) disposableVerbaliser.Dispose();
        FormulaModel?.Dispose();
        Extraction.Dispose();
        Models.Dispose();
        foreach (string id in SpeechProviders.RegisteredIds)
            if (SpeechProviders.Get(id) is { } provider) await provider.DisposeAsync().ConfigureAwait(false);
    }
}
