using System.Net;
using System.Text.RegularExpressions;
using RailNarrator.Infrastructure;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

/// <summary>
/// Phonon's model and voices downloaded from inside the application: the same files, revisions and
/// digests as tools/setup-phonon.sh, the layout the provider reads, and nothing left looking
/// installed when a download fails.
/// </summary>
public sealed class PhononModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rn-phonon-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }

    private static string SetupScript()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string script = Path.Combine(dir.FullName, "tools", "setup-phonon.sh");
            if (File.Exists(script) && File.Exists(Path.Combine(dir.FullName, "RailNarrator.slnx"))) return File.ReadAllText(script);
        }
        throw new InvalidOperationException("tools/setup-phonon.sh not found above the test's folder.");
    }

    [Fact]
    public void TheApplicationFetchesWhatTheSetupScriptFetches()
    {
        string script = SetupScript();
        Assert.Equal(PhononModel.Carried.Revision, Regex.Match(script, "model_rev=\"([0-9a-f]+)\"").Groups[1].Value);
        Assert.Equal(PhononModel.VoicesRevision, Regex.Match(script, "voices_rev=\"([0-9a-f]+)\"").Groups[1].Value);

        var modelFiles = Regex.Matches(script, @"^gated (\S+) ([0-9a-f]{64})$", RegexOptions.Multiline)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.Equal(modelFiles, PhononModel.Carried.ModelFiles.Select(f => (f.File, f.Sha256)).ToList());

        string table = script.Split("<<'VOICES'")[1].Split("\nVOICES")[0];
        var voices = Regex.Matches(table, @"^(\S+) (voices/\S+) ([0-9a-f]{64}) (\S+) (\S+)$", RegexOptions.Multiline)
            .Select(m => new PhononVoice(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value))
            .ToList();
        Assert.Equal(25, voices.Count);
        Assert.Equal(voices, PhononModel.Voices);
        Assert.Contains(PhononModel.Voices, v => v.Name == "Maeve");
    }

    [Fact]
    public void FilesGoWhereTheProviderReadsThem()
    {
        Assert.Equal(29, PhononModel.Assets.Count);
        Assert.All(PhononModel.Assets, a => Assert.StartsWith("https://huggingface.co/gradium/", a.Url));
        Assert.Contains(PhononModel.Assets, a => a.FileName == "model.q8.gguf" && a.Url.Contains(PhononModel.Carried.Revision));
        Assert.Contains(PhononModel.Assets, a => a.FileName == Path.Combine("voices", "Maeve.safetensors") && a.Url.Contains(PhononModel.VoicesRevision));
        Assert.Equal(21_564_809, PhononModel.TotalBytes);   // the 29 files as downloaded and verified
        Assert.EndsWith(Path.Combine("rail-narrator", "phonon", "phonon-6.8m-en"), PhononModel.DefaultDirectory);
        // The model is gated and the voices are not: the token goes with the model's four files only.
        Assert.Equal(4, PhononModel.Assets.Count(a => a.Gated));
        Assert.All(PhononModel.Assets.Where(a => a.Gated), a => Assert.Contains("/phonon-6.8m-en/resolve/", a.Url));
        Assert.All(PhononModel.Assets.Where(a => !a.Gated), a => Assert.Contains("/phonon-voices/resolve/", a.Url));
    }

    /// <summary>
    /// A release carries the model beside the application; a reader's own copy, when whole, is
    /// used before it, and with neither the reader's folder is named, where a download would go.
    /// </summary>
    [Fact]
    public void TheModelUsed_IsTheReadersOwnWhenWhole_ElseTheOneAReleaseCarries()
    {
        string own = Path.Combine(_dir, "own"), bundled = Path.Combine(_dir, "bundled");
        Assert.Equal(own, PhononModel.Locate(own, bundled));   // neither: where a download would put it

        Fill(bundled);
        Assert.Equal(bundled, PhononModel.Locate(own, bundled));

        // Half a download in the reader's folder does not hide the model the release carries.
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "config.json"), "x");
        Assert.Equal(bundled, PhononModel.Locate(own, bundled));

        Fill(own);
        Assert.Equal(own, PhononModel.Locate(own, bundled));
        Assert.EndsWith("phonon-6.8m-en", PhononModel.BundledDirectory);
    }

    [Fact]
    public void TheVoiceListIsWhatTheSetupScriptWrites_AndMarksTheInstallComplete()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "voices"));
        foreach (var asset in PhononModel.Assets) File.WriteAllText(Path.Combine(_dir, asset.FileName), "x");
        Assert.False(PhononModel.IsInstalled(_dir));   // every file, but no voice list yet

        PhononModel.WriteVoiceIndex(_dir);

        Assert.True(PhononModel.IsInstalled(_dir));
        string[] lines = File.ReadAllLines(Path.Combine(_dir, "voices.tsv"));
        Assert.Equal(25, lines.Length);
        Assert.Equal("Zoey\ten-us\tfemale", lines[0]);
        Assert.Contains("Maeve\ten-gb\tfemale", lines);
        Assert.False(File.Exists(Path.Combine(_dir, "voices.tsv.part")));
    }

    [Fact]
    public async Task AFileThatIsNotTheOneExpected_IsRefusedAndNothingLooksInstalled()
    {
        using var http = new HttpClient(new Serve(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[4314]) }));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PhononModel.Carried.InstallAsync(_dir, http, hubToken: () => "a-token"));
        Assert.Contains("Checksum", refused.Message);

        Assert.False(PhononModel.IsInstalled(_dir));
        Assert.False(File.Exists(Path.Combine(_dir, "config.json")));
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.part", SearchOption.AllDirectories));
    }

    /// <summary>
    /// The model is gated: its files are asked for with the reader's token and the voices without
    /// it, and with no token nothing is asked for and the message says what to do, without a token in it.
    /// </summary>
    [Fact]
    public async Task TheGatedModel_IsAskedForWithTheToken_AndNotAtAllWithoutOne()
    {
        var asked = new List<(string Url, string? Authorization)>();
        using var http = new HttpClient(new Serve(request =>
        {
            asked.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString()));
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }));

        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => PhononModel.Carried.InstallAsync(_dir, http, hubToken: () => null));
        Assert.Empty(asked);
        Assert.Contains("https://huggingface.co/gradium/phonon-6.8m-en", none.Message);
        Assert.Contains("HF_TOKEN", none.Message);
        Assert.DoesNotContain("/resolve/", none.Message);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PhononModel.Carried.InstallAsync(_dir, http, hubToken: () => "a-token"));
        Assert.Equal("Bearer a-token", Assert.Single(asked).Authorization);
        Assert.DoesNotContain("a-token", refused.Message);
        Assert.Contains("accepted the model's terms", refused.Message);
        Assert.False(PhononModel.IsInstalled(_dir));

        // A voice, which is open, is asked for with no token although one is at hand.
        asked.Clear();
        using var downloader = new DisposableDownloader(new ModelDownloader(_dir, http, () => "a-token"));
        await Assert.ThrowsAsync<HttpRequestException>(() => downloader.Value.DownloadAsync(PhononModel.Assets.First(a => !a.Gated)));
        Assert.Null(Assert.Single(asked).Authorization);
    }

    private static void Fill(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "voices"));
        foreach (var asset in PhononModel.Assets) File.WriteAllText(Path.Combine(directory, asset.FileName), "x");
        PhononModel.WriteVoiceIndex(directory);
    }

    /// <summary>
    /// The larger model speaks when it is chosen and whole. Chosen and not whole, the small one
    /// speaks and the reader is told: never no voice, and never a silent change of model.
    /// </summary>
    [Fact]
    public void TheLargerModel_SpeaksWhenChosenAndWhole_ElseTheSmallOneDoesAndSaysSo()
    {
        string larger = Path.Combine(_dir, "larger"), own = Path.Combine(_dir, "own"), bundled = Path.Combine(_dir, "bundled");
        PhononModelChoice Choose(RailNarratorSettings s) => PhononModel.Choose(s, larger, own, bundled);
        var chosen = new RailNarratorSettings { PhononModelId = "phonon-31m-en" };
        Fill(bundled);

        Assert.Equal(new(bundled, null), Choose(new RailNarratorSettings()));
        var missing = Choose(chosen);
        Assert.Equal(bundled, missing.Directory);
        Assert.Contains("larger voice model is chosen", missing.Problem);

        Fill(larger);
        Assert.Equal(new(larger, null), Choose(chosen));
        Assert.Equal(new(bundled, null), Choose(new RailNarratorSettings()));   // installed is not chosen
        Assert.Equal(new(bundled, null), Choose(new RailNarratorSettings { PhononModelId = "a-model-of-tomorrow" }));

        File.Delete(Path.Combine(larger, "voices", "Maeve.safetensors"));       // a file lost
        Assert.Equal(bundled, Choose(chosen).Directory);

        // With no small model either there is nothing it could say speaks: what is missing is said elsewhere.
        Directory.Delete(bundled, recursive: true);
        Assert.Equal(new(own, null), Choose(chosen));
    }

    /// <summary>A folder named by hand wins while it holds a model, any of Gradium's, with whichever voices.</summary>
    [Fact]
    public void AFolderNamedByHand_IsUsedWhileItHoldsAModel()
    {
        string larger = Path.Combine(_dir, "larger"), own = Path.Combine(_dir, "own"), bundled = Path.Combine(_dir, "bundled"), named = Path.Combine(_dir, "named");
        var settings = new RailNarratorSettings { PhononModelDirectory = named, PhononModelId = "phonon-31m-en" };
        Fill(bundled);
        Fill(larger);

        Directory.CreateDirectory(named);
        File.WriteAllText(Path.Combine(named, "config.json"), "x");
        var half = PhononModel.Choose(settings, larger, own, bundled);
        Assert.Equal(bundled, half.Directory);
        Assert.Contains(named, half.Problem);

        File.WriteAllText(Path.Combine(named, "tokenizer.json"), "x");
        File.WriteAllText(Path.Combine(named, "model.q8.gguf"), "x");
        Assert.Equal(new(named, null), PhononModel.Choose(settings, larger, own, bundled));
    }

    /// <summary>Settings made by hand from the earlier instructions name the larger model's own folder: that is the larger model chosen.</summary>
    [Fact]
    public void TheModelNamed_IsKnownByItsIdOrItsFolder()
    {
        Assert.Equal(PhononModel.Carried, PhononModel.Named(new RailNarratorSettings()));
        Assert.Equal(PhononModel.Larger, PhononModel.Named(new RailNarratorSettings { PhononModelId = "phonon-31m-en" }));
        Assert.Equal(PhononModel.Larger, PhononModel.Named(new RailNarratorSettings { PhononModelDirectory = PhononModel.Larger.DefaultDirectory + Path.DirectorySeparatorChar }));
        Assert.Equal(PhononModel.Carried, PhononModel.Named(new RailNarratorSettings { PhononModelId = "phonon-31m-en", PhononModelDirectory = PhononModel.DefaultDirectory }));
        Assert.Null(PhononModel.Named(new RailNarratorSettings { PhononModelDirectory = _dir }));
    }

    [Fact]
    public async Task TheLargerModel_IsOpenToAnyone_InAFolderOfItsOwn()
    {
        Assert.Equal(71_454_489, PhononModel.Larger.TotalBytes);   // the 29 files as downloaded and verified
        Assert.EndsWith(Path.Combine("rail-narrator", "phonon", "phonon-31m-en"), PhononModel.Larger.DefaultDirectory);
        Assert.Equal(PhononModel.Assets.Select(a => a.FileName), PhononModel.Larger.Assets.Select(a => a.FileName));
        Assert.All(PhononModel.Larger.Assets, a => Assert.False(a.Gated));
        Assert.Contains("Apache-2.0", PhononModel.Larger.Licence);

        // Asked for without the reader's token although there is one.
        var asked = new List<string?>();
        using var http = new HttpClient(new Serve(request =>
        {
            asked.Add(request.Headers.Authorization?.ToString());
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        await Assert.ThrowsAsync<HttpRequestException>(() => PhononModel.Larger.InstallAsync(_dir, http, hubToken: () => "a-token"));
        Assert.Null(Assert.Single(asked));
    }

    /// <summary>Stopped half way, a download keeps the files it finished, looks like no model, and goes on from there.</summary>
    [Fact]
    public async Task AStoppedDownload_KeepsWhatItFinished_AndGoesOnFromThere()
    {
        byte[] first = [1, 2, 3], second = [4, 5, 6, 7];
        static string Digest(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
        var model = new PhononSpeechModel("a-model", "rev", "a licence", Gated: false,
            [("config.json", first.Length, Digest(first)), ("model.q8.gguf", second.Length, Digest(second))]);
        using var cts = new CancellationTokenSource();
        var asked = new List<string>();
        using var http = new HttpClient(new Serve(request =>
        {
            string file = request.RequestUri!.Segments[^1];
            asked.Add(file);
            if (file == "model.q8.gguf") cts.Cancel();   // the reader presses Stop during the second file
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(file == "config.json" ? first : second) };
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.InstallAsync(_dir, http, ct: cts.Token));
        Assert.True(File.Exists(Path.Combine(_dir, "config.json")));
        Assert.False(File.Exists(Path.Combine(_dir, "model.q8.gguf")));
        Assert.Empty(Directory.EnumerateFiles(_dir, "*.part", SearchOption.AllDirectories));
        Assert.False(model.IsInstalled(_dir));

        asked.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => model.InstallAsync(_dir, http));   // the voices served here are not the voices
        Assert.Equal("model.q8.gguf", asked[0]);
        Assert.True(File.Exists(Path.Combine(_dir, "model.q8.gguf")));
        Assert.False(model.IsInstalled(_dir));
    }

    private sealed class DisposableDownloader(ModelDownloader value) : IDisposable
    {
        public ModelDownloader Value => value;
        public void Dispose() => value.Dispose();
    }

    private sealed class Serve(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }
}
