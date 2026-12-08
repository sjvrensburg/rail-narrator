using System.Text.Json;
using RailNarrator.Domain;
using Xunit;
using Xunit.Abstractions;

namespace RailNarrator.Speech.Tests;

/// <summary>
/// The word aligner against its reference in Python (tools/cohere-aligner-fixtures.py wrote the
/// fixtures): the label path, the boundary placement and the labels need no model; the audio features
/// and a real passage need the model's files (RAIL_NARRATOR_ALIGNER_MODEL, a directory).
/// </summary>
public sealed class CohereAlignerTests(ITestOutputHelper output)
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "cohere-aligner", name);
    private static JsonElement Json(string name) => JsonDocument.Parse(File.ReadAllText(Fixture(name))).RootElement.Clone();
    private static int[][]? Pairs(JsonElement e)
        => e.ValueKind == JsonValueKind.Null ? null : e.EnumerateArray().Select(p => new[] { p[0].GetInt32(), p[1].GetInt32() }).ToArray();

    [Fact]
    public void TheLabelPath_IsTheReferences_TiesAndTooFewFramesIncluded()
    {
        int cases = 0, refused = 0;
        foreach (var c in Json("ctc-cases.json").GetProperty("paths").EnumerateArray())
        {
            float[] scores = c.GetProperty("scores").EnumerateArray().Select(v => v.GetSingle()).ToArray();
            int[] labels = c.GetProperty("labels").EnumerateArray().Select(v => v.GetInt32()).ToArray();
            var spans = CtcWordPath.LabelSpans(scores, c.GetProperty("frames").GetInt32(), c.GetProperty("vocabulary").GetInt32(),
                labels, c.GetProperty("blank").GetInt32(), c.GetProperty("subsampling").GetInt32());
            var expected = Pairs(c.GetProperty("spans"));
            cases++;
            if (expected is null) { Assert.Null(spans); refused++; continue; }
            Assert.NotNull(spans);
            Assert.Equal(expected.Select(p => (p[0], p[1])), spans);
        }
        Assert.True(cases >= 6 && refused >= 1, "the fixture has a path that is refused and several that are not");
    }

    [Fact]
    public void TheBoundaryPlacement_IsTheReferences_AndNullWhereNoArrangementFits()
    {
        int cases = 0, refused = 0;
        foreach (var c in Json("ctc-cases.json").GetProperty("placements").EnumerateArray())
        {
            double[] starts = c.GetProperty("start_scores").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            double[] ends = c.GetProperty("end_scores").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            var anchors = Pairs(c.GetProperty("anchors"))!.Select(p => (p[0], p[1])).ToArray();
            var placed = CtcWordPath.PlaceWordBoundaries(starts, ends, anchors, c.GetProperty("window").GetDouble(),
                c.GetProperty("penalty").GetDouble(), c.GetProperty("min_duration").GetInt32());
            var expected = Pairs(c.GetProperty("placed"));
            cases++;
            if (expected is null) { Assert.Null(placed); refused++; continue; }
            Assert.NotNull(placed);
            Assert.Equal(expected.Select(p => (p[0], p[1])), placed);
        }
        Assert.True(cases >= 5 && refused >= 1, "the fixture has a placement that is refused and several that are not");
    }

    [Fact]
    public void PlacedWords_KeepTheirOrderAndTheirLeastLength()
    {
        var random = new Random(4);
        double[] starts = Enumerable.Range(0, 400).Select(_ => -random.NextDouble() * 6).ToArray();
        double[] ends = Enumerable.Range(0, 400).Select(_ => -random.NextDouble() * 6).ToArray();
        var anchors = Enumerable.Range(0, 12).Select(w => (w * 30 + 4, w * 30 + 22)).ToArray();

        var placed = CtcWordPath.PlaceWordBoundaries(starts, ends, anchors, 48, 0.05, 6)!;

        for (int w = 0; w < placed.Length; w++)
        {
            Assert.True(placed[w].End - placed[w].Start >= 6);
            if (w > 0) Assert.True(placed[w].Start >= placed[w - 1].End);
            Assert.InRange(placed[w].Start, anchors[w].Item1 - 48, anchors[w].Item1 + 48);
        }
    }

    [Fact]
    public void Labels_AreTheLibrarys_ForWordsADictionaryWouldLack()
    {
        var tokenizer = AlignmentTokenizer.Load(Fixture("tokenizer-mini.json"));
        var expected = JsonSerializer.Deserialize<Dictionary<string, int[]>>(File.ReadAllText(Fixture("tokenizer-mini-words.json")))!;
        Assert.Contains("ggplot2", expected.Keys);
        Assert.Contains("demšar", expected.Keys);
        foreach (var (word, ids) in expected)
            Assert.True(ids.SequenceEqual(tokenizer.Labels(word)), $"'{word}': expected [{string.Join(',', ids)}], got [{string.Join(',', tokenizer.Labels(word))}]");
        Assert.All(expected.Where(e => e.Key.Any(char.IsLetterOrDigit)), e => Assert.NotEmpty(e.Value));
    }

    [Theory]
    [InlineData("Don’t", "dont")]
    [InlineData("co-op", "coop")]
    [InlineData("Straße", "strasse")]
    [InlineData("ΣΟΦΟΣ", "σοφοσ")]
    [InlineData("ﬁnance", "finance")]
    [InlineData("…", "")]
    public void AWord_IsWrittenAsTheModelsLabelsWere(string word, string expected)
        => Assert.Equal(expected, AlignmentTokenizer.Normalise(word));

    [Fact]
    public void TheTransform_IsTheDiscreteFourierTransform()
    {
        var random = new Random(9);
        double[] signal = Enumerable.Range(0, 64).Select(_ => random.NextDouble() - 0.5).ToArray();
        double[] re = [.. signal], im = new double[64];
        Fft.Forward(re, im);
        for (int k = 0; k < 64; k++)
        {
            double expectedRe = 0, expectedIm = 0;
            for (int n = 0; n < 64; n++)
            {
                expectedRe += signal[n] * Math.Cos(-2 * Math.PI * k * n / 64);
                expectedIm += signal[n] * Math.Sin(-2 * Math.PI * k * n / 64);
            }
            Assert.Equal(expectedRe, re[k], 9);
            Assert.Equal(expectedIm, im[k], 9);
        }
    }

    [Theory]
    [InlineData(24000)]
    [InlineData(44100)]
    [InlineData(8000)]
    public void Resampling_KeepsAToneAndItsLength(int rate)
    {
        float[] tone = Enumerable.Range(0, rate).Select(n => (float)(0.5 * Math.Sin(2 * Math.PI * 440 * n / rate))).ToArray();

        float[] resampled = SincResampler.Resample(tone, rate, 16000);

        Assert.InRange(resampled.Length, 15999, 16001);
        // Away from the ends, the same tone at the new rate.
        for (int n = 2000; n < 14000; n += 37)
            Assert.InRange(resampled[n] - 0.5 * Math.Sin(2 * Math.PI * 440 * n / 16000.0), -0.005, 0.005);
    }

    [Fact]
    public void Resampling_RemovesWhatTheLowerRateCannotHold()
    {
        float[] high = Enumerable.Range(0, 24000).Select(n => (float)Math.Sin(2 * Math.PI * 10500 * n / 24000.0)).ToArray();
        float[] resampled = SincResampler.Resample(high, 24000, 16000);
        Assert.True(resampled.Skip(1000).Take(14000).Max(Math.Abs) < 0.02);
    }

    [Fact]
    public void ALongPassage_IsCutOnLabelFramesAtAQuietPoint()
    {
        var manifest = Manifest();
        var audio = new float[16000 * 80];
        var random = new Random(2);
        for (int i = 0; i < audio.Length; i++) audio[i] = (float)(random.NextDouble() - 0.5);
        Array.Clear(audio, 16000 * 32, 4000);            // a pause at 32 s, inside the first piece's last five seconds

        var chunks = CohereForcedAligner.Chunks(audio, manifest).ToArray();

        Assert.True(chunks.Length >= 3);
        Assert.Equal(audio.Length, chunks.Sum(c => c.Length));
        Assert.Equal(0, chunks[0].Start);
        for (int i = 1; i < chunks.Length; i++) Assert.Equal(chunks[i - 1].Start + chunks[i - 1].Length, chunks[i].Start);
        Assert.All(chunks, c => Assert.True(c.Length <= manifest.MaxChunkSamples));
        Assert.All(chunks.SkipLast(1), c => Assert.Equal(0, c.Length % (manifest.HopSize * manifest.Subsampling)));
        Assert.InRange(chunks[0].Length, 16000 * 32, 16000 * 32 + 4000);
        Assert.Single(CohereForcedAligner.Chunks(new float[16000 * 20], manifest));
    }

    [Fact]
    public async Task WithoutItsFiles_TheAlignerIsNotAvailable_AndSaysSoWhenAsked()
    {
        string empty = Directory.CreateTempSubdirectory("rn-aligner-").FullName;
        try
        {
            using var aligner = new CohereForcedAligner(new CohereAlignerSettings(empty));
            Assert.False(await aligner.IsAvailableAsync());
            Assert.EndsWith("missing", aligner.Revision, StringComparison.Ordinal);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                aligner.AlignAsync(new byte[4800 * 4], AudioFormat.Mono24000Float32, "one two"));
            Assert.Contains("not installed", error.Message, StringComparison.Ordinal);
        }
        finally { Directory.Delete(empty, recursive: true); }
    }

    private static CohereAlignerManifest Manifest()
        => new(1, "test", 16000, 512, 400, 160, 128, 0.97, 1e-5, 8, 560000, 80000, 1600, 48, 0.05, 6);

    private static string ModelDirectory => Environment.GetEnvironmentVariable("RAIL_NARRATOR_ALIGNER_MODEL")!;

    private static float[] Floats(string base64)
    {
        byte[] bytes = Convert.FromBase64String(base64);
        var values = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
        return values;
    }

    [CohereAlignerFact]
    public void RealTables_TheFeaturesAreTheReferences()
    {
        var reference = Json("reference.json");
        var manifest = CohereAlignerManifest.Load(ModelDirectory);
        var frontend = LogMelFrontend.Load(Path.Combine(ModelDirectory, CohereForcedAligner.FrontendFile), manifest);

        var (features, valid) = frontend.Features(Floats(reference.GetProperty("signal").GetString()!), dither: false);

        float[] expected = Floats(reference.GetProperty("features").GetString()!);
        Assert.Equal(reference.GetProperty("valid_frames").GetInt32(), valid);
        Assert.Equal(expected.Length, features.Length);
        double worst = 0;
        for (int i = 0; i < expected.Length; i++) worst = Math.Max(worst, Math.Abs(expected[i] - features[i]));
        output.WriteLine($"largest difference from the reference features: {worst:G3}");
        Assert.True(worst < 2e-3, $"features differ from the reference by {worst}");
    }

    [CohereAlignerFact]
    public void RealVocabulary_TheLabelsAreTheLibrarys()
    {
        var tokenizer = AlignmentTokenizer.Load(Path.Combine(ModelDirectory, CohereForcedAligner.TokenizerFile));
        foreach (var entry in Json("reference.json").GetProperty("labels").EnumerateObject())
        {
            int[] expected = entry.Value.EnumerateArray().Select(v => v.GetInt32()).ToArray();
            Assert.True(expected.SequenceEqual(tokenizer.Labels(entry.Name)),
                $"'{entry.Name}': expected [{string.Join(',', expected)}], got [{string.Join(',', tokenizer.Labels(entry.Name))}]");
        }
    }

    [CohereAlignerFact]
    public async Task RealModel_ARealPassage_EveryWordWhereTheReferencePutIt()
    {
        var passage = Json("reference.json").GetProperty("passage");
        var wav = WavCodec.Parse(File.ReadAllBytes(Fixture(passage.GetProperty("file").GetString()!)));
        string script = passage.GetProperty("text").GetString()!;
        double[][] times = passage.GetProperty("times").EnumerateArray().Select(t => new[] { t[0].GetDouble(), t[1].GetDouble() }).ToArray();
        using var aligner = new CohereForcedAligner(new CohereAlignerSettings(ModelDirectory));
        Assert.True(await aligner.IsAvailableAsync());

        var started = System.Diagnostics.Stopwatch.StartNew();
        await aligner.WarmUpAsync();
        double load = started.Elapsed.TotalSeconds;
        started.Restart();
        var aligned = await aligner.AlignAsync(wav.Pcm, wav.Format, script);
        double seconds = wav.Pcm.Length / (double)wav.Format.BytesPerFrame / wav.Format.SampleRate;
        output.WriteLine($"loaded in {load:F2} s; {seconds:F1} s of audio aligned in {started.Elapsed.TotalSeconds:F2} s");

        var words = SpokenWord.Tokenize(script);
        Assert.Equal(words.Count, aligned.Words.Count);
        Assert.Equal(times.Length, aligned.Words.Count);
        double worst = 0;
        for (int w = 0; w < words.Count; w++)
        {
            Assert.Equal(words[w].Range, aligned.Words[w].SpokenRange);
            double start = aligned.Words[w].StartSample / (double)wav.Format.SampleRate;
            double end = aligned.Words[w].EndSample / (double)wav.Format.SampleRate;
            worst = Math.Max(worst, Math.Max(Math.Abs(start - times[w][0]), Math.Abs(end - times[w][1])));
            if (w > 0) Assert.True(aligned.Words[w].StartSample >= aligned.Words[w - 1].EndSample);
            output.WriteLine($"{words[w].Text,-10} {start:F3}-{end:F3}  reference {times[w][0]:F2}-{times[w][1]:F2}");
        }
        // The resampler and the faint noise differ from the reference's, so a frame or two may.
        Assert.True(worst <= 0.0301, $"a word edge is {worst * 1000:F0} ms from the reference");

        // The same audio and script give the same answer.
        var again = await aligner.AlignAsync(wav.Pcm, wav.Format, script);
        Assert.Equal(aligned.Words, again.Words);
    }

    [CohereAlignerFact]
    public async Task RealModel_WordsNoDictionaryHolds_AreTimedToo()
    {
        var passage = Json("reference.json").GetProperty("passage");
        var wav = WavCodec.Parse(File.ReadAllBytes(Fixture(passage.GetProperty("file").GetString()!)));
        using var aligner = new CohereForcedAligner(new CohereAlignerSettings(ModelDirectory));

        // Not what the audio says: only that nothing is refused for want of a pronunciation.
        var aligned = await aligner.AlignAsync(wav.Pcm, wav.Format, "ggplot2 at the 25th, as Demšar 1c says.");

        Assert.Equal(8, aligned.Words.Count);
        Assert.All(aligned.Words, w => Assert.True(w.EndSample > w.StartSample));
    }

    // ---- the files a release carries: tools/fetch-word-aligner.sh ---------------------------

    private static string FetchScript()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string script = Path.Combine(dir.FullName, "tools", "fetch-word-aligner.sh");
            if (File.Exists(script) && File.Exists(Path.Combine(dir.FullName, "RailNarrator.slnx"))) return File.ReadAllText(script);
        }
        throw new InvalidOperationException("tools/fetch-word-aligner.sh not found above the test's folder.");
    }

    /// <summary>Each file the script fetches, with the SHA-256 it must have.</summary>
    private static Dictionary<string, string> FetchedFiles()
        => System.Text.RegularExpressions.Regex.Matches(FetchScript(), @"(?m)^fetch (\S+)\s+([0-9a-f]{64})$")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);

    /// <summary>A branch name would let the hosted files change under a release build; a commit cannot.</summary>
    [Fact]
    public void TheFetchScript_TakesItsFilesFromOneCommit()
    {
        string script = FetchScript();
        Assert.Matches(@"(?m)^repo=""[\w.-]+/[\w.-]+""$", script);
        Assert.Matches(@"(?m)^rev=""[0-9a-f]{40}""$", script);
    }

    /// <summary>
    /// A release's aligner is what that script fetches, so a file the aligner comes to need and the
    /// script does not fetch would leave every release highlighting passages whole.
    /// </summary>
    [Fact]
    public void TheFetchScript_FetchesEveryFileTheAlignerNeeds_AndItsNotice()
    {
        var fetched = FetchedFiles();
        string directory = Directory.CreateTempSubdirectory("rn-aligner-files-").FullName;
        try
        {
            Assert.False(CohereForcedAligner.IsInstalled(directory));
            foreach (string name in fetched.Keys) File.WriteAllBytes(Path.Combine(directory, name), []);
            Assert.True(CohereForcedAligner.IsInstalled(directory));
            // What a release must carry with a changed Apache-2.0 work: the licence and what was changed.
            Assert.Contains("NOTICE.md", fetched.Keys);
            Assert.Contains("LICENSE", fetched.Keys);
            // Not installed until the last file is there: the description is fetched last.
            File.Delete(Path.Combine(directory, CohereAlignerManifest.FileName));
            Assert.False(CohereForcedAligner.IsInstalled(directory));
            File.WriteAllBytes(Path.Combine(directory, CohereAlignerManifest.FileName), []);
            File.Delete(Path.Combine(directory, CohereForcedAligner.EncoderDataFile));
            Assert.False(CohereForcedAligner.IsInstalled(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>
    /// The files hosted for releases are the ones tools/cohere-aligner-model.py writes and these
    /// tests measure: with the recipe's output as the model directory, this holds the script's
    /// digests to it. (The recipe writes no licence text; the script fetches it.)
    /// </summary>
    [CohereAlignerFact]
    public void RealModel_ItsFilesAreTheOnesTheFetchScriptPins()
    {
        foreach (var (name, sha256) in FetchedFiles())
        {
            string path = Path.Combine(ModelDirectory, name);
            if (name == "LICENSE" && !File.Exists(path)) continue;
            Assert.True(File.Exists(path), $"{name} is not in the model directory.");
            using var stream = File.OpenRead(path);
            Assert.Equal(sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)));
        }
    }
}

public sealed class CohereAlignerFactAttribute : FactAttribute
{
    public CohereAlignerFactAttribute()
    {
        string? directory = Environment.GetEnvironmentVariable("RAIL_NARRATOR_ALIGNER_MODEL");
        if (string.IsNullOrEmpty(directory) || !CohereForcedAligner.IsInstalled(directory))
            Skip = "Set RAIL_NARRATOR_ALIGNER_MODEL to the word aligner's directory (tools/cohere-aligner-model.py writes it).";
    }
}
