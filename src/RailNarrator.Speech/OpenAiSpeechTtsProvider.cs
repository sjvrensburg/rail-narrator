using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RailNarrator.Domain;

namespace RailNarrator.Speech;

/// <summary>Configuration for a speech server that speaks OpenAI's <c>/v1/audio/speech</c> contract.</summary>
/// <param name="BaseUrl">The API's base address, the part before <c>/audio/speech</c> (for example <c>http://127.0.0.1:19191/v1</c>).</param>
/// <param name="Model">The <c>model</c> field. Checked against <c>GET /models</c> when the server lists any.</param>
/// <param name="Voices">The voices offered in the voice list; the contract has no route that lists them. The first is the default.</param>
/// <param name="ApiKey">Sent as a bearer token when given. Never logged and never put in a message.</param>
/// <param name="RequestTimeout">Per-request timeout; synthesis of a long passage is slow next to a web call.</param>
/// <param name="TrimLeadingSilence">Trim silence before the first sample so clip boundaries line up with speech.</param>
public sealed record OpenAiSpeechSettings(
    string BaseUrl,
    string Model,
    IReadOnlyList<string> Voices,
    string? ApiKey = null,
    TimeSpan? RequestTimeout = null,
    bool TrimLeadingSilence = true)
{
    public TimeSpan Timeout => RequestTimeout ?? TimeSpan.FromMinutes(5);

    /// <summary>Splits a comma-separated voice list as the settings file keeps it.</summary>
    public static IReadOnlyList<string> ParseVoices(string? voices)
        => (voices ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal).ToList();
}

/// <summary>
/// Any speech server that answers OpenAI's <c>POST /v1/audio/speech</c>: OpenAI itself, or a local
/// server with an OpenAI-compatible route (ZONOS3's <c>zonos3-server</c>, Kokoro-FastAPI and others).
/// </summary>
/// <remarks>
/// <para>
/// Only the fields of OpenAI's contract are sent: <c>model</c>, <c>input</c>, <c>voice</c> and
/// <c>response_format</c>. <c>speed</c> is never sent: ZONOS3 answers it with a 422, and the
/// application changes speed by time-stretching in any case, so the provider reports no synthesis rate.
/// There is no language, seed or server-specific field: what a server needs beyond the contract is its
/// own default.
/// </para>
/// <para>
/// The audio is asked for as WAV, never <c>pcm</c>. OpenAI's <c>pcm</c> is 24 kHz 16-bit with nothing
/// in the response to say so, and other servers send their own rate and sample format under the same
/// name (ZONOS3: 44.1 kHz float32). Trusting the name would mistime every cue on one server or the
/// other; a WAV header states what came back. A WAV whose sizes are left unset, as a streaming server
/// writes it, is read to the end of the body (<see cref="WavCodec.Parse"/>).
/// </para>
/// <para>
/// No timings: the contract has none. Word highlighting comes from the aligner when it is installed;
/// otherwise each passage is one cue.
/// </para>
/// <para>
/// A server speaks each passage with no regard to the one before, so its clips differ in level and
/// in the pause they end with. The application evens them out around any engine
/// (<see cref="ShapedTtsProvider"/>), on by default for this one.
/// </para>
/// </remarks>
public sealed partial class OpenAiSpeechTtsProvider : ITtsProvider
{
    /// <summary>The provider id, in cache keys and settings.</summary>
    public const string Id = "openai-speech";

    /// <summary>OpenAI's own limit for <c>input</c>.</summary>
    private const int MaxInputChars = 4096;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly OpenAiSpeechSettings _settings;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    // A reference swapped whole: several callers ask at once (the coordinator, the aligner's warm-up,
    // the notices), and a nullable tuple read while another thread wrote it could tear.
    private volatile CachedCapabilities? _cached;
    private bool _disposed;

    public OpenAiSpeechTtsProvider(OpenAiSpeechSettings settings, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.BaseUrl)) throw new ArgumentException("A base address is required.", nameof(settings));
        if (string.IsNullOrWhiteSpace(settings.Model)) throw new ArgumentException("A model is required.", nameof(settings));
        _settings = settings;
        Uri address = NormaliseBaseUrl(settings.BaseUrl);
        if (httpClient is not null) { _http = httpClient; _ownsHttpClient = false; }
        else
        {
            _http = new HttpClient { Timeout = settings.Timeout };
            _ownsHttpClient = true;
        }
        // Relative paths ("models", "audio/speech") resolve below the base only with a trailing slash.
        _http.BaseAddress ??= address;
    }

    public string ProviderId => Id;

    /// <summary>
    /// The server and model, without the key: a change of either is other audio, so it is part of the
    /// cache key. A server that changes the model behind the same name is not seen.
    /// </summary>
    public string ModelRevision => $"openai-speech/{Host}{_http.BaseAddress!.AbsolutePath.TrimEnd('/')}/{_settings.Model}";

    private string Host => _http.BaseAddress!.IsDefaultPort ? _http.BaseAddress.Host : $"{_http.BaseAddress.Host}:{_http.BaseAddress.Port}";

    public async Task<TtsCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
    {
        if (_cached is { } c && Environment.TickCount64 - c.FetchedAt < 60_000) return c.Value;
        string? unavailable = await ProbeAsync(ct).ConfigureAwait(false);
        var caps = new TtsCapabilities(
            ProviderId,
            unavailable is null ? ModelRevision : "openai-speech/unavailable",
            // What is asked for; the rate and sample format that come back are read from the WAV.
            unavailable is null ? [AudioFormat.Mono24000Float32] : [],
            SupportsStreaming: false,
            TimingProvenance.None,
            SupportsSynthesisRate: false,
            MaxTextChars: unavailable is null ? MaxInputChars : 0,
            [],
            unavailable);
        _cached = new CachedCapabilities(caps, Environment.TickCount64);
        return caps;
    }

    /// <summary>
    /// Null when the server can be used, else why not. <c>GET /models</c> is the probe: a refused key
    /// or a server error says the server cannot be used, a list without the model says the model is
    /// wrong, and a server without the route (404) is taken as reachable, since the route is optional
    /// for a speech server. So is 403: a key may be allowed to speak and not to list models (an OpenAI
    /// project key restricted to audio); a key refused outright is then said by the first passage.
    /// </summary>
    private async Task<string?> ProbeAsync(CancellationToken ct)
    {
        try
        {
            using var request = Authorised(new HttpRequestMessage(HttpMethod.Get, "models"));
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden) return null;
            if (!response.IsSuccessStatusCode) return Refusal(response.StatusCode);

            var served = await ServedModelsAsync(response, ct).ConfigureAwait(false);
            if (served.Count > 0 && !served.Contains(_settings.Model, StringComparer.Ordinal))
                return $"{Host} does not serve the speech model '{_settings.Model}' (it serves {string.Join(", ", served.Take(12))}).";
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return $"No answer from the speech server at {Host}.";
        }
    }

    private static async Task<IReadOnlyList<string>> ServedModelsAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var list = await response.Content.ReadFromJsonAsync<ModelList>(JsonOptions, ct).ConfigureAwait(false);
            return list?.Data?.Select(m => m.Id).OfType<string>().ToList() ?? [];
        }
        catch (JsonException) { return []; }
        catch (NotSupportedException) { return []; }
    }

    /// <summary>The configured voices; the contract has no route that lists them.</summary>
    public Task<IReadOnlyList<TtsVoice>> ListVoicesAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<TtsVoice>>(_settings.Voices
            .Select((v, i) => new TtsVoice(v, v, null, null, IsDefault: i == 0)).ToList());

    public async Task<TtsSynthesisResult> SynthesizeAsync(TtsSynthesisRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
            return new TtsSynthesisResult(ReadOnlyMemory<byte>.Empty, request.Format, 0, [], TimingProvenance.None, null, null, ["Empty text."]);

        string voice = !string.IsNullOrWhiteSpace(request.VoiceId) ? request.VoiceId
            : _settings.Voices.FirstOrDefault() ?? throw new InvalidOperationException("No voice is set for the speech server. Add one in Settings ▸ Speech.");

        // A server can answer a sentence with a fraction of a second of near silence (OpenAI did, once
        // in twelve passages; the same text spoke normally three times after). Cached, it would be
        // silence in that place for good: ask once more, then fail the passage rather than keep it.
        bool speaks = request.Text.Any(char.IsLetterOrDigit);
        var wav = await RequestWavAsync(request.Text, voice, ct).ConfigureAwait(false);
        var warnings = new List<string>();
        if (speaks && IsSilent(wav))
        {
            wav = await RequestWavAsync(request.Text, voice, ct).ConfigureAwait(false);
            if (IsSilent(wav))
                throw new InvalidOperationException($"The speech server at {Host} answered this passage with silence twice.");
            warnings.Add("The speech server answered with silence once; asked again.");
        }

        var format = wav.Format;
        byte[] pcm = wav.Pcm;
        long frames = wav.FrameCount;

        if (_settings.TrimLeadingSilence)
        {
            var (trimmed, leading) = Pcm.TrimLeadingSilence(pcm, format, 0.005f);
            if (leading > 0)
            {
                pcm = trimmed;
                frames = format.FramesFromBytes(pcm.Length);
                warnings.Add($"Trimmed {format.ToSeconds(leading) * 1000:F0} ms of leading silence.");
            }
        }
        // No warning for a rate other than the one requested: the contract has no field to ask for
        // one, so every clip would carry it. The clip keeps the rate that came back and the audio
        // engine resamples.

        return new TtsSynthesisResult(pcm, format, frames, [], TimingProvenance.None, null, null, warnings);
    }

    private static bool IsSilent(WavData wav) => Pcm.Peak(wav.Pcm, wav.Format) < ProviderSelfTestResult.SilencePeakThreshold;

    /// <summary>
    /// One request, the body read within the request timeout too: the client's own timeout ends when
    /// the headers arrive, and a server that sent them and then stalled held the passage forever.
    /// </summary>
    private async Task<WavData> RequestWavAsync(string text, string voice, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_settings.Timeout);
        try { return await RequestWavWithinAsync(text, voice, limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Not a cancellation to the caller, which would take it for a seek and stop quietly.
            throw new InvalidOperationException(FormattableString.Invariant(
                $"The speech server at {Host} did not finish the passage within {_settings.Timeout.TotalSeconds:0} s."));
        }
    }

    private async Task<WavData> RequestWavWithinAsync(string text, string voice, CancellationToken ct)
    {
        var body = new SpeechRequest(_settings.Model, text, voice, "wav");
        using var http = Authorised(new HttpRequestMessage(HttpMethod.Post, "audio/speech")
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        });
        using var response = await _http.SendAsync(http, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(await DescribeFailureAsync(response, ct).ConfigureAwait(false));

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        WavData wav;
        try { wav = WavCodec.Parse(bytes); }
        catch (InvalidDataException ex)
        {
            string type = response.Content.Headers.ContentType?.MediaType ?? "no content type";
            throw new InvalidOperationException($"The speech server at {Host} did not return usable WAV audio ({type}): {ex.Message}", ex);
        }
        if (wav.FrameCount == 0) throw new InvalidOperationException($"The speech server at {Host} returned no audio.");
        return wav;
    }

    public async Task<ProviderSelfTestResult> SelfTestAsync(string voiceId, CancellationToken ct = default)
    {
        long start = Environment.TickCount64;
        try
        {
            var caps = await GetCapabilitiesAsync(ct).ConfigureAwait(false);
            if (!caps.IsAvailable)
                return new ProviderSelfTestResult(false, 0, 0, Environment.TickCount64 - start, caps.Unavailable);

            var result = await SynthesizeAsync(new TtsSynthesisRequest(
                "Testing one, two, three.", voiceId, "en", AudioFormat.Mono24000Float32), ct).ConfigureAwait(false);
            float peak = Pcm.Peak(result.Pcm.Span, result.Format);
            string? detail = result.IsSilentOrEmpty ? "The server returned no samples."
                : peak < ProviderSelfTestResult.SilencePeakThreshold ? $"Audio is effectively silent (peak {peak:F5})." : null;
            return new ProviderSelfTestResult(detail is null, result.DurationSeconds, peak, Environment.TickCount64 - start, detail);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new ProviderSelfTestResult(false, 0, 0, Environment.TickCount64 - start, ex.Message);
        }
    }

    private HttpRequestMessage Authorised(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_settings.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey.Trim());
        return request;
    }

    /// <summary>
    /// The endpoint's own problems in its status and host only. A request the server rejected (400,
    /// 422: an unknown voice, a field it does not take) carries its detail, which names what to fix,
    /// with the key taken out should the server echo it.
    /// </summary>
    private async Task<string> DescribeFailureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        if (status is not (400 or 422)) return Refusal(response.StatusCode);
        string detail;
        try { detail = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { detail = ""; }
        detail = WithoutSecrets(ReadableDetail(detail), _settings.ApiKey);
        detail = detail.Trim();
        if (detail.Length > 300) detail = detail[..300] + "…";
        return detail.Length == 0
            ? $"Request rejected ({status}) by the speech server at {Host}."
            : $"Request rejected ({status}) by the speech server at {Host}: {detail}";
    }

    /// <summary>
    /// The sentence a person reads from a rejection: OpenAI's <c>error.message</c>, a FastAPI or
    /// ZONOS3 <c>detail</c> (a string, or a list whose items carry <c>msg</c>), a bare <c>message</c>;
    /// else the body as it came, on one line.
    /// </summary>
    public static string ReadableDetail(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) return m.GetString()!;
                    if (error.ValueKind == JsonValueKind.String) return error.GetString()!;
                }
                if (root.TryGetProperty("detail", out var detail))
                {
                    if (detail.ValueKind == JsonValueKind.String) return detail.GetString()!;
                    if (detail.ValueKind == JsonValueKind.Array)
                    {
                        var messages = detail.EnumerateArray()
                            .Select(d => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("msg", out var msg) && msg.ValueKind == JsonValueKind.String ? msg.GetString() : null)
                            .OfType<string>().ToList();
                        if (messages.Count > 0) return string.Join("; ", messages);
                    }
                }
                if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String) return message.GetString()!;
            }
        }
        catch (JsonException) { }
        return string.Join(' ', body.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>
    /// A rejection's text with anything that may be a key taken out: the key itself, a fragment of it
    /// (its last eight characters, as a masked echo shows them), a bearer token, and any <c>sk-</c>
    /// token or long unbroken run of key-like characters, masked or not.
    /// </summary>
    public static string WithoutSecrets(string text, string? apiKey)
    {
        string key = apiKey?.Trim() ?? "";
        if (key.Length > 0) text = text.Replace(key, "[key]", StringComparison.Ordinal);
        if (key.Length >= 16) text = text.Replace(key[^8..], "[key]", StringComparison.Ordinal);
        return SecretLike().Replace(text, "[key]");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?i)\bbearer\s+\S+|\bsk-[\w\-\*\.]+|[A-Za-z0-9_\-\*]{32,}")]
    private static partial System.Text.RegularExpressions.Regex SecretLike();

    private sealed record CachedCapabilities(TtsCapabilities Value, long FetchedAt);

    private string Refusal(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"API key refused ({(int)status}) by the speech server at {Host}.",
        HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests => $"Out of quota or rate-limited ({(int)status}) at the speech server at {Host}.",
        HttpStatusCode.NotFound => $"Address or model not known (404) at the speech server at {Host}.",
        _ => $"The speech server at {Host} answered {(int)status}.",
    };

    private static Uri NormaliseBaseUrl(string url)
    {
        string trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed.EndsWith('/') ? trimmed : trimmed + "/", UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            throw new ArgumentException($"'{trimmed}' is not an http or https address.", nameof(url));
        return uri;
    }

    private sealed record SpeechRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] string Input,
        [property: JsonPropertyName("voice")] string Voice,
        [property: JsonPropertyName("response_format")] string ResponseFormat);

    private sealed record ModelList([property: JsonPropertyName("data")] List<ModelEntry>? Data);

    private sealed record ModelEntry([property: JsonPropertyName("id")] string? Id);

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        if (_ownsHttpClient) _http.Dispose();
        return ValueTask.CompletedTask;
    }
}
