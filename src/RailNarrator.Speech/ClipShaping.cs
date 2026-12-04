using RailNarrator.Domain;

namespace RailNarrator.Speech;

/// <summary>
/// Integrated loudness by ITU-R BS.1770-4 (EBU R128): K-weighting, 400 ms blocks overlapping by 75 %,
/// an absolute gate at −70 LUFS and a relative gate 10 LU below the absolutely gated level.
/// </summary>
/// <remarks>
/// The filter coefficients are derived for the clip's own rate (as libebur128 and pyloudnorm do), so a
/// 24 kHz and a 44.1 kHz clip are measured alike. Every channel is weighted 1, which is the standard
/// for mono and stereo; surround weights are not needed for speech. A clip shorter than one block is
/// measured as one block of its own length.
/// </remarks>
public static class LoudnessMeter
{
    private const double BlockSeconds = 0.4;
    private const double StepSeconds = 0.1;
    private const double AbsoluteGate = -70;
    private const double RelativeGate = -10;

    /// <summary>The clip's integrated loudness in LUFS, or null when no block rises above the absolute gate.</summary>
    public static double? IntegratedLufs(ReadOnlySpan<float> interleaved, int channels, int sampleRate)
    {
        if (channels <= 0 || sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(channels));
        int frames = interleaved.Length / channels;
        if (frames == 0) return null;

        // Cumulative sum of the K-weighted square, all channels summed (weights of 1).
        var cumulative = new double[frames + 1];
        var filters = new KWeighting[channels];
        for (int c = 0; c < channels; c++) filters[c] = new KWeighting(sampleRate);
        for (int i = 0; i < frames; i++)
        {
            double sum = 0;
            for (int c = 0; c < channels; c++)
            {
                double y = filters[c].Next(interleaved[i * channels + c]);
                sum += y * y;
            }
            cumulative[i + 1] = cumulative[i] + sum;
        }

        int block = Math.Min(frames, (int)Math.Round(BlockSeconds * sampleRate));
        int step = Math.Max(1, (int)Math.Round(StepSeconds * sampleRate));
        var powers = new List<double>();
        for (int start = 0; start + block <= frames; start += step)
            powers.Add((cumulative[start + block] - cumulative[start]) / block);

        var aboveAbsolute = powers.Where(z => Lufs(z) > AbsoluteGate).ToList();
        if (aboveAbsolute.Count == 0) return null;
        double relative = Lufs(aboveAbsolute.Average()) + RelativeGate;
        var gated = aboveAbsolute.Where(z => Lufs(z) > relative).ToList();
        return Lufs(gated.Count > 0 ? gated.Average() : aboveAbsolute.Average());
    }

    private static double Lufs(double meanSquare) => meanSquare <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(meanSquare);

    /// <summary>BS.1770's two stages, a high shelf (the head) and a high pass (RLB), as one cascade.</summary>
    private sealed class KWeighting
    {
        private readonly Biquad _shelf, _highPass;

        public KWeighting(int rate)
        {
            // Pre-filter: high shelf, +4 dB above about 1.7 kHz.
            double f0 = 1681.974450955533, gain = 3.999843853973347, q = 0.7071752369554196;
            double k = Math.Tan(Math.PI * f0 / rate);
            double vh = Math.Pow(10, gain / 20), vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1 + k / q + k * k;
            _shelf = new Biquad(
                (vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0,
                2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);

            // RLB: second-order high pass at about 38 Hz.
            f0 = 38.13547087602444; q = 0.5003270373238773;
            k = Math.Tan(Math.PI * f0 / rate);
            a0 = 1 + k / q + k * k;
            _highPass = new Biquad(1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
        }

        public double Next(double x) => _highPass.Next(_shelf.Next(x));
    }

    private sealed class Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        private double _z1, _z2;

        public double Next(double x)
        {
            double y = b0 * x + _z1;
            _z1 = b1 * x - a1 * y + _z2;
            _z2 = b2 * x - a2 * y;
            return y;
        }
    }
}

/// <summary>What is done to each clip from a speech engine before it is cached and played.</summary>
/// <param name="TargetLufs">Integrated loudness every clip is brought to; null leaves the level as it came.</param>
/// <param name="MaxGainDb">The most the level is raised or lowered, so an odd clip is not pumped up.</param>
/// <param name="PeakCeilingDbfs">No sample is raised above this; the gain is lowered to keep under it. Sample peak, not true peak, hence the margin below 0.</param>
/// <param name="RunIn">Kept before the first sample above the threshold, so a soft onset is not cut off. Zero trims to the threshold.</param>
/// <param name="Fade">Raised-cosine fade at each end, so a clip never starts or stops on a step. Zero: none.</param>
/// <param name="MinPauseAfter">The least silence a clip ends with; a clip that already pauses longer keeps its own pause. Zero: none added.</param>
/// <param name="SilenceThreshold">Amplitude below which a frame counts as silence.</param>
/// <param name="ShapeEnds">False leaves both ends as the engine made them: nothing trimmed, faded or added, whatever the run-in, fade and pause say.</param>
public sealed record ClipShape(
    double? TargetLufs = -23,
    double MaxGainDb = 12,
    double PeakCeilingDbfs = -1.5,
    TimeSpan? RunIn = null,
    TimeSpan? Fade = null,
    TimeSpan? MinPauseAfter = null,
    float SilenceThreshold = 0.005f,
    bool ShapeEnds = true)
{
    /// <summary>Bump when the method changes: it is in the provider's revision, so cached clips are made again.</summary>
    /// <remarks>2: loudness alone no longer trims the start; silence after a passage is measured after the gain.</remarks>
    public const int Version = 2;

    public static ClipShape Default { get; } = new();

    /// <summary>Loudness evened out, the ends left as the engine made them.</summary>
    public static ClipShape LoudnessOnly { get; } = new(ShapeEnds: false);

    /// <summary>
    /// What an engine gets until the reader chooses, by what was measured (ADR-0017). A speech server:
    /// both (5.6 to 8.7 LU between passages, 0 to 227 ms of pause, clips that stop mid-sound). Phonon:
    /// loudness only (5.8 LU between passages; its own pauses of 512 to 725 ms and clean ends need
    /// nothing). Anything else, not measured: neither.
    /// </summary>
    public static (bool Loudness, bool Joins) DefaultsFor(string providerId) => providerId switch
    {
        OpenAiSpeechTtsProvider.Id => (true, true),
        PhononTtsProvider.Id => (true, false),
        _ => (false, false),
    };

    /// <summary>
    /// The reader's choices, or the engine's defaults (<see cref="DefaultsFor"/>) where they made none.
    /// Null when neither applies: the engine's clips are then used as they come, under the revision
    /// they always had.
    /// </summary>
    /// <param name="evenLoudness">Bring every passage to one loudness; null for the engine's default.</param>
    /// <param name="smoothJoins">Fade both ends and keep a pause after each passage; null for the engine's default.</param>
    /// <param name="pauseMs">The least pause after a passage when the joins are smoothed.</param>
    /// <param name="providerId">The engine in use.</param>
    public static ClipShape? For(bool? evenLoudness, bool? smoothJoins, int pauseMs, string providerId)
    {
        var defaults = DefaultsFor(providerId);
        bool level = evenLoudness ?? defaults.Loudness, joins = smoothJoins ?? defaults.Joins;
        if (!level && !joins) return null;
        var shape = joins
            ? Default with { MinPauseAfter = TimeSpan.FromMilliseconds(Math.Clamp(pauseMs, 0, 2000)) }
            : LoudnessOnly;
        return level ? shape : shape with { TargetLufs = null };
    }

    public TimeSpan RunInOrDefault => RunIn ?? TimeSpan.FromMilliseconds(10);
    public TimeSpan FadeOrDefault => Fade ?? TimeSpan.FromMilliseconds(10);
    public TimeSpan MinPauseAfterOrDefault => MinPauseAfter ?? TimeSpan.FromMilliseconds(200);

    /// <summary>Names everything that changes the audio, for the cache key.</summary>
    public string Revision => FormattableString.Invariant(
        $"shape{Version}:{(TargetLufs is { } t ? $"lufs{t:0.#}" : "level-as-made")},{(ShapeEnds ? $"runin{RunInOrDefault.TotalMilliseconds:0},fade{FadeOrDefault.TotalMilliseconds:0},pause{MinPauseAfterOrDefault.TotalMilliseconds:0}" : "ends-as-made")}");
}

/// <summary>The shaped clip and what was done to it.</summary>
/// <param name="LeadingFramesTrimmed">Frames removed from the start: the clip's first sample is that much later in the server's audio.</param>
/// <param name="GainDb">The gain applied, or null when the level was left alone.</param>
/// <param name="PauseFramesAdded">Silence appended so the clip ends with at least the minimum pause.</param>
public sealed record ShapedClip(byte[] Pcm, long FrameCount, int LeadingFramesTrimmed, double? GainDb, int PauseFramesAdded);

/// <summary>
/// Makes clips from a server that speaks one passage at a time join evenly when played back to back:
/// one level for every passage, no step at either end, and a pause between passages that is never
/// missing.
/// </summary>
/// <remarks>
/// <para>
/// Measured on ZONOS3 through OpenAI's route (ten passages, 3 December 2026): integrated loudness
/// spread 5.6 LU by passage, the pause a clip ended with ran from 0 to 227 ms, and a clip could stop
/// mid-sound ("Abstract." ended at an amplitude of 0.033). Played gaplessly, those are a jump in level, a
/// click and two passages run together.
/// </para>
/// <para>
/// Nothing here moves a cue: the gain and the fades change no sample's time, the run-in is part of
/// the leading trim (reported in <see cref="ShapedClip.LeadingFramesTrimmed"/>), and the pause is
/// added after the last sample. The level is one gain for the whole clip, so the speech's own rise and
/// fall within a passage is kept.
/// </para>
/// </remarks>
public static class ClipShaping
{
    public static ShapedClip Apply(ReadOnlySpan<byte> pcm, AudioFormat format, ClipShape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        int channels = format.Channels;
        int stride = Pcm.BytesPerSample(format.SampleFormat);
        int frames = pcm.Length / (stride * channels);
        if (frames == 0) return new ShapedClip(pcm.ToArray(), 0, 0, null, 0);

        var (leading, _) = Pcm.MeasureSilence(pcm, format, shape.SilenceThreshold);
        if (leading >= frames) return new ShapedClip(pcm.ToArray(), frames, 0, null, 0); // all silence: nothing to shape

        // The engine's own leading silence is cut back to the run-in; an engine that already trimmed it
        // keeps every sample. With the ends left alone, nothing is cut: a soft onset under the
        // threshold ("sh", a breath) is part of the word.
        int start = shape.ShapeEnds ? Math.Max(0, leading - Frames(shape.RunInOrDefault, format.SampleRate)) : 0;
        int kept = frames - start;

        var content = new float[kept * channels];
        for (int i = 0; i < content.Length; i++)
            content[i] = Pcm.ReadSample(pcm, (start * channels + i) * stride, format.SampleFormat);

        double? gainDb = null;
        if (shape.TargetLufs is { } target && LoudnessMeter.IntegratedLufs(content, channels, format.SampleRate) is { } measured)
        {
            double wanted = Math.Clamp(target - measured, -shape.MaxGainDb, shape.MaxGainDb);
            float peak = 0;
            foreach (float s in content) peak = Math.Max(peak, Math.Abs(s));
            // Raised only as far as the ceiling allows (not at all when the peak is already over it); lowered freely.
            double room = peak > 0 ? shape.PeakCeilingDbfs - 20 * Math.Log10(peak) : wanted;
            gainDb = wanted > 0 ? Math.Min(wanted, Math.Max(room, 0)) : wanted;
            float g = (float)Math.Pow(10, gainDb.Value / 20);
            for (int i = 0; i < content.Length; i++) content[i] *= g;
        }

        // The pause is measured after the gain: low noise at the end that the gain made audible is not
        // counted as silence, so the pause added after it is real silence of the full length.
        int pause = 0;
        if (shape.ShapeEnds)
        {
            int quietEnd = 0;
            while (quietEnd < kept && FrameIsSilent(content, kept - 1 - quietEnd, channels, shape.SilenceThreshold)) quietEnd++;
            pause = Math.Max(0, Frames(shape.MinPauseAfterOrDefault, format.SampleRate) - quietEnd);
        }

        // Raised-cosine fades over the original content only; the appended pause is already silence.
        int fade = shape.ShapeEnds ? Math.Min(Frames(shape.FadeOrDefault, format.SampleRate), kept / 2) : 0;
        for (int f = 0; f < fade; f++)
        {
            float w = (float)(0.5 - 0.5 * Math.Cos(Math.PI * f / fade));
            for (int c = 0; c < channels; c++)
            {
                content[f * channels + c] *= w;
                content[(kept - 1 - f) * channels + c] *= w;
            }
        }

        var bytes = new byte[(kept + pause) * channels * stride];   // the pause is the zeros after the content
        for (int i = 0; i < content.Length; i++) Pcm.WriteSample(bytes, i * stride, format.SampleFormat, content[i]);
        return new ShapedClip(bytes, kept + pause, start, gainDb, pause);
    }

    private static bool FrameIsSilent(float[] samples, int frame, int channels, float threshold)
    {
        for (int c = 0; c < channels; c++)
            if (Math.Abs(samples[frame * channels + c]) >= threshold) return false;
        return true;
    }

    private static int Frames(TimeSpan span, int rate) => (int)Math.Round(span.TotalSeconds * rate);
}

/// <summary>
/// Any speech engine, its clips shaped (<see cref="ClipShaping"/>) before they reach the cache. The
/// shape is in the revision, so turning it on or off makes the audio again; an engine with nothing to
/// shape is not wrapped at all and keeps the revision, and the cached audio, it always had.
/// </summary>
/// <remarks>
/// An engine's own word timings (Phonon's attention, Kokoro's durations) are samples of the clip it
/// returned: they move back by what is trimmed from its start, so each still marks its word. The
/// wrapper does not own the engine; the registry disposes it.
/// </remarks>
public sealed class ShapedTtsProvider(ITtsProvider inner, ClipShape shape) : ITtsProvider
{
    public ITtsProvider Inner { get; } = inner ?? throw new ArgumentNullException(nameof(inner));

    public ClipShape Shape { get; } = shape ?? throw new ArgumentNullException(nameof(shape));

    public string ProviderId => Inner.ProviderId;

    public async Task<TtsCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
    {
        var caps = await Inner.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        // No limit of its own: a long passage is split here and shaped once, joined (see SynthesizeAsync).
        return caps with { ModelRevision = $"{caps.ModelRevision}+{Shape.Revision}", MaxTextChars = 0 };
    }

    public Task<IReadOnlyList<TtsVoice>> ListVoicesAsync(CancellationToken ct = default) => Inner.ListVoicesAsync(ct);

    public async Task<TtsSynthesisResult> SynthesizeAsync(TtsSynthesisRequest request, CancellationToken ct = default)
    {
        // A passage longer than the engine takes is spoken in pieces and joined before it is shaped:
        // shaped piece by piece, it had a pause, fades and a step in level in the middle of a sentence.
        var caps = await Inner.GetCapabilitiesAsync(ct).ConfigureAwait(false);
        var result = await NarrationCoordinator.SynthesizeInPiecesAsync(Inner, request, caps.MaxTextChars, ct).ConfigureAwait(false);
        if (result.IsSilentOrEmpty) return result;
        var shaped = ClipShaping.Apply(result.Pcm.Span, result.Format, Shape);
        long lead = shaped.LeadingFramesTrimmed;
        var timings = lead == 0 ? result.Timings : result.Timings
            .Select(c => c with { StartSample = Math.Max(0, c.StartSample - lead), EndSample = Math.Max(0, c.EndSample - lead) })
            .ToArray();
        var warnings = lead == 0 ? result.Warnings
            : result.Warnings.Append($"Trimmed {result.Format.ToSeconds(lead) * 1000:F0} ms of leading silence.").ToArray();
        return result with { Pcm = shaped.Pcm, FrameCount = shaped.FrameCount, Timings = timings, Warnings = warnings };
    }

    public Task<ProviderSelfTestResult> SelfTestAsync(string voiceId, CancellationToken ct = default) => Inner.SelfTestAsync(voiceId, ct);

    /// <summary>Nothing of its own to release: the engine belongs to the registry.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
