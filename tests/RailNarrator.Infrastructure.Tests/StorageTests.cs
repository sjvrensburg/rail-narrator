using RailNarrator.Domain;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

/// <summary>
/// Disk speech-cache behaviour: atomic-enough writes, length-validated reads, and invalidation
/// that must never wipe unrelated documents' audio.
/// </summary>
public sealed class DiskSpeechAssetStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rn-storage-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public async Task Store_ThenLoad_RoundTripsMetadataAndPcm()
    {
        var store = new DiskSpeechAssetStore(_root);
        var asset = SyntheticNarration.Clip("s0", frames: 2400);
        var pcm = SyntheticNarration.TonePcm(2400);

        await store.StoreAsync(asset, pcm);

        // Field-wise, not record equality: Timings deserialises as a List where the fixture used
        // an array, and record equality compares collections by reference.
        var roundTripped = await store.TryGetAsync(asset.Id);
        Assert.NotNull(roundTripped);
        Assert.Equal(asset.Id, roundTripped.Id);
        Assert.Equal(asset.FrameCount, roundTripped.FrameCount);
        Assert.Equal(asset.Format, roundTripped.Format);
        Assert.Equal(asset.VoiceId, roundTripped.VoiceId);
        var loaded = await store.TryLoadPcmAsync(asset.Id);
        Assert.NotNull(loaded);
        Assert.Equal(pcm, loaded.Value.ToArray());
    }

    [Fact]
    public async Task TryLoadPcm_RejectsAudioWhoseLengthNoLongerMatchesTheMetadata()
    {
        var store = new DiskSpeechAssetStore(_root);
        var asset = SyntheticNarration.Clip("s0", frames: 2400);
        await store.StoreAsync(asset, SyntheticNarration.TonePcm(2400));

        // Simulate a torn/foreign write: the PCM on disk no longer matches the asset's frame count.
        string pcmPath = Directory.EnumerateFiles(_root, "audio.pcm", SearchOption.AllDirectories).Single();
        File.WriteAllBytes(pcmPath, SyntheticNarration.TonePcm(1200));

        Assert.Null(await store.TryGetAsync(asset.Id));
        Assert.Null(await store.TryLoadPcmAsync(asset.Id));
    }

    [Fact]
    public async Task TryLoadPcm_RejectsSameLengthReplacementWhenTimingsReferToAnotherWaveform()
    {
        var store = new DiskSpeechAssetStore(_root);
        var pcm = SyntheticNarration.TonePcm(2400);
        var asset = SyntheticNarration.Clip("s0", frames: 2400) with { PcmHash = CacheKey.Sha256Hex(pcm) };
        await store.StoreAsync(asset, pcm);
        string pcmPath = Directory.EnumerateFiles(_root, "audio.pcm", SearchOption.AllDirectories).Single();
        pcm[0] ^= 1;
        await File.WriteAllBytesAsync(pcmPath, pcm);
        Assert.Null(await store.TryLoadPcmAsync(asset.Id));
    }

    [Fact]
    public async Task Invalidate_NeverDeletesCachedSpeech()
    {
        // Cache keys are content-addressed (script revision + spoken text), so an edited segment
        // addresses a new asset. Invalidation previously deleted every asset of every document.
        var store = new DiskSpeechAssetStore(_root);
        var a = SyntheticNarration.Clip("s0", frames: 2400);
        var b = SyntheticNarration.Clip("s1", frames: 2400);
        await store.StoreAsync(a, SyntheticNarration.TonePcm(2400));
        await store.StoreAsync(b, SyntheticNarration.TonePcm(2400));

        await store.InvalidateAsync("some-document-hash");

        Assert.NotNull(await store.TryGetAsync(a.Id));
        Assert.NotNull(await store.TryGetAsync(b.Id));
        Assert.NotNull(await store.TryLoadPcmAsync(a.Id));
    }

    /// <summary>
    /// Every asset id begins <c>rn1:</c>, and the bucket was the id's first two characters, so the
    /// whole cache (8,800 passages on the maintainer's machine) was one folder, <c>rn</c>.
    /// </summary>
    [Fact]
    public async Task Assets_AreSpreadOverFoldersByTheirDigest()
    {
        var store = new DiskSpeechAssetStore(_root);
        var a = SyntheticNarration.Clip("s0", frames: 2400) with { Id = "rn1:ab" + new string('0', 62) };
        var b = SyntheticNarration.Clip("s1", frames: 2400) with { Id = "rn1:cd" + new string('0', 62) };
        await store.StoreAsync(a, SyntheticNarration.TonePcm(2400));
        await store.StoreAsync(b, SyntheticNarration.TonePcm(2400));

        var folders = Directory.GetDirectories(_root).Select(d => Path.GetFileName(d)!).Order().ToArray();
        Assert.Equal(["ab", "cd"], folders);
        Assert.NotNull(await store.TryGetAsync(a.Id));
        Assert.NotNull(await store.TryLoadPcmAsync(b.Id));
    }

    /// <summary>
    /// Speech cached by an earlier version, in the one <c>rn</c> folder, is still found, and moved to
    /// its bucket when first read, not synthesised again.
    /// </summary>
    [Fact]
    public async Task AnAssetWhereAnEarlierVersionKeptIt_IsFound_AndMovedToItsBucket()
    {
        var asset = SyntheticNarration.Clip("s0", frames: 2400) with { Id = "rn1:ef" + new string('1', 62) };
        var pcm = SyntheticNarration.TonePcm(2400);
        string scratch = Path.Combine(_root, "scratch");
        await new DiskSpeechAssetStore(scratch).StoreAsync(asset, pcm);
        string stored = Directory.GetDirectories(Path.Combine(scratch, "ef")).Single();
        string legacy = Path.Combine(_root, "rn", Path.GetFileName(stored));
        Directory.CreateDirectory(Path.Combine(_root, "rn"));
        Directory.Move(stored, legacy);
        Directory.Delete(scratch, recursive: true);

        var store = new DiskSpeechAssetStore(_root);
        Assert.NotNull(await store.TryGetAsync(asset.Id));
        Assert.False(Directory.Exists(legacy));
        Assert.True(Directory.Exists(Path.Combine(_root, "ef", Path.GetFileName(stored))));
        var loaded = await store.TryLoadPcmAsync(asset.Id);
        Assert.NotNull(loaded);
        Assert.Equal(pcm, loaded.Value.ToArray());
    }
}

/// <summary>
/// The two old follow modes became one. A settings file naming either must load as following, not
/// fail and reset every other preference to its default.
/// </summary>
public sealed class SettingsStoreUnreadableTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-settings-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }

    [Fact]
    public void AFileThatIsNotSettingsIsSetAsideBeforeTheDefaultsAreSaved()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "settings.json");
        const string broken = "{ \"MathLlmApiKey\": \"sk-keep-me\", \"FollowMode\": \"Sideways\" ";
        File.WriteAllText(path, broken);
        var store = new RailNarrator.Infrastructure.SettingsStore(path);

        var settings = store.Load();
        store.Save(settings with { FitWidth = false });

        string aside = Assert.Single(Directory.GetFiles(_dir, "settings.unreadable-*.json"));
        Assert.Equal(broken, File.ReadAllText(aside));
        Assert.Contains(Path.GetFileName(aside), store.LastError);
        Assert.False(store.Load().FitWidth);
    }
}

public sealed class SettingsStoreFollowModeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rn-settings-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("KeepVisible", FollowMode.Follow)]
    [InlineData("ReadingRail", FollowMode.Follow)]
    [InlineData("Follow", FollowMode.Follow)]
    [InlineData("Off", FollowMode.Off)]
    public void AnOldFollowModeName_StillLoads_AndTheOtherSettingsSurvive(string saved, FollowMode expected)
    {
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, $$"""{ "FollowMode": "{{saved}}", "PlaybackRate": 1.5 }""");
        var store = new RailNarrator.Infrastructure.SettingsStore(path);

        var loaded = store.Load();

        Assert.Null(store.LastError);
        Assert.Equal(expected, loaded.FollowMode);
        Assert.Equal(1.5, loaded.PlaybackRate);
    }

    /// <summary>The timing source and the MFA paths are settings no longer (ADR-0018); a file that has them is still the reader's settings.</summary>
    [Fact]
    public void AFileWithTheRemovedWordTimingSettings_StillLoads_AndTheOtherSettingsSurvive()
    {
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """
            { "WordTiming": "Engine", "MfaExecutable": "/opt/mfa/bin/mfa", "MfaDictionaryPath": "/opt/mfa/uk.dict",
              "MfaAcousticModelPath": "/opt/mfa/english_mfa.zip", "MfaG2pModelPath": null, "MfaRuntimeRevision": "3.3.9",
              "WordHighlighting": false, "PlaybackRate": 1.5 }
            """);
        var store = new RailNarrator.Infrastructure.SettingsStore(path);

        var loaded = store.Load();

        Assert.Null(store.LastError);
        Assert.False(loaded.WordHighlighting);
        Assert.Equal(1.5, loaded.PlaybackRate);
    }

    /// <summary>In-process Kokoro is gone (ADR-0019); a file written while it was there still loads.</summary>
    [Fact]
    public void AFileWithTheRemovedKokoroSettings_StillLoads_AndTheOtherSettingsSurvive()
    {
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """
            { "SpeechProviderId": "kokoro", "KokoroModelPath": "/models/kokoro-fp16.onnx", "KokoroVoicesDirectory": "/voices",
              "KokoroVoiceId": "bf_isabella", "KokoroAcceleration": "Auto", "KokoroGpuModelPath": null,
              "PhononVoiceId": "Hugh", "PlaybackRate": 1.25 }
            """);
        var store = new RailNarrator.Infrastructure.SettingsStore(path);

        var loaded = store.Load();

        Assert.Null(store.LastError);
        Assert.Equal("kokoro", loaded.SpeechProviderId);   // kept as written; SpeechProviderIds.Resolve reads it as Phonon
        Assert.Equal("Hugh", loaded.PhononVoiceId);
        Assert.Equal(1.25, loaded.PlaybackRate);
    }

    [Fact]
    public void TheAnnotationPreferencesComeBackAsSaved_AndAnOlderFileHasNone()
    {
        string path = Path.Combine(_dir, "settings.json");
        var store = new RailNarrator.Infrastructure.SettingsStore(path);
        store.Save(RailNarrator.Infrastructure.RailNarratorSettings.Default with
        {
            AnnotationAuthor = "A. Reviewer",
            AnnotationColourNames = ["Unclear", "Good", "Wrong", "Cite", "Other"],
            AnnotationColourIndices = new Dictionary<string, int> { ["Highlight"] = 3, ["StrikeOut"] = 2 },
        });

        var loaded = store.Load();
        Assert.Equal("A. Reviewer", loaded.AnnotationAuthor);
        Assert.Equal(["Unclear", "Good", "Wrong", "Cite", "Other"], loaded.AnnotationColourNames!);
        Assert.Equal(3, loaded.AnnotationColourIndices!["Highlight"]);

        File.WriteAllText(path, """{ "PlaybackRate": 1.5 }""");
        var older = store.Load();
        Assert.Null(store.LastError);
        Assert.Null(older.AnnotationAuthor);
        Assert.Null(older.AnnotationColourNames);
        Assert.True(older.ShowAnnotations);
    }

    [Fact]
    public void FollowMode_IsSavedByName()
    {
        string path = Path.Combine(_dir, "settings.json");
        var store = new RailNarrator.Infrastructure.SettingsStore(path);
        store.Save(RailNarrator.Infrastructure.RailNarratorSettings.Default with { FollowMode = FollowMode.Off });
        Assert.Contains("\"FollowMode\": \"Off\"", File.ReadAllText(path));
        Assert.Equal(FollowMode.Off, store.Load().FollowMode);
    }

    [Fact]
    public void TheMathsProviders_OfAFileFromBeforeTheChoice_AreOpenAiCompatible_AndSavedByName()
    {
        string path = Path.Combine(_dir, "settings.json");
        var store = new RailNarrator.Infrastructure.SettingsStore(path);
        // A settings file from before the choice existed keeps its meaning, though a new
        // installation reads maths with Claude: a local model's pages are never sent to Anthropic.
        Assert.Equal(RailNarrator.Infrastructure.LlmProvider.Anthropic, store.Load().MathLlmProvider);
        File.WriteAllText(path, """{ "MathLlmBaseUrl": "http://127.0.0.1:8088/v1", "MathLlmModel": "m" }""");
        Assert.Equal(RailNarrator.Infrastructure.LlmProvider.OpenAiCompatible, store.Load().MathLlmProvider);
        Assert.Equal(RailNarrator.Infrastructure.LlmProvider.OpenAiCompatible, store.Load().VlmProvider);

        store.Save(store.Load() with { MathLlmProvider = RailNarrator.Infrastructure.LlmProvider.Anthropic });
        Assert.Contains("\"MathLlmProvider\": \"Anthropic\"", File.ReadAllText(path));
        Assert.Equal(RailNarrator.Infrastructure.LlmProvider.Anthropic, store.Load().MathLlmProvider);
        Assert.Equal(RailNarrator.Infrastructure.LlmProvider.OpenAiCompatible, store.Load().VlmProvider);
    }

    [Theory]
    [InlineData("""{ "MathLlmBaseUrl": "http://127.0.0.1:8088/v1", "MathLlmModel": "m", }""")]   // a stray comma
    [InlineData("null")]
    public void ASettingsFileThatCannotBeRead_IsNeverMovedToAHostedService(string content)
    {
        // It may have named a local model: Claude is the default for a new installation only (ADR-0015).
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, content);

        var loaded = new RailNarrator.Infrastructure.SettingsStore(path).Load();

        Assert.Equal(RailNarrator.Infrastructure.LlmProvider.OpenAiCompatible, loaded.MathLlmProvider);
    }

    [Fact]
    public void TheFormulaModelIsUsedWhenInstalled_AndTheEvidenceIsBothUnlessChosen()
    {
        string path = Path.Combine(_dir, "settings.json");
        var store = new RailNarrator.Infrastructure.SettingsStore(path);
        // A settings file from before the formula model existed.
        File.WriteAllText(path, """{ "MathLlmBaseUrl": "http://127.0.0.1:8088/v1", "MathLlmModel": "m" }""");
        Assert.True(store.Load().UseFormulaModel);
        Assert.Equal(RailNarrator.Domain.MathEvidence.Both, store.Load().MathLlmEvidence);
        Assert.Null(store.Load().FormulaModelPath);

        store.Save(store.Load() with { MathLlmEvidence = RailNarrator.Domain.MathEvidence.Formula, UseFormulaModel = false });
        Assert.Contains("\"MathLlmEvidence\": \"Formula\"", File.ReadAllText(path));
        Assert.Equal(RailNarrator.Domain.MathEvidence.Formula, store.Load().MathLlmEvidence);
        Assert.False(store.Load().UseFormulaModel);
    }

    [Fact]
    public void TheFormulaModelsTwoFilesAreInTheManifest_PinnedAndNeverRequired()
    {
        var model = RailNarrator.Infrastructure.ModelManifest.FormulaModel;
        var config = RailNarrator.Infrastructure.ModelManifest.FormulaModelConfig;
        Assert.Contains(model, RailNarrator.Infrastructure.ModelManifest.All);
        Assert.Contains(config, RailNarrator.Infrastructure.ModelManifest.All);
        foreach (var asset in new[] { model, config })
        {
            Assert.False(asset.Required);
            Assert.Equal(64, asset.Sha256!.Length);
            // A commit, not a branch: the file behind the digest cannot change under the URL.
            Assert.Matches("^https://huggingface.co/opendatalab/MinerU-4_models_onnx/resolve/[0-9a-f]{40}/", asset.Url);
            Assert.Contains("Apache-2.0", asset.Licence, StringComparison.Ordinal);
        }
    }
}

/// <summary>Which layout model runs, and on which file per device (ADR-0008).</summary>
public sealed class LayoutModelResolverTests : IDisposable
{
    private readonly string _app = Directory.CreateTempSubdirectory("rn-models-").FullName;
    private readonly string _rr2 = Directory.CreateTempSubdirectory("rr2-models-").FullName;

    public void Dispose()
    {
        Directory.Delete(_app, recursive: true);
        Directory.Delete(_rr2, recursive: true);
    }

    private string Put(string dir, string file) { string p = Path.Combine(dir, file); File.WriteAllText(p, "x"); return p; }

    private LayoutModelChoice? Resolve(string? setting, string? explicitPath = null)
        => LayoutModelResolver.Resolve(setting, explicitPath, [_app, _rr2]);

    private const string HeronFp32 = "docling-layout-heron.onnx", HeronInt8 = "docling-layout-heron-int8.onnx", V3 = "PP-DocLayoutV3.onnx",
        V4Fp32 = "PP-DocLayoutV4.onnx", V4Int8 = "PP-DocLayoutV4-int8.onnx";

    [Theory]
    [InlineData("auto")]
    [InlineData("text-layout")]   // the old default that settings files still carry
    [InlineData(null)]
    public void Automatic_PrefersPPDocLayoutV4_FP32OnTheGpu_Int8OnTheCpu(string? setting)
    {
        string fp32 = Put(_rr2, V4Fp32), int8 = Put(_rr2, V4Int8);
        Put(_app, HeronInt8);
        Put(_app, V3);

        var choice = Resolve(setting);

        Assert.Equal(new LayoutModelChoice("pp-doclayout-v4", fp32, int8), choice);
    }

    [Fact]
    public void Automatic_FallsBackToHeron_ThenToPPDocLayoutV3_ThenToNone()
    {
        Assert.Null(Resolve("auto"));
        string v3 = Put(_app, V3);
        Assert.Equal(new LayoutModelChoice("pp-doclayout-v3", v3, v3), Resolve("auto"));
        string fp32 = Put(_rr2, HeronFp32), int8 = Put(_rr2, HeronInt8);
        Assert.Equal(new LayoutModelChoice("heron", fp32, int8), Resolve("auto"));
    }

    [Fact]
    public void NamingAModel_UsesOnlyThatModel()
    {
        Put(_app, HeronInt8);
        Assert.Null(Resolve("pp-doclayout-v3"));
        Assert.Null(Resolve("pp-doclayout-v4"));
        Put(_app, V3);
        Put(_app, V4Int8);
        Assert.Equal("pp-doclayout-v3", Resolve("pp-doclayout-v3")!.Id);
        Assert.Equal("pp-doclayout-v4", Resolve("pp-doclayout-v4")!.Id);
        Assert.Equal("heron", Resolve("heron")!.Id);
        Assert.Null(Resolve("none"));
    }

    /// <summary>
    /// A model is chosen before a directory: the PP-DocLayoutV4 a release carries is used although
    /// the reader has Heron of their own, and naming Heron keeps theirs.
    /// </summary>
    [Fact]
    public void TheModelPreferred_IsUsedFromWhereverItIs_UnlessTheReaderNamesAnother()
    {
        string bundled = Directory.CreateTempSubdirectory("rn-bundled-").FullName;
        try
        {
            string own = Put(_app, HeronInt8), carried = Put(bundled, V4Int8);
            Assert.Equal(new LayoutModelChoice("pp-doclayout-v4", null, carried), LayoutModelResolver.Resolve("auto", null, [_app, _rr2, bundled]));
            Assert.Equal(new LayoutModelChoice("heron", null, own), LayoutModelResolver.Resolve("heron", null, [_app, _rr2, bundled]));
        }
        finally { Directory.Delete(bundled, recursive: true); }
    }

    [Fact]
    public void PPDocLayoutV4WithOnlyOneFile_UsesWhatIsThere()
    {
        string int8 = Put(_app, V4Int8);
        Assert.Equal(new LayoutModelChoice("pp-doclayout-v4", null, int8), Resolve("auto"));

        File.Delete(int8);
        string fp32 = Put(_app, V4Fp32);
        Assert.Equal(new LayoutModelChoice("pp-doclayout-v4", fp32, fp32), Resolve("auto"));
    }

    [Theory]
    [InlineData("auto", "PP-DocLayoutV4-int8.onnx", "pp-doclayout-v4")]
    [InlineData("auto", "pp-doclayoutv4.onnx", "pp-doclayout-v4")]
    [InlineData("auto", "docling-layout-heron.onnx", "heron")]
    [InlineData("auto", "PP-DocLayoutV3.onnx", "pp-doclayout-v3")]
    [InlineData("auto", "model.onnx", "pp-doclayout-v3")]
    [InlineData("heron", "model.onnx", "heron")]
    [InlineData("pp-doclayout-v4", "model.onnx", "pp-doclayout-v4")]
    [InlineData("pp-doclayout-v3", "PP-DocLayoutV4.onnx", "pp-doclayout-v3")]
    public void AFileGivenByPath_IsTheModelTheSettingNames_ElseTheOneItsNameSays(string setting, string file, string id)
    {
        string path = Put(_app, file);
        Assert.Equal(new LayoutModelChoice(id, path, path), Resolve(setting, path));
    }

    [Fact]
    public void EveryModelHasANameForAPerson()
    {
        Assert.Equal("PP-DocLayoutV4", LayoutModelResolver.DisplayName(LayoutModelResolver.PPDocLayoutV4));
        Assert.Equal("Docling Heron", LayoutModelResolver.DisplayName(LayoutModelResolver.Heron));
        Assert.Equal("PP-DocLayoutV3", LayoutModelResolver.DisplayName(LayoutModelResolver.PPDocLayoutV3));
        Assert.Equal("model-free", LayoutModelResolver.DisplayName("model-free"));
    }

    [Fact]
    public void HeronWithOnlyOneFile_UsesWhatIsThere()
    {
        string int8 = Put(_app, HeronInt8);
        Assert.Equal(new LayoutModelChoice("heron", null, int8), Resolve("heron"));

        File.Delete(int8);
        string fp32 = Put(_app, HeronFp32);
        Assert.Equal(new LayoutModelChoice("heron", fp32, fp32), Resolve("heron"));
    }

    [Fact]
    public void TheApplicationsModelsComeBeforeRailReader2s()
    {
        string mine = Put(_app, HeronInt8);
        Put(_rr2, HeronInt8);
        Assert.Equal(mine, Resolve("heron")!.CpuModelPath);
    }

    /// <summary>
    /// A release carries the INT8 model beside the application. It is looked for last, so the
    /// reader's own FP32 export still serves a GPU and their own INT8 file is the one used.
    /// </summary>
    [Fact]
    public void TheModelAReleaseCarries_IsLookedForLast()
    {
        string bundled = Directory.CreateTempSubdirectory("rn-bundled-").FullName;
        try
        {
            string carried = Put(bundled, V4Int8);
            var only = LayoutModelResolver.Resolve("auto", null, [_app, _rr2, bundled])!;
            Assert.Equal(new LayoutModelChoice("pp-doclayout-v4", null, carried), only);

            string fp32 = Put(_app, V4Fp32);
            var withFp32 = LayoutModelResolver.Resolve("auto", null, [_app, _rr2, bundled])!;
            Assert.Equal(new LayoutModelChoice("pp-doclayout-v4", fp32, carried), withFp32);

            string mine = Put(_rr2, V4Int8);
            Assert.Equal(mine, LayoutModelResolver.Resolve("auto", null, [_app, _rr2, bundled])!.CpuModelPath);
        }
        finally { Directory.Delete(bundled, recursive: true); }
        Assert.Equal("layout", Path.GetFileName(LayoutModelResolver.BundledDirectory));
        Assert.Equal(LayoutModelResolver.BundledDirectory, LayoutModelResolver.DefaultDirectories[^1]);
    }

    [Fact]
    public void AnExplicitFile_IsUsedOnBothDevices_ItsArchitectureFromTheSettingOrItsName()
    {
        string heron = Put(_app, "my-heron-export.onnx");
        string other = Put(_app, "layout.onnx");
        Assert.Equal(new LayoutModelChoice("heron", heron, heron), Resolve("auto", heron));
        Assert.Equal("pp-doclayout-v3", Resolve("auto", other)!.Id);
        Assert.Equal("heron", Resolve("heron", other)!.Id);
        Assert.Null(Resolve("auto", Path.Combine(_app, "missing.onnx")));
    }
}

/// <summary>
/// An API key may be typed into the Settings dialogue and stored in the settings file, so the file
/// is readable by its owner only, and a stored key wins over the environment variable.
/// </summary>
public sealed class SettingsStoreKeyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-settings-keys-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    [Fact]
    public void TheSettingsFile_IsReadableByItsOwnerOnly_EvenIfItWasNot()
    {
        if (OperatingSystem.IsWindows()) return;
        string path = Path.Combine(_dir, "settings.json");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(path, "{}");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        var store = new RailNarrator.Infrastructure.SettingsStore(path);
        store.Save(RailNarrator.Infrastructure.RailNarratorSettings.Default with { MathLlmApiKey = "sk-test" });

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal("sk-test", store.Load().MathLlmApiKey);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void AStoredKey_WinsOverTheEnvironmentVariable_WhichIsUsedOtherwise()
    {
        string variable = "RN_TEST_KEY_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(variable, "from-environment");
        try
        {
            var settings = RailNarrator.Infrastructure.RailNarratorSettings.Default with { MathLlmApiKeyEnvVar = variable };
            Assert.Equal("from-environment", settings.ResolveMathApiKey());
            Assert.Equal("typed", (settings with { MathLlmApiKey = " typed " }).ResolveMathApiKey());
            Assert.Equal("from-environment", (settings with { MathLlmApiKey = "  " }).ResolveMathApiKey());
            Assert.Null((settings with { MathLlmApiKeyEnvVar = variable + "_UNSET" }).ResolveMathApiKey());
            Assert.Null(RailNarrator.Infrastructure.RailNarratorSettings.Default.ResolveVlmApiKey());
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }
}

/// <summary>A speech server with OpenAI's speech route: when it is configured and where its key comes from.</summary>
public sealed class OpenAiSpeechSettingsTests
{
    [Fact]
    public void TheServer_IsConfiguredOnlyWithAnAddressAModelAndAVoice()
    {
        var full = RailNarrator.Infrastructure.RailNarratorSettings.Default with
        {
            OpenAiSpeechBaseUrl = "http://127.0.0.1:19191/v1", OpenAiSpeechModel = "zonos3", OpenAiSpeechVoices = "default_b78b",
        };
        Assert.True(full.HasOpenAiSpeech());
        Assert.False(RailNarrator.Infrastructure.RailNarratorSettings.Default.HasOpenAiSpeech());
        Assert.False((full with { OpenAiSpeechBaseUrl = " " }).HasOpenAiSpeech());
        Assert.False((full with { OpenAiSpeechModel = null }).HasOpenAiSpeech());
        Assert.False((full with { OpenAiSpeechVoices = " , " }).HasOpenAiSpeech());
    }

    [Fact]
    public void LoudnessAndJoins_AreTheEnginesDefault_UntilTheReaderChooses()
    {
        // Null is "the engine's default", also for a file written before the settings existed.
        string path = Path.Combine(Path.GetTempPath(), "rn-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{"OpenAiSpeechBaseUrl":"http://127.0.0.1:19191/v1","OpenAiSpeechModel":"zonos3"}""");
            var loaded = new RailNarrator.Infrastructure.SettingsStore(path).Load();
            Assert.Null(loaded.EvenLoudness);
            Assert.Null(loaded.SmoothJoins);
            Assert.Equal(500, loaded.PauseBetweenPassagesMs); // about what Phonon leaves on its own

            var store = new RailNarrator.Infrastructure.SettingsStore(path);
            store.Save(loaded with { EvenLoudness = false, SmoothJoins = true, PauseBetweenPassagesMs = 400 });
            var chosen = store.Load();
            Assert.False(chosen.EvenLoudness);
            Assert.True(chosen.SmoothJoins);
            Assert.Equal(400, chosen.PauseBetweenPassagesMs);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MarkingWhileListening_HasItsDefaults_InAFileWrittenBeforeItExisted_AndKeepsTheReadersChoice()
    {
        string path = Path.Combine(Path.GetTempPath(), "rn-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{"AnnotationAuthor":"SJ"}""");
            var store = new RailNarrator.Infrastructure.SettingsStore(path);
            var loaded = store.Load();
            Assert.Equal(("Word", true, 2.0, 0, 0.0),
                (loaded.MarkupSnap, loaded.ClickMarksSentence, loaded.NoteLookBackSeconds, loaded.QuickHighlightColourIndex,
                 loaded.StepBackAfterNoteSeconds));

            store.Save(loaded with { MarkupSnap = "Sentence", ClickMarksSentence = false, NoteLookBackSeconds = 0,
                QuickHighlightColourIndex = 3, StepBackAfterNoteSeconds = 4 });
            var chosen = store.Load();
            Assert.Equal(("Sentence", false, 0.0, 3, 4.0),
                (chosen.MarkupSnap, chosen.ClickMarksSentence, chosen.NoteLookBackSeconds, chosen.QuickHighlightColourIndex,
                 chosen.StepBackAfterNoteSeconds));
        }
        finally { File.Delete(path); }
    }
}

/// <summary>The welcome screen's recent documents: newest first, bounded, progress kept in place.</summary>
public sealed class RecentDocumentsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-recent-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    /// <summary>A document's path as the store keeps it: full, so <c>D:\papers\a.pdf</c> on Windows.</summary>
    private static string P(string name) => Path.GetFullPath("/papers/" + name);

    [Fact]
    public void Opening_MovesADocumentToTheFront_AndProgressDoesNotReorder()
    {
        var store = new RailNarrator.Infrastructure.RecentDocumentsStore(_dir);
        var t = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        store.Opened(P("a.pdf"), 10, t);
        store.Opened(P("b.pdf"), 20, t.AddMinutes(1));
        store.Progressed(P("a.pdf"), 0.5);
        var list = store.Load();
        Assert.Equal([P("b.pdf"), P("a.pdf")], list.Select(d => d.Path));
        Assert.Equal(0.5, list[1].Progress);

        store.Opened(P("a.pdf"), 0, t.AddMinutes(2));   // page count unknown this time: kept
        list = new RailNarrator.Infrastructure.RecentDocumentsStore(_dir).Load();
        Assert.Equal(P("a.pdf"), list[0].Path);
        Assert.Equal(10, list[0].PageCount);
        Assert.Equal(0.5, list[0].Progress);
        Assert.Equal("a.pdf", list[0].Name);
    }

    [Fact]
    public void TheListIsBounded_RemovingForgetsADocument_AndADamagedFileIsAnEmptyList()
    {
        var store = new RailNarrator.Infrastructure.RecentDocumentsStore(_dir);
        var t = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 20; i++) store.Opened(P($"{i}.pdf"), 1, t.AddMinutes(i));
        Assert.Equal(RailNarrator.Infrastructure.RecentDocumentsStore.Capacity, store.Load().Count);
        Assert.Equal(P("19.pdf"), store.Load()[0].Path);

        store.Remove(P("19.pdf"));
        Assert.DoesNotContain(store.Load(), d => d.Path == P("19.pdf"));
        store.Progressed(P("never-opened.pdf"), 0.3);   // unknown: ignored, not added
        Assert.DoesNotContain(store.Load(), d => d.Path == P("never-opened.pdf"));

        File.WriteAllText(Path.Combine(_dir, "recent.json"), "{ not json");
        Assert.Empty(store.Load());
        Assert.NotEqual(store.ThumbnailPath(P("a.pdf")), store.ThumbnailPath(P("b.pdf")));
    }

    [Fact]
    public void RemovingMissing_KeepsDocumentsThatExist_AndClearingForgetsEverything()
    {
        Directory.CreateDirectory(_dir);
        string present = Path.Combine(_dir, "present.pdf");
        File.WriteAllText(present, "%PDF-1.4");
        string gone = Path.Combine(_dir, "gone.pdf");
        var store = new RailNarrator.Infrastructure.RecentDocumentsStore(_dir);
        var t = new DateTime(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        store.Opened(present, 1, t);
        store.Opened(gone, 1, t.AddMinutes(1));
        string goneThumbnail = store.ThumbnailPath(gone);
        Directory.CreateDirectory(Path.GetDirectoryName(goneThumbnail)!);
        File.WriteAllText(goneThumbnail, "png");

        var kept = store.RemoveMissing();
        Assert.Equal([present], kept.Select(d => d.Path));
        Assert.Equal([present], store.Load().Select(d => d.Path));
        Assert.False(File.Exists(goneThumbnail));

        Assert.Empty(store.Clear());
        Assert.Empty(store.Load());
    }
}

/// <summary>
/// Preferences the window changes are written off the UI thread (<c>SettingsStore.UpdateLater</c>):
/// in order, none lost, waited for before the dialogue reads the file and before a restart.
/// </summary>
public sealed class SettingsStoreBackgroundTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-settings-later-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private RailNarrator.Infrastructure.SettingsStore NewStore() => new(Path.Combine(_dir, "settings.json"));

    [Fact]
    public async Task AChangeAskedForLater_IsNotMadeOnTheCallersThread()
    {
        var store = NewStore();
        using var release = new ManualResetEventSlim();
        // Were the change made on the caller's thread, the call would wait here until released.
        var call = Task.Run(() => store.UpdateLater(s => { release.Wait(); return s with { SidebarWidth = 410 }; }));
        var first = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(first == call, "the change was made on the caller's thread");
        release.Set();
        store.Flush();
        Assert.Equal(410, NewStore().Load().SidebarWidth);
    }

    [Fact]
    public void ManyChanges_AreAllWritten_InOrder()
    {
        var store = NewStore();
        for (int i = 0; i < 200; i++) store.UpdateLater(s => s with { SidebarWidth = s.SidebarWidth + 1 });
        store.UpdateLater(s => s with { SidebarSection = "Notes" });
        store.Flush();
        var written = NewStore().Load();
        Assert.Equal(300 + 200, written.SidebarWidth);
        Assert.Equal("Notes", written.SidebarSection);
    }

    [Fact]
    public void AChangeMadeNow_ComesAfterTheChangesStillQueued()
    {
        var store = NewStore();
        for (int i = 0; i < 50; i++) store.UpdateLater(s => s with { SidebarWidth = s.SidebarWidth + 1 });
        var now = store.Update(s => s with { SidebarWidth = s.SidebarWidth * 2 });
        Assert.Equal((300 + 50) * 2, now.SidebarWidth);
        Assert.Equal(now.SidebarWidth, NewStore().Load().SidebarWidth);
    }

    [Fact]
    public void AChangeThatFails_IsReported_AndTheChangesAfterItAreStillWritten()
    {
        var store = NewStore();
        var failures = new List<Exception>();
        store.BackgroundWriteFailed += ex => { lock (failures) failures.Add(ex); };
        store.UpdateLater(_ => throw new IOException("disk full"));
        store.Flush();
        store.UpdateLater(s => s with { SidebarWidth = 222 });
        store.Flush();
        Assert.Equal("disk full", Assert.Single(failures).Message);
        Assert.Equal(222, NewStore().Load().SidebarWidth);
    }
}

/// <summary>A preference that could not be saved at closing, said once at the next start.</summary>
public sealed class UnsavedPreferencesNoteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-unsaved-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void AFailureRecordedAtClosing_IsGivenOnceAtTheNextStart()
    {
        string path = Path.Combine(_dir, "state", "unsaved-preferences.txt");
        new UnsavedPreferencesNote(path).Record(new IOException("Read-only file system"));

        var next = new UnsavedPreferencesNote(path);
        Assert.Equal("Read-only file system", next.Take());
        Assert.Null(next.Take());
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void WithNothingRecorded_ThereIsNothingToSay() => Assert.Null(new UnsavedPreferencesNote(Path.Combine(_dir, "none.txt")).Take());

    [Fact]
    public void AFailureThatCannotBeRecorded_DoesNotThrow()
    {
        // The note's directory is a file: nothing can be written there, and closing goes on.
        Directory.CreateDirectory(_dir);
        string blocked = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocked, "");
        new UnsavedPreferencesNote(Path.Combine(blocked, "unsaved-preferences.txt")).Record(new IOException("disk full"));
    }
}

/// <summary>The reading position on disk, with the plan and page place it is now saved with.</summary>
public sealed class ReaderPositionStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "rn-position-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static ReaderPosition Position() => new("doc", "s00003", 1, 0.5, "af_heart", MathMode.Interpret, 1.5,
        FollowMode.Follow, 1.25, PlanId: "plan-before", SourceCharOffset: 21);

    [Fact]
    public async Task APosition_IsReadBackWithItsPlanAndItsPlaceOnThePage()
    {
        var store = new DiskPlanStore(_root);
        await store.SavePositionAsync(Position());
        Assert.Equal(Position(), await store.TryGetPositionAsync("doc"));
    }

    [Fact]
    public async Task APositionSavedByAnEarlierVersion_IsStillRead_WithNoPlanOrPlace()
    {
        var store = new DiskPlanStore(_root);
        await store.SavePositionAsync(Position());
        string file = Path.Combine(_root, "doc", "position.json");
        // The file as versions up to 0.1.5 wrote it: the same fields without the two new ones.
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json.Remove("PlanId");
        json.Remove("SourceCharOffset");
        File.WriteAllText(file, json.ToJsonString());

        var read = await store.TryGetPositionAsync("doc");
        Assert.Equal(Position() with { PlanId = null, SourceCharOffset = null }, read);
    }
}

public sealed class SettingsStoreReadingLineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rn-settings-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void ASettingsFileWithoutTheReadingLine_GivesTheDefaultHeight_AndKeepsTheEdgesOn()
    {
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{ "PlaybackRate": 1.5 }""");

        var loaded = new RailNarrator.Infrastructure.SettingsStore(path).Load();

        Assert.Equal(RailNarrator.Domain.FollowOptions.Default.VerticalBias, loaded.ReadingLineFraction);
        Assert.True(loaded.ReadingLineAtPageEdges);
        Assert.Equal(1.5, loaded.PlaybackRate);
    }

    [Fact]
    public void TheReadingLine_IsSavedAndLoaded()
    {
        var store = new RailNarrator.Infrastructure.SettingsStore(Path.Combine(_dir, "settings.json"));

        store.Save(store.Load() with { ReadingLineFraction = 0.3, ReadingLineAtPageEdges = false });
        var loaded = store.Load();

        Assert.Equal(0.3, loaded.ReadingLineFraction);
        Assert.False(loaded.ReadingLineAtPageEdges);
    }
}
