using RailNarrator.Domain;
using RailNarrator.Speech;
using Xunit;

namespace RailNarrator.Speech.Tests;

/// <summary>
/// The loudness meter against BS.1770's own reference and ffmpeg's <c>ebur128</c>, and the shaping that
/// makes a server's clips join evenly when played back to back.
/// </summary>
public sealed class ClipShapingTests
{
    private static float[] Tone(int rate, double seconds, params (double Hz, double Amplitude)[] parts)
    {
        var x = new float[(int)(seconds * rate)];
        for (int i = 0; i < x.Length; i++)
            foreach (var (hz, a) in parts) x[i] += (float)(a * Math.Sin(2 * Math.PI * hz * i / rate));
        return x;
    }

    private static byte[] Bytes(float[] x, SampleFormat format = SampleFormat.Float32LittleEndian)
    {
        int stride = Pcm.BytesPerSample(format);
        var b = new byte[x.Length * stride];
        for (int i = 0; i < x.Length; i++) Pcm.WriteSample(b, i * stride, format, x[i]);
        return b;
    }

    private static float[] Floats(byte[] b, SampleFormat format = SampleFormat.Float32LittleEndian)
    {
        int stride = Pcm.BytesPerSample(format);
        var x = new float[b.Length / stride];
        for (int i = 0; i < x.Length; i++) x[i] = Pcm.ReadSample(b, i * stride, format);
        return x;
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(24000)]
    public void A997HzSine_ReadsAsTheStandardSays(int rate)
    {
        // BS.1770-4: a full-scale 997 Hz sine in one channel is −3.01 LKFS; here at −20 dB.
        var x = Tone(rate, 2, (997, 0.1));
        Assert.Equal(-23.01, LoudnessMeter.IntegratedLufs(x, 1, rate)!.Value, 1);
    }

    [Theory]
    [InlineData(44100)]
    [InlineData(24000)]
    public void AwayFrom1kHz_TheMeterAgreesWithFfmpeg(int rate)
    {
        // 100 Hz and 6 kHz together exercise both stages of the K-weighting; ffmpeg's ebur128 read
        // −18.0 for this signal and −18.7 for the gated one (a second of silence and a second 20 dB
        // down in the middle), at either rate.
        var tones = Tone(rate, 3, (100, 0.2), (6000, 0.05));
        Assert.Equal(-18.0, LoudnessMeter.IntegratedLufs(tones, 1, rate)!.Value, 0.1);

        var second = tones.AsSpan(0, rate).ToArray();
        float[] gated = [.. second, .. new float[rate], .. second.Select(v => v * 0.1f), .. second];
        Assert.Equal(-18.7, LoudnessMeter.IntegratedLufs(gated, 1, rate)!.Value, 0.1);
    }

    [Fact]
    public void Silence_HasNoLoudness()
        => Assert.Null(LoudnessMeter.IntegratedLufs(new float[24000], 1, 24000));

    [Fact]
    public void TwoPassagesOfDifferentLevel_ComeOutAtOneLoudness()
    {
        var fmt = new AudioFormat(44100, 1, SampleFormat.Int16LittleEndian);
        var quiet = ClipShaping.Apply(Bytes(Tone(44100, 2, (220, 0.03), (660, 0.02)), fmt.SampleFormat), fmt, ClipShape.Default);
        var loud = ClipShaping.Apply(Bytes(Tone(44100, 2, (220, 0.2), (660, 0.1)), fmt.SampleFormat), fmt, ClipShape.Default);

        Assert.True(quiet.GainDb > 0);
        Assert.True(loud.GainDb < 0);
        Assert.Equal(-23, LoudnessMeter.IntegratedLufs(Floats(quiet.Pcm, fmt.SampleFormat), 1, 44100)!.Value, 0.2);
        Assert.Equal(-23, LoudnessMeter.IntegratedLufs(Floats(loud.Pcm, fmt.SampleFormat), 1, 44100)!.Value, 0.2);
    }

    [Fact]
    public void TheGain_StopsAtThePeakCeiling_AndAtItsLimit()
    {
        var fmt = AudioFormat.Mono24000Float32;
        // A click-like clip: loud peaks, little energy, so reaching −23 LUFS would clip it.
        var x = new float[48000];
        for (int i = 0; i < x.Length; i += 2400) x[i] = 0.5f;
        var shaped = ClipShaping.Apply(Bytes(x), fmt, ClipShape.Default);
        Assert.True(Floats(shaped.Pcm).Max(Math.Abs) <= Math.Pow(10, -1.5 / 20) + 1e-4);

        // Very quiet speech is raised by at most 12 dB.
        var faint = ClipShaping.Apply(Bytes(Tone(24000, 2, (220, 0.006))), fmt, ClipShape.Default);
        Assert.Equal(12, faint.GainDb!.Value, 3);
    }

    [Fact]
    public void WithoutATarget_TheLevelIsLeftAlone()
    {
        var x = Tone(24000, 1, (220, 0.3));
        var shaped = ClipShaping.Apply(Bytes(x), AudioFormat.Mono24000Float32, ClipShape.Default with { TargetLufs = null });
        Assert.Null(shaped.GainDb);
        Assert.Equal(0.3f, Floats(shaped.Pcm).Skip(2400).Take(2400).Max(), 2);
    }

    [Fact]
    public void ASoftOnset_KeepsItsRunIn_AndTheClipStartsFromSilence()
    {
        const int rate = 24000;
        // 300 ms of silence, then speech: the cut is 10 ms before the first sample above the threshold.
        float[] x = [.. new float[7200], .. Tone(rate, 1, (220, 0.2)).Select((v, i) => i < 240 ? v * i / 240f : v)];
        var shaped = ClipShaping.Apply(Bytes(x), AudioFormat.Mono24000Float32, ClipShape.Default with { TargetLufs = null });

        var (firstLoud, _) = Pcm.MeasureSilence(Bytes(x), AudioFormat.Mono24000Float32);
        Assert.Equal(firstLoud - 240, shaped.LeadingFramesTrimmed);
        Assert.Equal(0f, Floats(shaped.Pcm)[0]);
    }

    [Fact]
    public void AClipThatStopsMidSound_IsFadedAndGivenItsPause()
    {
        const int rate = 24000;
        // "Abstract." from ZONOS3 ended at an amplitude of 0.033, with no pause after it.
        var x = Tone(rate, 1, (220, 0.2));
        var shaped = ClipShaping.Apply(Bytes(x), AudioFormat.Mono24000Float32, ClipShape.Default with { TargetLufs = null });
        var y = Floats(shaped.Pcm);

        Assert.Equal(4800, shaped.PauseFramesAdded);
        Assert.Equal(x.Length + 4800, shaped.FrameCount);
        Assert.Equal(0f, y[x.Length - 1]);
        Assert.All(y.Skip(x.Length), v => Assert.Equal(0f, v));
    }

    [Fact]
    public void NoiseTheGainMadeAudible_IsNotCountedAsThePause()
    {
        const int rate = 24000;
        // A quiet clip (raised the full 12 dB) ending in 300 ms of noise just under the threshold:
        // raised, it is audible, so the whole minimum pause is added after it as real silence.
        var rng = new Random(7);
        float[] x = [.. Tone(rate, 1, (220, 0.02)), .. Enumerable.Range(0, 7200).Select(_ => (float)(rng.NextDouble() * 2 - 1) * 0.004f)];
        var shaped = ClipShaping.Apply(Bytes(x), AudioFormat.Mono24000Float32, ClipShape.Default);

        Assert.Equal(12, shaped.GainDb!.Value, 1);
        Assert.Equal(4800, shaped.PauseFramesAdded);
    }

    [Fact]
    public void AClipWithItsOwnPause_KeepsIt()
    {
        const int rate = 24000;
        float[] x = [.. Tone(rate, 1, (220, 0.2)), .. new float[9600]]; // 400 ms after the speech
        var shaped = ClipShaping.Apply(Bytes(x), AudioFormat.Mono24000Float32, ClipShape.Default);
        Assert.Equal(0, shaped.PauseFramesAdded);
        Assert.Equal(x.Length, shaped.FrameCount);
    }

    [Fact]
    public void ASilentClip_IsReturnedAsItCame()
    {
        var shaped = ClipShaping.Apply(new byte[9600], AudioFormat.Mono24000Float32, ClipShape.Default);
        Assert.Equal(2400, shaped.FrameCount);
        Assert.Null(shaped.GainDb);
        Assert.Equal(0, shaped.LeadingFramesTrimmed);
    }

    [Fact]
    public void TheRevision_ChangesWithTheTarget()
        => Assert.NotEqual(ClipShape.Default.Revision, (ClipShape.Default with { TargetLufs = null }).Revision);

    [Fact]
    public void ByDefault_EachEngineGetsWhatItWasMeasuredToNeed()
    {
        // A speech server: both. Phonon: loudness only (its own pauses are long and clean). Others: nothing, not wrapped.
        Assert.Equal(ClipShape.Default.Revision, ClipShape.For(null, null, 200, OpenAiSpeechTtsProvider.Id)!.Revision);
        Assert.Equal(ClipShape.LoudnessOnly.Revision, ClipShape.For(null, null, 500, PhononTtsProvider.Id)!.Revision);
        Assert.Null(ClipShape.For(null, null, 500, SpeechProviderIds.Kokoro));
        Assert.Null(ClipShape.For(null, null, 500, SpeechProviderIds.Zonos));

        // The reader's choice holds for any engine.
        Assert.Null(ClipShape.For(false, false, 200, OpenAiSpeechTtsProvider.Id));
        Assert.Null(ClipShape.For(false, null, 500, PhononTtsProvider.Id));
        var kokoro = ClipShape.For(true, true, 350, SpeechProviderIds.Kokoro)!;
        Assert.Equal(-23, kokoro.TargetLufs);
        Assert.Equal(TimeSpan.FromMilliseconds(350), kokoro.MinPauseAfterOrDefault);

        var levelOnly = ClipShape.For(true, false, 200, SpeechProviderIds.Kokoro)!;
        Assert.False(levelOnly.ShapeEnds);
        Assert.Contains("ends-as-made", levelOnly.Revision);

        var joinsOnly = ClipShape.For(false, true, 200, SpeechProviderIds.Kokoro)!;
        Assert.Null(joinsOnly.TargetLufs);
        Assert.Equal(TimeSpan.FromMilliseconds(10), joinsOnly.FadeOrDefault);
    }

    [Fact]
    public void JoinsLeftAlone_TheClipKeepsItsLengthAndEnds()
    {
        // 50 ms of a soft onset under the silence threshold (a breath, an "sh"), then the tone.
        float[] x = [.. Tone(24000, 0.05, (3000, 0.003)), .. Tone(24000, 1, (220, 0.2))];
        var shaped = ClipShaping.Apply(Bytes(x), AudioFormat.Mono24000Float32, ClipShape.LoudnessOnly);
        // Nothing trimmed, faded or added: the onset is part of the word.
        Assert.Equal(0, shaped.LeadingFramesTrimmed);
        Assert.Equal(x.Length, shaped.FrameCount);
        Assert.Equal(0, shaped.PauseFramesAdded);
        float gain = (float)Math.Pow(10, shaped.GainDb!.Value / 20);
        Assert.Equal(x[10] * gain, Floats(shaped.Pcm)[10], 5);
        // Not faded: the last sample is the tone's, raised by the gain.
        Assert.NotEqual(0f, Floats(shaped.Pcm)[^1]);
    }

    /// <summary>An engine with timings of its own, as Phonon and Kokoro return them.</summary>
    private sealed class TimedEngine(float[] clip, IReadOnlyList<TimedCue> timings) : ITtsProvider
    {
        public string ProviderId => "timed";
        public Task<TtsCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
            => Task.FromResult(new TtsCapabilities("timed", "timed/1", [AudioFormat.Mono24000Float32], false,
                TimingProvenance.NativeDuration, true, 1000, ["en"], null));
        public Task<IReadOnlyList<TtsVoice>> ListVoicesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TtsVoice>>([new TtsVoice("v", "v", null, null, true)]);
        public Task<TtsSynthesisResult> SynthesizeAsync(TtsSynthesisRequest request, CancellationToken ct = default)
            => Task.FromResult(new TtsSynthesisResult(Bytes(clip), AudioFormat.Mono24000Float32, clip.Length, timings,
                TimingProvenance.NativeDuration, null, null, []));
        public Task<ProviderSelfTestResult> SelfTestAsync(string voiceId, CancellationToken ct = default) => throw new NotSupportedException();
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }

    private static TimedCue Word(long start, long end) => new(start, end, null, [], CueGranularity.Word, null, []);

    [Fact]
    public async Task AnEnginesOwnWordTimings_MoveWithWhatIsTrimmed()
    {
        // 100 ms of silence before the speech: the shaping keeps 10 ms of it, so 90 ms (2160 frames) go.
        float[] clip = [.. new float[2400], .. Tone(24000, 1, (220, 0.2))];
        var engine = new TimedEngine(clip, [Word(2400, 12000), Word(12000, 26400)]);
        await using var shaped = new ShapedTtsProvider(engine, ClipShape.Default);

        var result = await shaped.SynthesizeAsync(new TtsSynthesisRequest("Two words.", "v", "en", AudioFormat.Mono24000Float32));

        var (first, _) = Pcm.MeasureSilence(Bytes(clip), AudioFormat.Mono24000Float32);
        long trimmed = first - 240;
        Assert.Equal([2400 - trimmed, 12000 - trimmed], result.Timings.Select(c => c.StartSample));
        Assert.Equal([12000 - trimmed, 26400 - trimmed], result.Timings.Select(c => c.EndSample));
        Assert.Equal(TimingProvenance.NativeDuration, result.TimingProvenance);
    }

    /// <summary>An engine with a short text limit whose every clip stops mid-sound, as ZONOS3's could.</summary>
    private sealed class ShortLimitEngine : ITtsProvider
    {
        public List<string> Texts { get; } = [];
        public string ProviderId => "short";
        public Task<TtsCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
            => Task.FromResult(new TtsCapabilities("short", "short/1", [AudioFormat.Mono24000Float32], false,
                TimingProvenance.None, true, 20, ["en"], null));
        public Task<IReadOnlyList<TtsVoice>> ListVoicesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TtsVoice>>([new TtsVoice("v", "v", null, null, true)]);
        public Task<TtsSynthesisResult> SynthesizeAsync(TtsSynthesisRequest request, CancellationToken ct = default)
        {
            Texts.Add(request.Text);
            var clip = Tone(24000, 0.5, (220, 0.2));
            return Task.FromResult(new TtsSynthesisResult(Bytes(clip), AudioFormat.Mono24000Float32, clip.Length, [],
                TimingProvenance.None, null, null, []));
        }
        public Task<ProviderSelfTestResult> SelfTestAsync(string voiceId, CancellationToken ct = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task APassageLongerThanTheEngineTakes_IsShapedOnce_Joined()
    {
        var engine = new ShortLimitEngine();
        await using var shaped = new ShapedTtsProvider(engine, ClipShape.Default);
        Assert.Equal(0, (await shaped.GetCapabilitiesAsync()).MaxTextChars);   // the wrapper splits; the caller need not

        var result = await shaped.SynthesizeAsync(new TtsSynthesisRequest(
            "First part of it. Second part of it. Third part.", "v", "en", AudioFormat.Mono24000Float32));

        Assert.Equal(3, engine.Texts.Count);
        Assert.All(engine.Texts, t => Assert.True(t.Length <= 20));
        // Three 0.5 s pieces back to back, one pause at the end only: no silence and no fade at the joins.
        var y = Floats(result.Pcm.ToArray());
        Assert.Equal(3 * 12000 + 4800, result.FrameCount);
        Assert.True(Math.Abs(y[12000 + 3]) > 0.01f || Math.Abs(y[12000 + 6]) > 0.01f);
        Assert.True(y.Skip(11000).Take(2000).Max() > 0.1f);
    }

    [Fact]
    public async Task TheWrapper_IsTheEngineUnderAnotherRevision_AndLeavesItToTheRegistry()
    {
        var engine = new TimedEngine(Tone(24000, 1, (220, 0.2)), []);
        var shaped = new ShapedTtsProvider(engine, ClipShape.Default);

        var caps = await shaped.GetCapabilitiesAsync();
        Assert.Equal("timed", shaped.ProviderId);
        Assert.Equal($"timed/1+{ClipShape.Default.Revision}", caps.ModelRevision);
        Assert.Equal(TimingProvenance.NativeDuration, caps.NativeTiming);
        Assert.Equal("v", Assert.Single(await shaped.ListVoicesAsync()).Id);

        await shaped.DisposeAsync();
        Assert.False(engine.Disposed);
    }

    [Fact]
    public async Task PassagesAsLoudAsTheEngineMadeThem_ComeOutAtOneLevel()
    {
        foreach (double amplitude in new[] { 0.03, 0.3 })
        {
            await using var shaped = new ShapedTtsProvider(new TimedEngine(Tone(24000, 2, (220, amplitude)), []), ClipShape.Default);
            var result = await shaped.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "v", "en", AudioFormat.Mono24000Float32));
            var speech = Floats(result.Pcm.ToArray()).Take(48000).ToArray(); // not the pause after it
            Assert.Equal(-23, LoudnessMeter.IntegratedLufs(speech, 1, 24000)!.Value, 0.2);
        }
    }
}
