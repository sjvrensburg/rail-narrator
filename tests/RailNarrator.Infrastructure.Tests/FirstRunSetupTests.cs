using System.Net;
using RailNarrator.Domain;
using RailNarrator.Infrastructure;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

/// <summary>
/// The decisions behind the set-up window: when it is offered, what each choice downloads and
/// which settings it changes. The window itself only shows these.
/// </summary>
public sealed class FirstRunSetupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rn-setup-" + Guid.NewGuid().ToString("N"));
    private readonly string _models, _phonon, _library;

    public FirstRunSetupTests()
    {
        _models = Path.Combine(_root, "models");
        _phonon = Path.Combine(_root, "phonon", "phonon-31m-en");
        _library = Path.Combine(_root, "app", "libptts_ffi.so");
        Directory.CreateDirectory(_models);
        Directory.CreateDirectory(Path.GetDirectoryName(_library)!);
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private SetupState Read(RailNarratorSettings? settings = null)
        => FirstRunSetup.Read(settings ?? RailNarratorSettings.Default, _library, _phonon, _models, [_models]);

    private void Install(ModelAsset asset) => File.WriteAllText(Path.Combine(_models, asset.FileName), "x");

    private void InstallPhononModel()
    {
        Directory.CreateDirectory(Path.Combine(_phonon, "voices"));
        foreach (var asset in PhononModel.Assets) File.WriteAllText(Path.Combine(_phonon, asset.FileName), "x");
        PhononModel.WriteVoiceIndex(_phonon);
    }

    [Fact]
    public void ANewProfile_IsOfferedSetUp_UntilTheReaderSaysNo()
    {
        var state = Read();

        Assert.False(state.HasVoice);
        Assert.True(FirstRunSetup.ShouldOffer(RailNarratorSettings.Default, state));
        Assert.False(FirstRunSetup.ShouldOffer(RailNarratorSettings.Default with { SkipSetup = true }, state));
        // A test that drives the window starts without it.
        Assert.False(FirstRunSetup.ShouldOffer(RailNarratorSettings.Default, state, skipVariable: "1"));
        Assert.True(FirstRunSetup.ShouldOffer(RailNarratorSettings.Default, state, skipVariable: ""));
    }

    [Fact]
    public void AnyVoice_EndsTheOffer_WhateverElseIsMissing()
    {
        Install(ModelManifest.KokoroFp16);
        var kokoro = Read();
        Assert.True(kokoro.HasVoice);
        Assert.False(kokoro.LayoutModel);
        Assert.False(FirstRunSetup.ShouldOffer(RailNarratorSettings.Default, kokoro));

        var zonos = RailNarratorSettings.Default with { ZonosSpeakerId = "default_b78b" };
        File.Delete(Path.Combine(_models, ModelManifest.KokoroFp16.FileName));
        Assert.False(FirstRunSetup.ShouldOffer(zonos, Read(zonos)));

        var server = RailNarratorSettings.Default with
        {
            OpenAiSpeechBaseUrl = "http://127.0.0.1:19191/v1", OpenAiSpeechModel = "zonos3", OpenAiSpeechVoices = "default_b78b",
        };
        Assert.False(FirstRunSetup.ShouldOffer(server, Read(server)));
    }

    [Fact]
    public void PhononSpeaks_OnlyWithItsRuntimeAndItsModel()
    {
        InstallPhononModel();
        Assert.True(Read().PhononModel);
        Assert.False(Read().HasVoice);   // a source build without the library: the model alone says nothing

        File.WriteAllText(_library, "x");
        Assert.True(Read().PhononUsable);
        Assert.True(Read().HasVoice);
    }

    [Fact]
    public void KokoroWithDurationsAlone_IsAVoice_OnlyWhenTimingComesFromTheEngine()
    {
        Install(ModelManifest.KokoroTimed);

        Assert.False(Read().KokoroUsable);   // the default export is what these settings start, and it is not there
        var engine = RailNarratorSettings.Default with { WordTiming = WordTimingSource.Engine };
        Assert.True(Read(engine).KokoroUsable);
        Assert.EndsWith(ModelManifest.KokoroTimed.FileName, FirstRunSetup.KokoroModelPath(engine, _models));

        // The reader's own file wins over both.
        string own = Path.Combine(_root, "my-kokoro.onnx");
        Assert.Equal(own, FirstRunSetup.KokoroModelPath(engine with { KokoroModelPath = own }, _models));
    }

    [Fact]
    public void TheRecommendedChoices_ArePhononWhereItCanRun_AndTheLayoutModel()
    {
        var bare = FirstRunSetup.Recommended(Read());
        Assert.Equal(SetupVoice.Kokoro, bare.Voice);   // no Phonon runtime here
        Assert.True(bare.LayoutModel);
        Assert.False(bare.FormulaModel);   // 594 MB is the reader's to choose

        File.WriteAllText(_library, "x");
        Assert.Equal(SetupVoice.Phonon, FirstRunSetup.Recommended(Read()).Voice);

        InstallPhononModel();
        Install(ModelManifest.LayoutHeronInt8);
        var settled = FirstRunSetup.Recommended(Read());
        Assert.Equal(SetupVoice.None, settled.Voice);   // a voice in use is not replaced unasked
        Assert.False(settled.LayoutModel);
    }

    [Fact]
    public void Downloads_ListOnlyWhatIsMissing_WithSizeLicenceAndSource()
    {
        File.WriteAllText(_library, "x");
        var everything = new SetupChoices(SetupVoice.Phonon, KokoroWordTiming: true, LayoutModel: true, FormulaModel: true);

        var downloads = FirstRunSetup.Downloads(everything, Read());

        Assert.Equal(3, downloads.Count);
        Assert.True(downloads[0].Phonon);
        Assert.Equal(PhononModel.TotalBytes, downloads[0].Bytes);
        Assert.Equal("huggingface.co", downloads[0].Host);
        Assert.Equal([ModelManifest.LayoutHeronInt8], downloads[1].Assets);
        // The formula model's vocabulary comes first: the model cannot be used without it.
        Assert.Equal([ModelManifest.FormulaModelConfig, ModelManifest.FormulaModel], downloads[2].Assets);
        Assert.Equal(ModelManifest.FormulaModelConfig.Bytes + ModelManifest.FormulaModel.Bytes, downloads[2].Bytes);
        Assert.All(downloads, d => Assert.False(string.IsNullOrWhiteSpace(d.Licence)));

        InstallPhononModel();
        Install(ModelManifest.LayoutHeronInt8);
        Install(ModelManifest.FormulaModel);
        Install(ModelManifest.FormulaModelConfig);
        Assert.Empty(FirstRunSetup.Downloads(everything, Read()));
    }

    [Fact]
    public void Kokoro_DownloadsItsWordTimingExportToo_WhenAsked()
    {
        var withTiming = new SetupChoices(SetupVoice.Kokoro, KokoroWordTiming: true, LayoutModel: false, FormulaModel: false);

        Assert.Equal([ModelManifest.KokoroFp16, ModelManifest.KokoroTimed],
            FirstRunSetup.Downloads(withTiming, Read()).SelectMany(d => d.Assets));
        Assert.Equal([ModelManifest.KokoroFp16],
            FirstRunSetup.Downloads(withTiming with { KokoroWordTiming = false }, Read()).SelectMany(d => d.Assets));

        Install(ModelManifest.KokoroFp16);
        Assert.Equal([ModelManifest.KokoroTimed], FirstRunSetup.Downloads(withTiming, Read()).SelectMany(d => d.Assets));
    }

    [Fact]
    public void PhononWithoutItsRuntime_DownloadsNothing()
    {
        var phonon = new SetupChoices(SetupVoice.Phonon, KokoroWordTiming: false, LayoutModel: false, FormulaModel: false);

        Assert.Empty(FirstRunSetup.Downloads(phonon, Read()));   // 71 MB that nothing here could run
    }

    [Fact]
    public void AChoiceOfVoice_NamesItsEngine_AndKokoroWithDurationsTimesItsOwnWords()
    {
        var settings = RailNarratorSettings.Default;

        var phonon = FirstRunSetup.Apply(settings, new SetupChoices(SetupVoice.Phonon, true, false, false), "phonon", "kokoro");
        Assert.Equal("phonon", phonon.SpeechProviderId);
        Assert.Equal(WordTimingSource.Aligner, phonon.WordTiming);   // Kokoro's tick is not Phonon's business

        var kokoro = FirstRunSetup.Apply(settings, new SetupChoices(SetupVoice.Kokoro, true, false, false), "phonon", "kokoro");
        Assert.Equal("kokoro", kokoro.SpeechProviderId);
        Assert.Equal(WordTimingSource.Engine, kokoro.WordTiming);

        var plain = FirstRunSetup.Apply(settings, new SetupChoices(SetupVoice.Kokoro, false, false, false), "phonon", "kokoro");
        Assert.Equal(WordTimingSource.Aligner, plain.WordTiming);

        Assert.Same(settings, FirstRunSetup.Apply(settings, new SetupChoices(SetupVoice.None, true, true, true), "phonon", "kokoro"));
    }

    [Fact]
    public void ALanguageModelIsChosen_ByClaudeOrOpenAi_OrByAnAddressAndAModel()
    {
        var server = RailNarratorSettings.Default with { MathLlmProvider = LlmProvider.OpenAiCompatible };
        Assert.True(FirstRunSetup.HasMathsModel(RailNarratorSettings.Default with { MathLlmProvider = LlmProvider.Anthropic }));
        Assert.True(FirstRunSetup.HasMathsModel(RailNarratorSettings.Default with { MathLlmProvider = LlmProvider.OpenAi }));
        Assert.False(FirstRunSetup.HasMathsModel(RailNarratorSettings.Default with { MathLlmProvider = LlmProvider.None }));
        Assert.False(FirstRunSetup.HasMathsModel(server));
        Assert.False(FirstRunSetup.HasMathsModel(server with { MathLlmBaseUrl = "http://127.0.0.1:8088/v1" }));
        Assert.True(FirstRunSetup.HasMathsModel(server with { MathLlmBaseUrl = "http://127.0.0.1:8088/v1", MathLlmModel = "m" }));
    }

    [Fact]
    public void ANewInstallation_ReadsMathsWithClaude_WhileASavedChoiceStands()
    {
        // The maintainer's decision of 30 November 2026: a hosted service by default.
        Assert.Equal(LlmProvider.Anthropic, RailNarratorSettings.Default.MathLlmProvider);
        Assert.True(FirstRunSetup.HasMathsModel(RailNarratorSettings.Default));

        // A settings file written before keeps its service: the value is stored, not defaulted.
        string path = Path.Combine(Path.GetTempPath(), $"rn-settings-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """{"MathLlmProvider":"OpenAiCompatible","MathLlmBaseUrl":"http://127.0.0.1:8080/v1","MathLlmModel":"m"}""");
            Assert.Equal(LlmProvider.OpenAiCompatible, new SettingsStore(path).Load().MathLlmProvider);
            File.WriteAllText(path, """{"MathLlmProvider":"None"}""");
            Assert.Equal(LlmProvider.None, new SettingsStore(path).Load().MathLlmProvider);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OpenAisKey_IsLookedForInItsOwnVariable_OnlyWhenNoneIsGiven()
    {
        string? before = Environment.GetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable);
        try
        {
            Environment.SetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable, "from-openai-variable");
            Assert.Equal("from-openai-variable", RailNarratorSettings.ResolveApiKey(null, null, LlmProvider.OpenAi));
            Assert.Equal("stored", RailNarratorSettings.ResolveApiKey("stored", null, LlmProvider.OpenAi));
            // A variable the reader named is theirs to have set: not replaced by OpenAI's.
            Assert.Null(RailNarratorSettings.ResolveApiKey(null, "RN_TEST_UNSET_VARIABLE", LlmProvider.OpenAi));
            // Another server is not sent an OpenAI key it was not given.
            Assert.Null(RailNarratorSettings.ResolveApiKey(null, null, LlmProvider.OpenAiCompatible));
            Assert.Null(RailNarratorSettings.ResolveApiKey(null, null, LlmProvider.Anthropic));
        }
        finally { Environment.SetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable, before); }
    }

    // Here, beside the other test that sets OPENAI_API_KEY: tests of one class do not run at once.
    [Fact]
    public void OpenAisOwnAddress_FallsBackToOpenAisVariable_ALocalServerDoesNot()
    {
        string? before = Environment.GetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable);
        Environment.SetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable, "from-openai-variable");
        try
        {
            var openAi = RailNarratorSettings.Default with { OpenAiSpeechBaseUrl = "https://api.openai.com/v1" };
            Assert.Equal("from-openai-variable", openAi.ResolveOpenAiSpeechApiKey());
            Assert.Equal("typed", (openAi with { OpenAiSpeechApiKey = "typed" }).ResolveOpenAiSpeechApiKey());

            var local = openAi with { OpenAiSpeechBaseUrl = "http://127.0.0.1:19191/v1" };
            Assert.Null(local.ResolveOpenAiSpeechApiKey());   // a local server is never sent OpenAI's key
        }
        finally { Environment.SetEnvironmentVariable(RailNarratorSettings.OpenAiKeyVariable, before); }
    }

    [Fact]
    public async Task Install_FetchesEachFileInOrder_AndCountsBytesOverTheWhole()
    {
        var (first, second) = (Asset("a.bin", 3000), Asset("b.bin", 1000));
        SetupDownload[] downloads = [new("First", 3000, "MIT", "example.org", [first]), new("Second", 1000, "MIT", "example.org", [second])];
        var asked = new List<string>();
        using var http = new HttpClient(new Serve(request =>
        {
            asked.Add(request.RequestUri!.AbsolutePath);
            return Bytes(request.RequestUri.AbsolutePath == "/a.bin" ? 3000 : 1000);
        }));
        var models = new ModelDownloader(_models, http);
        var seen = new List<SetupProgress>();

        await FirstRunSetup.InstallAsync(downloads, models, _phonon, new Collect(seen), http: http);

        Assert.Equal(["/a.bin", "/b.bin"], asked);
        Assert.Equal(3000, new FileInfo(Path.Combine(_models, "a.bin")).Length);
        Assert.Equal(1000, new FileInfo(Path.Combine(_models, "b.bin")).Length);
        Assert.All(seen, p => Assert.Equal(4000, p.BytesTotal));
        // Never backwards, and the second download starts where the first ended.
        Assert.Equal(seen.Select(p => p.BytesDone).Order(), seen.Select(p => p.BytesDone));
        Assert.Equal(4000, seen[^1].BytesDone);
        Assert.Contains(seen, p => p.Index == 1 && p.BytesDone == 3000);
        models.Dispose();
    }

    [Fact]
    public async Task ADownloadThatFails_KeepsWhatArrivedWhole_AndLeavesNothingHalfWritten()
    {
        SetupDownload[] downloads =
        [
            new("First", 3000, "MIT", "example.org", [Asset("a.bin", 3000)]),
            new("Second", 1000, "MIT", "example.org", [Asset("b.bin", 1000)]),
        ];
        using var http = new HttpClient(new Serve(request => Bytes(request.RequestUri!.AbsolutePath == "/a.bin" ? 3000 : 400)));
        var models = new ModelDownloader(_models, http);

        await Assert.ThrowsAsync<InvalidOperationException>(() => FirstRunSetup.InstallAsync(downloads, models, _phonon, http: http));

        Assert.True(File.Exists(Path.Combine(_models, "a.bin")));
        Assert.False(File.Exists(Path.Combine(_models, "b.bin")));
        Assert.Empty(Directory.EnumerateFiles(_models, "*.part"));
        models.Dispose();
    }

    private static ModelAsset Asset(string file, long bytes)
        => new(file, "a test file", "https://example.org/" + file, "test", bytes, Sha256: null, "MIT", Required: false, file);

    private static HttpResponseMessage Bytes(int count)
        => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[count]) };

    private sealed class Collect(List<SetupProgress> into) : IProgress<SetupProgress>
    {
        public void Report(SetupProgress value) { lock (into) into.Add(value); }
    }

    private sealed class Serve(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }
}
