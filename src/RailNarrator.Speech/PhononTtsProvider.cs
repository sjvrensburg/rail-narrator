using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using RailNarrator.Domain;

namespace RailNarrator.Speech;

/// <summary>Where Phonon is installed and how it should speak.</summary>
/// <param name="LibraryPath">Gradium's C library, <see cref="PhononTtsProvider.LibraryFileName"/> (tools/setup-phonon.sh builds it).</param>
/// <param name="ModelDirectory">The checkpoint folder: config.json, tokenizer.json, model.q8.gguf, voices/.</param>
/// <param name="DefaultVoice">Spoken when the voice asked for is not installed.</param>
/// <param name="Threads">CPU threads. 4 was as fast as 8 on the i7-12700H (ADR-0009).</param>
/// <param name="Seed">Sampling seed, the runtime's own default. Phonon samples noise per frame.</param>
/// <param name="ExtraVoices">
/// Voices kept outside the model folder, the reader's added ones (ADR-0022): each is given to the
/// library by file with <c>ptts_add_voice</c> once the model is open. They are no part of the
/// revision, which keys cached audio.
/// </param>
public sealed record PhononProviderSettings(
    string LibraryPath,
    string ModelDirectory,
    string DefaultVoice = PhononTtsProvider.DefaultVoice,
    int Threads = 4,
    ulong Seed = 4242424242424242,
    bool TrimLeadingSilence = true,
    float SilenceThreshold = 0.005f,
    IReadOnlyList<PhononExtraVoice>? ExtraVoices = null);

/// <summary>A voice file from outside the model folder, as the library is to list it.</summary>
/// <param name="Id">The name the library knows it by, and the voice id.</param>
/// <param name="File">Its safetensors file, anywhere.</param>
/// <param name="Locale">As <c>voices.tsv</c> writes it: <c>en-gb</c>, <c>en-us</c> or <c>en</c>.</param>
/// <param name="Gender"><c>female</c>, <c>male</c>, or empty when not said.</param>
/// <param name="Label">What the reader called it.</param>
public sealed record PhononExtraVoice(string Id, string File, string Locale, string Gender, string Label);

/// <summary>
/// Phonon (Gradium's phonon-6.8m-en), in process through Gradium's own runtime: the engine a release
/// carries, model and voices included (ADR-0009).
/// </summary>
/// <remarks>
/// <para>
/// Measured on the i7-12700H over 40 passages of a real paper: real-time factor 0.061 (Kokoro 0.224
/// on the CPU, 0.258 on WebGPU), model loaded in 57 ms, first audio after 32 ms.
/// </para>
/// <para>
/// The model returns audio only: no word timings (the word aligner measures them, ADR-0018) and no phonemes (the
/// planner's pronunciation dictionary works on text, so it still applies). Its runtime splits a
/// long text into sentences itself. Audio is not repeatable byte for byte between runs, even with
/// the same seed; that is harmless, because a clip is synthesised once and cached, and its word
/// timing is keyed by the clip's own hash.
/// </para>
/// <para>
/// The C library's calls block and must come from one thread at a time, so every call goes through
/// one gate, off the caller's thread. Text normalisation is the runtime's English rules: on the
/// application's already-spoken scripts it changed punctuation only.
/// </para>
/// </remarks>
public sealed class PhononTtsProvider : ITtsProvider
{
    public const string Id = "phonon";

    /// <summary>The voice a first run speaks in: Maeve, a British English adult voice.</summary>
    public const string DefaultVoice = "Maeve";

    /// <summary>
    /// The file cargo builds for Gradium's <c>ptts-ffi</c> crate on this platform: no <c>lib</c>
    /// prefix on Windows.
    /// </summary>
    public static string LibraryFileName
        => OperatingSystem.IsWindows() ? "ptts_ffi.dll" : OperatingSystem.IsMacOS() ? "libptts_ffi.dylib" : "libptts_ffi.so";

    public const int OutputSampleRate = 24000;

    /// <summary>The runtime splits text into sentences itself; this only bounds one request.</summary>
    public const int MaxRequestChars = 8000;

    private readonly PhononProviderSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Native? _native;
    private nint _handle;
    private string? _initError;
    private IReadOnlyList<TtsVoice> _voices = [];
    private Dictionary<string, (string Label, string Reason)> _refused = new(StringComparer.Ordinal);
    private string? _currentVoice;
    private string _revision = "phonon";
    private bool _disposed;

    public PhononTtsProvider(PhononProviderSettings settings)
        => _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    public string ProviderId => Id;

    /// <summary>Installed: the library and the model folder both exist. Says nothing about whether they load.</summary>
    public static bool IsInstalled(string libraryPath, string modelDirectory)
        => File.Exists(libraryPath) && File.Exists(Path.Combine(modelDirectory, "config.json"));

    public async Task<TtsCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
    {
        string? error = await EnsureLoadedAsync(ct).ConfigureAwait(false);
        return new TtsCapabilities(
            Id, _revision,
            [AudioFormat.Mono24000Float32, new AudioFormat(OutputSampleRate, 1, SampleFormat.Int16LittleEndian)],
            SupportsStreaming: false,
            TimingProvenance.None,
            // Rate is the playback engine's (WSOLA), as for Kokoro: the C library has no rate control.
            SupportsSynthesisRate: false,
            MaxRequestChars,
            ["en-GB", "en-US"],
            Unavailable: error);
    }

    public async Task<IReadOnlyList<TtsVoice>> ListVoicesAsync(CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        return _voices;
    }

    public async Task<TtsSynthesisResult> SynthesizeAsync(TtsSynthesisRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await EnsureLoadedAsync(ct).ConfigureAwait(false) is { } error) throw new InvalidOperationException(error);
        if (request.Format.SampleRate != OutputSampleRate)
            throw new InvalidOperationException(
                $"Phonon speaks at {OutputSampleRate} Hz; the caller asked for {request.Format.SampleRate} Hz. Resampling belongs to the audio engine.");
        string text = request.Text.Trim();
        if (text.Length == 0)
            return new TtsSynthesisResult(ReadOnlyMemory<byte>.Empty, request.Format, 0, [], TimingProvenance.None, null, null, ["Empty text."]);
        if (text.Length > MaxRequestChars)
            throw new ArgumentException($"Text exceeds the {MaxRequestChars}-character limit; split it before synthesis.", nameof(request));

        var warnings = new List<string>();
        // A voice of another engine (a document last read with Kokoro restores its voice) is not an
        // error: speak in the default voice and say so.
        string voice = _voices.Any(v => v.Id == request.VoiceId) ? request.VoiceId : _settings.DefaultVoice;
        if (voice != request.VoiceId)
            warnings.Add(_refused.TryGetValue(request.VoiceId, out var why)
                ? $"{Refusal(why)} Spoke in {voice}."
                : $"Phonon has no voice '{request.VoiceId}'; spoke in {voice}.");

        float[] samples;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            samples = await Task.Run(() => Speak(text, voice, ct), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        ct.ThrowIfCancellationRequested();
        if (samples.Length == 0)
            throw new InvalidOperationException("Phonon returned no samples for this text.");

        if (_settings.TrimLeadingSilence)
        {
            // As for Kokoro: the clip's first frame is the start of speech, so a whole-clip cue lines
            // up with what is heard. Never the whole clip: a quiet passage must not vanish.
            int first = 0;
            while (first < samples.Length && Math.Abs(samples[first]) < _settings.SilenceThreshold) first++;
            if (first > 0 && first < samples.Length * 0.9) samples = samples[first..];
        }
        var format = new AudioFormat(OutputSampleRate, 1, request.Format.SampleFormat);
        int stride = Pcm.BytesPerSample(format.SampleFormat);
        var pcm = new byte[samples.Length * stride];
        for (int i = 0; i < samples.Length; i++) Pcm.WriteSample(pcm, i * stride, format.SampleFormat, samples[i]);
        return new TtsSynthesisResult(pcm, format, samples.LongLength, [], TimingProvenance.None, (long)_settings.Seed, "phonon-ptts", warnings);
    }

    /// <summary>
    /// Why a voice of <see cref="PhononProviderSettings.ExtraVoices"/> is not among the voices listed
    /// (the library's own words for a file it refused), or null when it is, or when the model did not load.
    /// </summary>
    public async Task<string?> ExtraVoiceProblemAsync(string voiceId, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        return _refused.TryGetValue(voiceId, out var why) ? why.Reason : null;
    }

    /// <summary>For the reader: each voice of <see cref="PhononProviderSettings.ExtraVoices"/> the library did not take, and why.</summary>
    public async Task<IReadOnlyList<string>> ExtraVoiceProblemsAsync(CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        return _refused.Values.Select(Refusal).ToList();
    }

    private static string Refusal((string Label, string Reason) why) => $"The voice you added ({why.Label}) could not be loaded: {why.Reason}";

    public async Task<ProviderSelfTestResult> SelfTestAsync(string voiceId, CancellationToken ct = default)
    {
        long start = Environment.TickCount64;
        try
        {
            var caps = await GetCapabilitiesAsync(ct).ConfigureAwait(false);
            if (!caps.IsAvailable) return new ProviderSelfTestResult(false, 0, 0, Environment.TickCount64 - start, caps.Unavailable);
            var result = await SynthesizeAsync(new TtsSynthesisRequest("Testing one, two, three.", voiceId, "en-GB", AudioFormat.Mono24000Float32), ct).ConfigureAwait(false);
            float peak = Pcm.Peak(result.Pcm.Span, result.Format);
            string? detail = peak < ProviderSelfTestResult.SilencePeakThreshold ? $"Audio is effectively silent (peak {peak:F5})." : null;
            return new ProviderSelfTestResult(detail is null, result.DurationSeconds, peak, Environment.TickCount64 - start, detail);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new ProviderSelfTestResult(false, 0, 0, Environment.TickCount64 - start, ex.Message); }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_handle != 0 && _native is { } n) n.Free(_handle);
            _handle = 0;
        }
        finally { _gate.Release(); }
    }

    // ---- loading -----------------------------------------------------------------------------------

    /// <summary>Loads the library and the model once; returns why not, or null.</summary>
    private async Task<string?> EnsureLoadedAsync(CancellationToken ct)
    {
        if (_handle != 0) return null;
        if (_initError is not null) return _initError;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_handle != 0 || _initError is not null) return _initError;
            ObjectDisposedException.ThrowIf(_disposed, this);
            _initError = await Task.Run(Load, ct).ConfigureAwait(false);
            return _initError;
        }
        finally { _gate.Release(); }
    }

    private string? Load()
    {
        if (!File.Exists(_settings.LibraryPath))
            return $"Phonon's runtime is not installed at '{_settings.LibraryPath}'. A release of Rail Narrator carries it beside the application; from the source code, tools/setup-phonon.sh builds it.";
        if (!File.Exists(Path.Combine(_settings.ModelDirectory, "config.json")))
            return $"Phonon's model is not installed in '{_settings.ModelDirectory}'. A release of Rail Narrator carries it beside the application; otherwise download it from Models and endpoints ▸ Download Phonon speech model.";
        try
        {
            // The runtime reads its thread count from the environment once, when it first starts.
            if (Environment.GetEnvironmentVariable("RAYON_NUM_THREADS") is null)
                Native.SetEnv("RAYON_NUM_THREADS", Math.Max(1, _settings.Threads).ToString());
            var native = new Native(_settings.LibraryPath);
            nint handle = native.New(_settings.ModelDirectory, "en");
            if (handle == 0) return $"Phonon could not load its model: {native.LastError(0) ?? "no reason given"}.";

            var info = ReadVoiceInfo(Path.Combine(_settings.ModelDirectory, "voices.tsv"));
            var refused = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
            foreach (var extra in _settings.ExtraVoices ?? [])
            {
                if (!native.CanAddVoices)
                    refused[extra.Id] = (extra.Label, "this copy of Phonon's runtime is older than the one that takes a voice from a file (xn-ptts v0.8.5). A release of Rail Narrator carries one that does; from the source code, tools/setup-phonon.sh builds it.");
                else if (native.AddVoice(handle, extra.Id, extra.File))
                    info[extra.Id] = new VoiceInfo(extra.Locale, extra.Gender, extra.Label);
                else
                    refused[extra.Id] = (extra.Label, $"{(native.LastError(handle) ?? "no reason given").TrimEnd('.')}.");
            }
            _refused = refused;
            // Read after the voices are added: a block read before is no longer valid.
            var names = native.Voices(handle);
            string fallback = names.Contains(_settings.DefaultVoice) ? _settings.DefaultVoice : names.FirstOrDefault(n => n != "default") ?? "default";
            _voices = names.Where(n => n != "default" || names.Count == 1)
                .Select(n => info.TryGetValue(n, out var v) ? Describe(n, v, n == fallback) : new TtsVoice(n, n, "en", null, n == fallback))
                .OrderBy(v => v.Language == "en-GB" ? 0 : 1).ThenBy(v => v.DisplayName, StringComparer.Ordinal)
                .ToList();
            _revision = $"phonon/{Fingerprint(_settings.LibraryPath)}/{Fingerprint(Path.Combine(_settings.ModelDirectory, "model.q8.gguf"))}";
            _native = native;
            _handle = handle;
            return null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException)
        {
            return $"Phonon's runtime could not be loaded: {ex.Message}";
        }
    }

    /// <summary>The audio-identifying part of the cache key: what produced it, by content.</summary>
    private static string Fingerprint(string path)
        => File.Exists(path) ? FileDigests.Shared.Sha256Hex(path)[..16] : "missing";

    /// <summary>
    /// A line of <c>voices.tsv</c>: name, locale (<c>en-gb</c>, <c>en-us</c> or <c>en</c>), gender
    /// (empty when not said) and, for a voice the reader added, the name they gave it (ADR-0022).
    /// </summary>
    public readonly record struct VoiceInfo(string Locale, string Gender, string? Label);

    public static Dictionary<string, VoiceInfo> ReadVoiceInfo(string path)
    {
        var info = new Dictionary<string, VoiceInfo>(StringComparer.Ordinal);
        if (!File.Exists(path)) return info;
        foreach (string line in File.ReadLines(path))
        {
            var parts = line.Split('\t');
            if (parts.Length >= 3)
                info[parts[0]] = new VoiceInfo(parts[1], parts[2], parts.Length >= 4 && parts[3].Trim().Length > 0 ? parts[3].Trim() : null);
        }
        return info;
    }

    /// <summary>"Maeve (British, female)"; an added voice by its own name, "Studio (British, female; added)".</summary>
    public static TtsVoice Describe(string id, VoiceInfo info, bool isDefault)
    {
        string accent = info.Locale switch { "en-gb" => "British", "en-us" => "American", _ => "English" };
        string language = info.Locale switch { "en-gb" => "en-GB", "en-us" => "en-US", _ => "en" };
        string? gender = info.Gender.Length > 0 ? info.Gender : null;
        string about = gender is null ? accent : $"{accent}, {gender}";
        return info.Label is { } label
            ? new TtsVoice(id, $"{label} ({about}; added)", language, gender, isDefault)
            : new TtsVoice(id, $"{id} ({about})", language, gender, isDefault);
    }

    // ---- speaking ----------------------------------------------------------------------------------

    private float[] Speak(string text, string voice, CancellationToken ct)
    {
        var native = _native!;
        if (_currentVoice != voice)
        {
            if (!native.SetVoice(_handle, voice)) throw new InvalidOperationException($"Phonon could not switch to {voice}: {native.LastError(_handle)}");
            _currentVoice = voice;
        }
        native.SetSeed(_handle, _settings.Seed);
        var sink = new Sink(ct);
        var handle = GCHandle.Alloc(sink);
        try
        {
            if (!native.Speak(_handle, text, GCHandle.ToIntPtr(handle)) && !ct.IsCancellationRequested)
                throw new InvalidOperationException($"Phonon could not speak this passage: {native.LastError(_handle)}");
        }
        finally { handle.Free(); }
        ct.ThrowIfCancellationRequested();
        return sink.Samples.ToArray();
    }

    /// <summary>Collects one utterance's audio; asks the runtime to stop when cancelled.</summary>
    private sealed class Sink(CancellationToken ct)
    {
        public readonly List<float> Samples = new(OutputSampleRate * 10);
        public readonly CancellationToken Cancellation = ct;
    }

    /// <summary>Called by the runtime, on the thread that called ptts_speak, with each frame's audio.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe byte OnAudio(float* pcm, nuint count, nint user)
    {
        try
        {
            if (GCHandle.FromIntPtr(user).Target is not Sink sink) return 0;
            if (sink.Cancellation.IsCancellationRequested) return 0;
            sink.Samples.AddRange(new ReadOnlySpan<float>(pcm, checked((int)count)));
            return 1;
        }
        catch (Exception)
        {
            return 0;   // nothing may unwind into native code
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PttsResult
    {
        public uint Frames;
        public nuint Samples;
        public double TtfaMs;
        public double TotalMs;
    }

    /// <summary>The C library's entry points (ptts.h of xn-ptts v0.8.5; ptts_add_voice is new in it, the rest the same since v0.7.1), loaded from its path.</summary>
    private sealed unsafe class Native
    {
        private readonly delegate* unmanaged[Cdecl]<byte*, uint, byte*, nint> _new;
        private readonly delegate* unmanaged[Cdecl]<nint, byte*, delegate* unmanaged[Cdecl]<float*, nuint, nint, byte>, nint, PttsResult*, byte> _speak;
        private readonly delegate* unmanaged[Cdecl]<nint, byte*> _voices;
        private readonly delegate* unmanaged[Cdecl]<nint, byte*, byte> _setVoice;
        private readonly delegate* unmanaged[Cdecl]<nint, ulong, void> _setSeed;
        private readonly delegate* unmanaged[Cdecl]<nint, byte*> _lastError;
        private readonly delegate* unmanaged[Cdecl]<nint, void> _free;
        private readonly delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte> _addVoice;
        public Native(string path)
        {
            nint lib = NativeLibrary.Load(path);
            _new = (delegate* unmanaged[Cdecl]<byte*, uint, byte*, nint>)NativeLibrary.GetExport(lib, "ptts_new");
            _speak = (delegate* unmanaged[Cdecl]<nint, byte*, delegate* unmanaged[Cdecl]<float*, nuint, nint, byte>, nint, PttsResult*, byte>)NativeLibrary.GetExport(lib, "ptts_speak");
            _voices = (delegate* unmanaged[Cdecl]<nint, byte*>)NativeLibrary.GetExport(lib, "ptts_voices");
            _setVoice = (delegate* unmanaged[Cdecl]<nint, byte*, byte>)NativeLibrary.GetExport(lib, "ptts_set_voice");
            _setSeed = (delegate* unmanaged[Cdecl]<nint, ulong, void>)NativeLibrary.GetExport(lib, "ptts_set_seed");
            _lastError = (delegate* unmanaged[Cdecl]<nint, byte*>)NativeLibrary.GetExport(lib, "ptts_last_error");
            _free = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(lib, "ptts_free");
            // Absent from a library built before v0.8.5 (a build from source not set up again): it
            // still speaks in the model's own voices.
            _addVoice = NativeLibrary.TryGetExport(lib, "ptts_add_voice", out nint add)
                ? (delegate* unmanaged[Cdecl]<nint, byte*, byte*, byte>)add : null;
        }

        public nint New(string dir, string lang)
        {
            fixed (byte* d = Utf8(dir)) fixed (byte* l = Utf8(lang)) return _new(d, 0 /* PTTS_UNIT_CPU */, l);
        }

        public bool Speak(nint h, string text, nint user)
        {
            PttsResult result;
            fixed (byte* t = Utf8(text)) return _speak(h, t, &OnAudio, user, &result) != 0;
        }

        public bool SetVoice(nint h, string name)
        {
            fixed (byte* n = Utf8(name)) return _setVoice(h, n) != 0;
        }

        public bool CanAddVoices => _addVoice is not null;

        /// <summary>Registers the voice file at <paramref name="path"/> as <paramref name="name"/>; false with ptts_last_error(h) saying why.</summary>
        public bool AddVoice(nint h, string name, string path)
        {
            fixed (byte* n = Utf8(name)) fixed (byte* p = Utf8(path)) return _addVoice(h, n, p) != 0;
        }

        public void SetSeed(nint h, ulong seed) => _setSeed(h, seed);

        public string? LastError(nint h) => Marshal.PtrToStringUTF8((nint)_lastError(h));

        public void Free(nint h) => _free(h);

        /// <summary>The NUL-separated block ptts_voices returns, ended by a second NUL.</summary>
        public List<string> Voices(nint h)
        {
            var names = new List<string>();
            byte* p = _voices(h);
            if (p is null) return names;
            while (*p != 0)
            {
                string name = Marshal.PtrToStringUTF8((nint)p)!;
                names.Add(name);
                p += Encoding.UTF8.GetByteCount(name) + 1;
            }
            return names;
        }

        private static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");

        [DllImport("libc", EntryPoint = "setenv")]
        private static extern int setenv(string name, string value, int overwrite);

        /// <summary>
        /// Sets a variable the native runtime will read. On Linux .NET keeps its own copy of the
        /// environment, which native <c>getenv</c> never sees, so libc's <c>setenv</c> is called; on
        /// Windows .NET writes the process environment itself, where Rust's <c>std::env</c> reads it,
        /// and there is no libc to call.
        /// </summary>
        public static void SetEnv(string name, string value)
        {
            if (OperatingSystem.IsWindows()) Environment.SetEnvironmentVariable(name, value);
            else setenv(name, value, 0);
        }
    }
}
