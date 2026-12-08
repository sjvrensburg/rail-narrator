using System.Numerics;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using RailNarrator.Domain;

namespace RailNarrator.Speech;

/// <summary>Where the aligner's files are, and how many threads a run may use (0: up to four).</summary>
public sealed record CohereAlignerSettings(string ModelDirectory, int Threads = 0);

/// <summary>
/// What <c>aligner.json</c> in the model directory says: the audio frontend's numbers, the limits the
/// word-boundary placement keeps to, and where the files came from.
/// </summary>
public sealed record CohereAlignerManifest(
    int Format, string Revision, int SampleRate, int FftSize, int WindowSize, int HopSize, int FeatureBins,
    double Preemphasis, double Dither, int Subsampling, int MaxChunkSamples, int BoundarySearchSamples,
    int EnergyWindowSamples, double BoundaryWindowFrames, double BoundaryPenalty, int BoundaryMinDurationFrames)
{
    public const int CurrentFormat = 1;
    public const string FileName = "aligner.json";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static CohereAlignerManifest Load(string directory)
    {
        var manifest = JsonSerializer.Deserialize<CohereAlignerManifest>(File.ReadAllText(Path.Combine(directory, FileName)), Json)
            ?? throw new InvalidDataException("The aligner's description is empty.");
        if (manifest.Format != CurrentFormat)
            throw new InvalidDataException($"The aligner's files are in format {manifest.Format}; this version reads format {CurrentFormat}.");
        if (manifest.SampleRate <= 0 || manifest.HopSize <= 0 || manifest.Subsampling <= 0 || manifest.FeatureBins <= 0
            || manifest.WindowSize <= 0 || manifest.FftSize < manifest.WindowSize || !BitOperations.IsPow2(manifest.FftSize)
            || manifest.MaxChunkSamples < manifest.HopSize * manifest.Subsampling * 2)
            throw new InvalidDataException("The aligner's description has a number that cannot be right.");
        return manifest;
    }
}

/// <summary>
/// Word timing by forced alignment with the alignment heads of Cohere Transcribe 2 Nano, in process on
/// ONNX Runtime: the encoder as far as the heads read it (18 of its 24 layers), a label score per 80 ms
/// and a word-boundary score per 10 ms. The decoder is not used and is not among the files.
/// </summary>
/// <remarks>
/// It has no pronunciation dictionary, so no word is refused for want of one. It also cannot say that a
/// timing is wrong: whatever script it is given is placed (see <see cref="CtcWordPath"/>). That the audio
/// speaks the script is the caller's to know, as it was with the aligner before it.
/// <para>
/// Measured on 495 passages of this application's own narration (61 minutes, two engines): every passage
/// aligned; word starts a median 10 ms from Montreal Forced Aligner's and 95 to 97 % within 50 ms; about
/// 0.15 of real time on four CPU threads. A passage longer than the model's 35 s is cut at a quiet point
/// and its scores joined before the words are placed (joined passages of 47 to 59 s: a mean 3 ms from the
/// same passages aligned alone).
/// </para>
/// </remarks>
public sealed class CohereForcedAligner : IForcedAligner, IDisposable
{
    /// <summary>Bump when the audio preparation, the path or the placement changes: it is in <see cref="Revision"/>.</summary>
    public const int PipelineVersion = 1;

    /// <summary>The directory, in the models directory, that holds the aligner's files.</summary>
    public const string DirectoryName = "cohere-aligner";

    public const string EncoderFile = "encoder.onnx";
    /// <summary>The encoder's weights, which its graph names and ONNX Runtime reads from beside it.</summary>
    public const string EncoderDataFile = EncoderFile + ".data";
    public const string HeadsFile = "heads.onnx";
    public const string TokenizerFile = "tokenizer.json";
    public const string FrontendFile = "frontend.f32";

    private readonly CohereAlignerSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lazy<string> _revision;
    private Loaded? _loaded;
    private bool _disposed;

    private sealed record Loaded(CohereAlignerManifest Manifest, LogMelFrontend Frontend, AlignmentTokenizer Tokenizer,
        InferenceSession Encoder, InferenceSession Heads);

    public CohereForcedAligner(CohereAlignerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        // The description names every file's digest, so its own digest stands for the files.
        _revision = new Lazy<string>(() =>
        {
            string manifest = Path.Combine(settings.ModelDirectory, CohereAlignerManifest.FileName);
            return $"cohere-fa/{PipelineVersion}:" + (File.Exists(manifest) ? CacheKey.Sha256Hex(File.ReadAllBytes(manifest)) : "missing");
        });
    }

    /// <summary>True when every file the aligner reads is in <paramref name="directory"/>.</summary>
    public static bool IsInstalled(string directory)
        => !string.IsNullOrEmpty(directory)
           && new[] { CohereAlignerManifest.FileName, EncoderFile, EncoderDataFile, HeadsFile, TokenizerFile, FrontendFile }
               .All(name => File.Exists(Path.Combine(directory, name)));

    public string Revision => _revision.Value;

    public Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(IsInstalled(_settings.ModelDirectory));
    }

    /// <summary>Loads the model (one to two seconds), so the first passage does not wait for it.</summary>
    public async Task WarmUpAsync(CancellationToken ct = default)
    {
        if (_disposed || _loaded is not null || !IsInstalled(_settings.ModelDirectory)) return;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { if (!_disposed) await Task.Run(Load, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            // Said by the alignment that needs it.
        }
        finally { _gate.Release(); }
    }

    public async Task<WordAlignment> AlignAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, string script, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(script);
        if (!IsInstalled(_settings.ModelDirectory))
            throw new InvalidOperationException("Word alignment needs the alignment model, which is not installed.");
        if (!format.IsValid || format.Channels != 1 || pcm.Length == 0 || pcm.Length % format.BytesPerFrame != 0)
            throw new ArgumentException("Alignment requires complete mono PCM frames.");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Closed while this passage waited its turn: do not load the model again.
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await Task.Run(() => Align(pcm, format, script, ct), ct).ConfigureAwait(false);
        }
        catch (OnnxRuntimeException ex)
        {
            throw new InvalidDataException("The alignment model failed (" + ex.Message + ").", ex);
        }
        finally { _gate.Release(); }
    }

    private Loaded Load()
    {
        if (_loaded is { } loaded) return loaded;
        string directory = _settings.ModelDirectory;
        var manifest = CohereAlignerManifest.Load(directory);
        var frontend = LogMelFrontend.Load(Path.Combine(directory, FrontendFile), manifest);
        var tokenizer = AlignmentTokenizer.Load(Path.Combine(directory, TokenizerFile));
        int threads = _settings.Threads > 0 ? _settings.Threads : Math.Clamp(Environment.ProcessorCount, 1, 4);
        // More than four threads bought nothing (measured, 12th-generation i7).
        using var options = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1 };
        var encoder = new InferenceSession(Path.Combine(directory, EncoderFile), options);
        try
        {
            var heads = new InferenceSession(Path.Combine(directory, HeadsFile), options);
            return _loaded = new Loaded(manifest, frontend, tokenizer, encoder, heads);
        }
        catch
        {
            encoder.Dispose();
            throw;
        }
    }

    private WordAlignment Align(ReadOnlyMemory<byte> pcm, AudioFormat format, string script, CancellationToken ct)
    {
        var model = Load();
        var manifest = model.Manifest;
        var words = SpokenWord.Tokenize(script);
        if (words.Count == 0) throw new InvalidDataException("The passage has no words to find.");

        var labels = new List<int>();
        var labelEnds = new int[words.Count];
        for (int w = 0; w < words.Count; w++)
        {
            var ids = model.Tokenizer.Labels(words[w].Text);
            if (ids.Count == 0) throw new InvalidDataException($"The aligner has nothing to listen for in '{words[w].Text}'.");
            labels.AddRange(ids);
            labelEnds[w] = labels.Count;
        }

        int frames = pcm.Length / format.BytesPerFrame;
        var samples = new float[frames];
        int stride = format.BytesPerFrame;
        for (int i = 0; i < frames; i++) samples[i] = Pcm.ReadSample(pcm.Span, i * stride, format.SampleFormat);
        float[] audio = SincResampler.Resample(samples, format.SampleRate, manifest.SampleRate);
        if (audio.Length < 2 * manifest.HopSize) throw new InvalidDataException("The passage is too short to align.");

        // Scores for the whole passage, a piece of at most the model's length at a time.
        var labelScores = new List<float[]>();
        var boundaryScores = new List<float[]>();
        int vocabulary = 0, labelFrames = 0, featureFrames = 0;
        foreach (var (start, length) in Chunks(audio, manifest))
        {
            ct.ThrowIfCancellationRequested();
            var (features, valid) = model.Frontend.Features(audio.AsSpan(start, length));
            var scores = Score(model, features, valid, ct);
            vocabulary = scores.Vocabulary;
            labelScores.Add(scores.Labels);
            boundaryScores.Add(scores.Boundaries);
            labelFrames += scores.Labels.Length / vocabulary;
            featureFrames += valid;
        }
        float[] allLabels = Join(labelScores);
        float[] allBoundaries = Join(boundaryScores);

        var spans = CtcWordPath.LabelSpans(allLabels, labelFrames, vocabulary, labels, model.Tokenizer.Blank, manifest.Subsampling)
            ?? throw new InvalidDataException("The passage's audio is too short for its words.");
        var anchors = new (int Start, int End)[words.Count];
        for (int w = 0; w < words.Count; w++)
            anchors[w] = (spans[w == 0 ? 0 : labelEnds[w - 1]].Start, spans[labelEnds[w] - 1].End);

        // Log-probability of a start and of an end at each feature frame, the last repeated for an end at the very end.
        var starts = new double[featureFrames + 1];
        var ends = new double[featureFrames + 1];
        for (int f = 0; f < featureFrames; f++)
        {
            starts[f] = LogSigmoid(allBoundaries[2 * f]);
            ends[f] = LogSigmoid(allBoundaries[2 * f + 1]);
        }
        starts[featureFrames] = starts[featureFrames - 1];
        ends[featureFrames] = ends[featureFrames - 1];

        var warnings = new List<string>();
        var placed = CtcWordPath.PlaceWordBoundaries(starts, ends, anchors,
            manifest.BoundaryWindowFrames, manifest.BoundaryPenalty, manifest.BoundaryMinDurationFrames);
        if (placed is null)
        {
            placed = anchors;
            warnings.Add("Word edges are to the nearest 80 ms: the finer placement found no arrangement for this passage.");
        }

        double samplesPerFrame = (double)manifest.HopSize / manifest.SampleRate * format.SampleRate;
        var aligned = new AlignedWord[words.Count];
        long previousEnd = 0;
        for (int w = 0; w < words.Count; w++)
        {
            long start = Math.Clamp((long)Math.Round(placed[w].Start * samplesPerFrame), previousEnd, frames);
            long end = Math.Clamp((long)Math.Round(Math.Min(placed[w].End, featureFrames) * samplesPerFrame), start, frames);
            if (end <= start) throw new InvalidDataException($"The aligner found no time for '{words[w].Text}'.");
            aligned[w] = new AlignedWord(words[w].Range, start, end);
            previousEnd = end;
        }
        return new WordAlignment(aligned, warnings);
    }

    private static double LogSigmoid(double x) => x >= 0 ? -Math.Log(1 + Math.Exp(-x)) : x - Math.Log(1 + Math.Exp(x));

    private static float[] Join(List<float[]> parts)
    {
        if (parts.Count == 1) return parts[0];
        var all = new float[parts.Sum(p => (long)p.Length)];
        int at = 0;
        foreach (var part in parts) { part.CopyTo(all, at); at += part.Length; }
        return all;
    }

    /// <summary>
    /// Pieces of at most the model's length, each but the last ending on a label frame at the quietest
    /// tenth of a second of its last five seconds.
    /// </summary>
    public static IEnumerable<(int Start, int Length)> Chunks(float[] audio, CohereAlignerManifest manifest)
    {
        int step = manifest.HopSize * manifest.Subsampling;
        int longest = manifest.MaxChunkSamples / step * step;
        int window = manifest.EnergyWindowSamples;
        int start = 0;
        while (start < audio.Length)
        {
            int end = Math.Min(start + longest, audio.Length);
            if (end < audio.Length)
            {
                int from = Math.Max(start + step, end - manifest.BoundarySearchSamples);
                int quietest = from;
                double least = double.PositiveInfinity;
                for (int offset = from; offset < end - window; offset += step)
                {
                    double energy = 0;
                    for (int i = offset; i < offset + window; i++) energy += audio[i] * (double)audio[i];
                    if (energy < least) (least, quietest) = (energy, offset);
                }
                end = start + Math.Max(step, (quietest - start) / step * step);
            }
            yield return (start, end - start);
            start = end;
        }
    }

    private readonly record struct Scores(float[] Labels, float[] Boundaries, int Vocabulary);

    private static Scores Score(Loaded model, float[] features, int valid, CancellationToken ct)
    {
        int bins = model.Manifest.FeatureBins;
        int frames = features.Length / bins;
        var mask = new bool[frames];
        mask.AsSpan(0, valid).Fill(true);

        using var runOptions = new RunOptions();
        using var stop = ct.Register(() => { try { runOptions.Terminate = true; } catch (ObjectDisposedException) { } });
        try
        {
            using var featureValue = OrtValue.CreateTensorValueFromMemory(features, [1, frames, bins]);
            using var maskValue = OrtValue.CreateTensorValueFromMemory(mask, [1, frames]);
            var given = new Dictionary<string, OrtValue>(StringComparer.Ordinal)
            {
                ["input_features"] = featureValue,
                ["attention_mask"] = maskValue,
            };
            using var encoded = Run(model.Encoder, runOptions, given, ["timestamp_hidden", "boundary_hidden"]);
            given["timestamp_hidden"] = encoded[0];
            given["boundary_hidden"] = encoded[1];
            using var scored = Run(model.Heads, runOptions, given, ["word_timestamp_logits", "word_boundary_logits"]);

            var labelShape = scored[0].GetTensorTypeAndShape().Shape;
            int vocabulary = checked((int)labelShape[^1]);
            int labelFrames = (valid + model.Manifest.Subsampling - 1) / model.Manifest.Subsampling;
            var labels = scored[0].GetTensorDataAsSpan<float>();
            var boundaries = scored[1].GetTensorDataAsSpan<float>();
            if (labels.Length < (long)labelFrames * vocabulary || boundaries.Length < 2L * valid)
                throw new InvalidDataException("The alignment model returned fewer frames than the audio has.");
            return new Scores(labels[..(labelFrames * vocabulary)].ToArray(), boundaries[..(2 * valid)].ToArray(), vocabulary);
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
    }

    /// <summary>Runs a graph, giving each of its inputs the value of that name ("input." in a name is the exporter's).</summary>
    private static IDisposableReadOnlyCollection<OrtValue> Run(
        InferenceSession session, RunOptions options, Dictionary<string, OrtValue> given, string[] wanted)
    {
        var names = session.InputNames;
        var values = new OrtValue[names.Count];
        for (int i = 0; i < names.Count; i++)
            values[i] = given.TryGetValue(Canonical(names[i]), out var value)
                ? value
                : throw new InvalidDataException($"The alignment model asks for '{names[i]}', which is not known.");
        var outputs = wanted.Select(w => session.OutputNames.FirstOrDefault(n => Canonical(n) == w)
            ?? throw new InvalidDataException($"The alignment model has no output '{w}'.")).ToArray();
        return session.Run(options, names, values, outputs);
    }

    private static string Canonical(string name)
        => name.StartsWith("input.", StringComparison.Ordinal) ? name["input.".Length..]
            : name.StartsWith("output.", StringComparison.Ordinal) ? name["output.".Length..] : name;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gate.Wait();
        try
        {
            _loaded?.Encoder.Dispose();
            _loaded?.Heads.Dispose();
            _loaded = null;
        }
        finally { _gate.Release(); }
        // The gate is left for a passage still waiting on it, which then finds the aligner closed.
    }
}

/// <summary>
/// The model's audio features: 128 log-mel bands every 10 ms, each band brought to zero mean and unit
/// variance over the clip. The window and the mel filters are the model's own tables
/// (<c>frontend.f32</c>), not recomputed here.
/// </summary>
public sealed class LogMelFrontend
{
    private readonly float[] _window;     // the model's window, centred in an FFT frame
    private readonly float[] _mel;        // bins × (fft / 2 + 1)
    private readonly int _fft, _hop, _bins;
    private readonly double _preemphasis, _dither;

    private LogMelFrontend(float[] window, float[] mel, CohereAlignerManifest manifest)
    {
        _window = window;
        _mel = mel;
        _fft = manifest.FftSize;
        _hop = manifest.HopSize;
        _bins = manifest.FeatureBins;
        _preemphasis = manifest.Preemphasis;
        _dither = manifest.Dither;
    }

    public static LogMelFrontend Load(string tablesPath, CohereAlignerManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        byte[] bytes = File.ReadAllBytes(tablesPath);
        int spectrum = manifest.FftSize / 2 + 1;
        int expected = manifest.WindowSize + manifest.FeatureBins * spectrum;
        if (bytes.Length != expected * sizeof(float))
            throw new InvalidDataException("The aligner's frontend tables are not the size its description gives.");
        var tables = new float[expected];
        Buffer.BlockCopy(bytes, 0, tables, 0, bytes.Length);
        if (!BitConverter.IsLittleEndian) for (int i = 0; i < tables.Length; i++) tables[i] = BitConverter.Int32BitsToSingle(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(BitConverter.SingleToInt32Bits(tables[i])));
        var window = new float[manifest.FftSize];
        tables.AsSpan(0, manifest.WindowSize).CopyTo(window.AsSpan((manifest.FftSize - manifest.WindowSize) / 2));
        return new LogMelFrontend(window, tables[manifest.WindowSize..], manifest);
    }

    /// <summary>
    /// Features of 16 kHz audio: frames × bins, and how many of the frames are of the audio (the last is
    /// of the padding after it, and is zero).
    /// </summary>
    /// <param name="dither">False leaves out the faint noise added before analysis, for a test that compares numbers.</param>
    public (float[] Features, int Valid) Features(ReadOnlySpan<float> audio, bool dither = true)
    {
        int count = audio.Length;
        int valid = count / _hop;
        if (valid < 2) throw new InvalidDataException("The audio is shorter than two feature frames.");
        int frames = 1 + count / _hop;
        int half = _fft / 2;
        int spectrum = half + 1;

        // Faint noise (so digital silence is not the logarithm of nothing), then pre-emphasis, then
        // half a frame of silence either side so that frame t is centred on sample t × hop.
        var padded = new double[count + _fft];
        var noise = new GaussianNoise((ulong)count);
        double previous = 0;
        for (int i = 0; i < count; i++)
        {
            double x = audio[i] + (dither ? _dither * noise.Next() : 0);
            padded[half + i] = i == 0 ? x : x - _preemphasis * previous;
            previous = x;
        }

        var features = new float[frames * _bins];
        var re = new double[_fft];
        var im = new double[_fft];
        var power = new float[spectrum];
        for (int t = 0; t < frames; t++)
        {
            int offset = t * _hop;
            for (int i = 0; i < _fft; i++) { re[i] = padded[offset + i] * _window[i]; im[i] = 0; }
            Fft.Forward(re, im);
            for (int k = 0; k < spectrum; k++) power[k] = (float)(re[k] * re[k] + im[k] * im[k]);
            for (int b = 0; b < _bins; b++)
            {
                var filter = _mel.AsSpan(b * spectrum, spectrum);
                float sum = 0;
                for (int k = 0; k < spectrum; k++) sum += filter[k] * power[k];
                features[t * _bins + b] = MathF.Log(sum + 5.9604645e-8f);   // 2⁻²⁴
            }
        }

        // Each band to zero mean and unit variance over the audio's own frames; the rest are zero.
        for (int b = 0; b < _bins; b++)
        {
            double mean = 0;
            for (int t = 0; t < valid; t++) mean += features[t * _bins + b];
            mean /= valid;
            double variance = 0;
            for (int t = 0; t < valid; t++) { double d = features[t * _bins + b] - mean; variance += d * d; }
            double deviation = Math.Sqrt(variance / (valid - 1)) + 1e-5;
            for (int t = 0; t < frames; t++)
                features[t * _bins + b] = t < valid ? (float)((features[t * _bins + b] - mean) / deviation) : 0f;
        }
        return (features, valid);
    }

    /// <summary>The same noise for the same length of audio, so a passage aligns the same way twice.</summary>
    private struct GaussianNoise(ulong seed)
    {
        private ulong _state = seed * 0x9E3779B97F4A7C15UL + 0xD1B54A32D192ED03UL;
        private double _spare;
        private bool _hasSpare;

        private double Uniform()
        {
            _state ^= _state >> 12; _state ^= _state << 25; _state ^= _state >> 27;
            return ((_state * 0x2545F4914F6CDD1DUL) >> 11) * (1.0 / (1UL << 53));
        }

        public double Next()
        {
            if (_hasSpare) { _hasSpare = false; return _spare; }
            double u = Math.Max(Uniform(), double.Epsilon), v = Uniform();
            double radius = Math.Sqrt(-2 * Math.Log(u));
            _spare = radius * Math.Sin(2 * Math.PI * v);
            _hasSpare = true;
            return radius * Math.Cos(2 * Math.PI * v);
        }
    }
}

/// <summary>An in-place radix-2 Fourier transform, for the frontend's 512-sample frames.</summary>
public static class Fft
{
    public static void Forward(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int size = 2; size <= n; size <<= 1)
        {
            double angle = -2 * Math.PI / size;
            double stepRe = Math.Cos(angle), stepIm = Math.Sin(angle);
            for (int start = 0; start < n; start += size)
            {
                double wRe = 1, wIm = 0;
                for (int k = 0; k < size / 2; k++)
                {
                    int a = start + k, b = a + size / 2;
                    double tRe = re[b] * wRe - im[b] * wIm, tIm = re[b] * wIm + im[b] * wRe;
                    re[b] = re[a] - tRe; im[b] = im[a] - tIm;
                    re[a] += tRe; im[a] += tIm;
                    (wRe, wIm) = (wRe * stepRe - wIm * stepIm, wRe * stepIm + wIm * stepRe);
                }
            }
        }
    }
}

/// <summary>
/// Rate conversion for the aligner's input: a windowed-sinc low-pass at the lower of the two Nyquist
/// rates. The speech project cannot use the playback resampler (it is in the audio project).
/// </summary>
public static class SincResampler
{
    private const int ZeroCrossings = 16;

    public static float[] Resample(float[] input, int inputRate, int outputRate)
    {
        if (inputRate <= 0 || outputRate <= 0) throw new ArgumentOutOfRangeException(nameof(inputRate));
        if (inputRate == outputRate || input.Length == 0) return input;
        int divisor = (int)BigInteger.GreatestCommonDivisor(inputRate, outputRate);
        int up = outputRate / divisor, down = inputRate / divisor;
        // Output sample n is at input position n × down / up; its fractional part takes one of `up` values.
        double cutoff = Math.Min(1.0, (double)outputRate / inputRate) * 0.95;
        int half = (int)Math.Ceiling(ZeroCrossings / cutoff);
        var kernels = new float[up][];
        for (int phase = 0; phase < up; phase++)
        {
            double fraction = (double)phase / up;
            var kernel = new float[2 * half + 1];
            double sum = 0;
            for (int k = -half; k <= half; k++)
            {
                double x = k - fraction;
                double sinc = Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * cutoff * x) / (Math.PI * cutoff * x);
                double window = Math.Abs(x) >= half ? 0 : 0.5 * (1 + Math.Cos(Math.PI * x / half));
                double value = cutoff * sinc * window;
                kernel[k + half] = (float)value;
                sum += value;
            }
            for (int i = 0; i < kernel.Length; i++) kernel[i] = (float)(kernel[i] / sum);
            kernels[phase] = kernel;
        }

        long length = ((long)input.Length * up + down - 1) / down;
        var output = new float[length];
        for (long n = 0; n < length; n++)
        {
            long position = n * down;
            int centre = (int)(position / up);
            var kernel = kernels[(int)(position % up)];
            int first = Math.Max(0, centre - half), last = Math.Min(input.Length - 1, centre + half);
            double sample = 0;
            for (int i = first; i <= last; i++) sample += input[i] * (double)kernel[i - centre + half];
            output[n] = (float)sample;
        }
        return output;
    }
}
