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

/// <summary>What is done to a clip from a speech server before it is cached and played.</summary>
/// <param name="TargetLufs">Integrated loudness every clip is brought to; null leaves the level as it came.</param>
/// <param name="MaxGainDb">The most the level is raised or lowered, so an odd clip is not pumped up.</param>
/// <param name="PeakCeilingDbfs">No sample is raised above this; the gain is lowered to keep under it. Sample peak, not true peak, hence the margin below 0.</param>
/// <param name="RunIn">Kept before the first sample above the threshold, so a soft onset is not cut off.</param>
/// <param name="Fade">Raised-cosine fade at each end, so a clip never starts or stops on a step.</param>
/// <param name="MinPauseAfter">The least silence a clip ends with; a clip that already pauses longer keeps its own pause.</param>
/// <param name="SilenceThreshold">Amplitude below which a frame counts as silence.</param>
public sealed record ClipShape(
    double? TargetLufs = -23,
    double MaxGainDb = 12,
    double PeakCeilingDbfs = -1.5,
    TimeSpan? RunIn = null,
    TimeSpan? Fade = null,
    TimeSpan? MinPauseAfter = null,
    float SilenceThreshold = 0.005f)
{
    /// <summary>Bump when the method changes: it is in the provider's revision, so cached clips are made again.</summary>
    public const int Version = 1;

    public static ClipShape Default { get; } = new();

    public TimeSpan RunInOrDefault => RunIn ?? TimeSpan.FromMilliseconds(10);
    public TimeSpan FadeOrDefault => Fade ?? TimeSpan.FromMilliseconds(10);
    public TimeSpan MinPauseAfterOrDefault => MinPauseAfter ?? TimeSpan.FromMilliseconds(200);

    /// <summary>Names everything that changes the audio, for the cache key.</summary>
    public string Revision => FormattableString.Invariant(
        $"shape{Version}-{(TargetLufs is { } t ? $"{t:0.#}lufs" : "level")}-{RunInOrDefault.TotalMilliseconds:0}-{FadeOrDefault.TotalMilliseconds:0}-{MinPauseAfterOrDefault.TotalMilliseconds:0}");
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

        var (leading, trailing) = Pcm.MeasureSilence(pcm, format, shape.SilenceThreshold);
        if (leading >= frames) return new ShapedClip(pcm.ToArray(), frames, 0, null, 0); // all silence: nothing to shape

        int start = Math.Max(0, leading - Frames(shape.RunInOrDefault, format.SampleRate));
        int kept = frames - start;
        int minPause = Frames(shape.MinPauseAfterOrDefault, format.SampleRate);
        int pause = Math.Max(0, minPause - trailing);

        var samples = new float[(kept + pause) * channels];
        for (int i = 0; i < kept * channels; i++)
            samples[i] = Pcm.ReadSample(pcm, (start * channels + i) * stride, format.SampleFormat);
        var content = samples.AsSpan(0, kept * channels);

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

        // Raised-cosine fades over the original content only; the appended pause is already silence.
        int fade = Math.Min(Frames(shape.FadeOrDefault, format.SampleRate), kept / 2);
        for (int f = 0; f < fade; f++)
        {
            float w = (float)(0.5 - 0.5 * Math.Cos(Math.PI * f / fade));
            for (int c = 0; c < channels; c++)
            {
                content[f * channels + c] *= w;
                content[(kept - 1 - f) * channels + c] *= w;
            }
        }

        var bytes = new byte[samples.Length * stride];
        for (int i = 0; i < samples.Length; i++) Pcm.WriteSample(bytes, i * stride, format.SampleFormat, samples[i]);
        return new ShapedClip(bytes, kept + pause, start, gainDb, pause);
    }

    private static int Frames(TimeSpan span, int rate) => (int)Math.Round(span.TotalSeconds * rate);
}
