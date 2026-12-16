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
        Assert.Equal(PhononModel.ModelRevision, Regex.Match(script, "model_rev=\"([0-9a-f]+)\"").Groups[1].Value);
        Assert.Equal(PhononModel.VoicesRevision, Regex.Match(script, "voices_rev=\"([0-9a-f]+)\"").Groups[1].Value);

        var modelFiles = Regex.Matches(script, @"^gated (\S+) ([0-9a-f]{64})$", RegexOptions.Multiline)
            .Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList();
        Assert.Equal(modelFiles, PhononModel.ModelFiles.Select(f => (f.File, f.Sha256)).ToList());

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
        Assert.Contains(PhononModel.Assets, a => a.FileName == "model.q8.gguf" && a.Url.Contains(PhononModel.ModelRevision));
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
        void Fill(string directory)
        {
            Directory.CreateDirectory(Path.Combine(directory, "voices"));
            foreach (var asset in PhononModel.Assets) File.WriteAllText(Path.Combine(directory, asset.FileName), "x");
            PhononModel.WriteVoiceIndex(directory);
        }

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

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PhononModel.InstallAsync(_dir, http, hubToken: () => "a-token"));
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

        var none = await Assert.ThrowsAsync<InvalidOperationException>(() => PhononModel.InstallAsync(_dir, http, hubToken: () => null));
        Assert.Empty(asked);
        Assert.Contains("https://huggingface.co/gradium/phonon-6.8m-en", none.Message);
        Assert.Contains("HF_TOKEN", none.Message);
        Assert.DoesNotContain("/resolve/", none.Message);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PhononModel.InstallAsync(_dir, http, hubToken: () => "a-token"));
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
