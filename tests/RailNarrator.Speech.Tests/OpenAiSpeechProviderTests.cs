using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using RailNarrator.Domain;
using RailNarrator.Speech;
using Xunit;

namespace RailNarrator.Speech.Tests;

/// <summary>
/// A speech server with OpenAI's <c>/v1/audio/speech</c> route, against a stubbed transport. The
/// responses are shaped as ZONOS3's <c>zonos3-server</c> answered them on the reference machine.
/// </summary>
public sealed class OpenAiSpeechProviderTests
{
    private const string Key = "sk-test-0123456789";

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(string Path, string? Authorization, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Requests.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            return respond(request);
        }
    }

    private static OpenAiSpeechTtsProvider Provider(StubHandler handler, string model = "zonos3", string? key = null,
        string baseUrl = "http://127.0.0.1:19191/v1", params string[] voices)
        => new(new OpenAiSpeechSettings(baseUrl, model, voices.Length == 0 ? ["default_b78b"] : voices, key),
            new HttpClient(handler));

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Wav(byte[] wav)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(wav) };
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
        return response;
    }

    /// <summary>16-bit mono tone at 44.1 kHz, what ZONOS3 returns for <c>response_format: wav</c>; loud from its first frame, so nothing is trimmed.</summary>
    private static byte[] Int16Tone(int frames, int sampleRate = 44100)
    {
        var pcm = new byte[frames * 2];
        for (int i = 0; i < frames; i++)
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)(10000 * Math.Cos(2 * Math.PI * 220 * i / sampleRate)));
        return WavCodec.Write(new AudioFormat(sampleRate, 1, SampleFormat.Int16LittleEndian), pcm);
    }

    [Fact]
    public async Task Synthesis_SendsOnlyTheContractsFields_AndAsksForWav()
    {
        var handler = new StubHandler(_ => Wav(Int16Tone(4410)));
        await using var tts = Provider(handler, key: Key);

        await tts.SynthesizeAsync(new TtsSynthesisRequest("Probability of A given B.", "default_b78b", "en-GB",
            AudioFormat.Mono24000Float32, Speed: 1.0, Seed: 7));

        var (path, authorization, body) = Assert.Single(handler.Requests);
        Assert.Equal("/v1/audio/speech", path);
        Assert.Equal($"Bearer {Key}", authorization);
        using var json = JsonDocument.Parse(body!);
        var fields = json.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
        // ZONOS3 answers "speed" with a 422, and a seed or language is no part of the contract.
        Assert.Equal(["input", "model", "response_format", "voice"], fields);
        Assert.Equal("wav", json.RootElement.GetProperty("response_format").GetString());
        Assert.Equal("zonos3", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("default_b78b", json.RootElement.GetProperty("voice").GetString());
    }

    [Fact]
    public async Task TheWavHeader_SaysWhatCameBack_NotTheRequest()
    {
        var handler = new StubHandler(_ => Wav(Int16Tone(4410)));
        await using var tts = Provider(handler);

        var result = await tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "default_b78b", "en", AudioFormat.Mono24000Float32));

        Assert.Equal(new AudioFormat(44100, 1, SampleFormat.Int16LittleEndian), result.Format);
        Assert.Equal(4410, result.FrameCount);
        Assert.Equal(TimingProvenance.None, result.TimingProvenance);
        Assert.Empty(result.Timings);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("Hz", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AStreamedWav_WithItsSizesUnset_IsReadToTheEnd()
    {
        // A server that streams its WAV cannot know the length when it writes the header.
        byte[] wav = Int16Tone(2400, 24000);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(4), uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(40), uint.MaxValue);
        await using var tts = Provider(new StubHandler(_ => Wav(wav)));

        var result = await tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "alloy", "en", AudioFormat.Mono24000Float32));

        Assert.Equal(24000, result.Format.SampleRate);
        Assert.Equal(2400, result.FrameCount);
    }

    [Fact]
    public async Task RawPcm_IsRefused_NotGuessedAt()
    {
        // A body without a header could be any rate and sample format; reading it as one would mistime every cue.
        var raw = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[9600]) };
        raw.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/pcm");
        await using var tts = Provider(new StubHandler(_ => raw));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "alloy", "en", AudioFormat.Mono24000Float32)));
        Assert.Contains("did not return usable WAV", ex.Message);
        Assert.Contains("audio/pcm", ex.Message);
    }

    [Fact]
    public async Task ARejectedRequest_SaysWhy_WithoutTheKey()
    {
        var handler = new StubHandler(_ => Json($"{{\"detail\":\"unknown voice 'nope' (auth {Key})\"}}", HttpStatusCode.BadRequest));
        await using var tts = Provider(handler, key: Key);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "nope", "en", AudioFormat.Mono24000Float32)));
        Assert.Contains("unknown voice 'nope'", ex.Message);
        Assert.Contains("127.0.0.1:19191", ex.Message);
        Assert.DoesNotContain(Key, ex.Message);
    }

    [Fact]
    public async Task ARejection_IsSaidInTheServersOwnSentence_NotItsJson()
    {
        // As OpenAI answered an unknown voice on 4 December 2026.
        const string openAi = """
            {
              "error": {
                "message": "Invalid value: 'nope'. Supported values are: 'alloy', 'echo'.",
                "type": "invalid_request_error",
                "param": "voice",
                "code": "invalid_value"
              }
            }
            """;
        await using var tts = Provider(new StubHandler(_ => Json(openAi, HttpStatusCode.BadRequest)), baseUrl: "https://api.openai.com/v1");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "nope", "en", AudioFormat.Mono24000Float32)));
        Assert.Equal("Request rejected (400) by the speech server at api.openai.com: Invalid value: 'nope'. Supported values are: 'alloy', 'echo'.", ex.Message);

        // FastAPI's validation list, and a body that is not JSON, on one line.
        Assert.Equal("field required; value is not a valid enumeration member",
            OpenAiSpeechTtsProvider.ReadableDetail("""{"detail":[{"loc":["body","input"],"msg":"field required"},{"msg":"value is not a valid enumeration member"}]}"""));
        Assert.Equal("bad request here", OpenAiSpeechTtsProvider.ReadableDetail("bad request\n  here\n"));
    }

    [Fact]
    public async Task ARefusedKey_IsSaidByStatusAndHost_NeverByTheBody()
    {
        var handler = new StubHandler(_ => Json($"{{\"error\":\"key {Key} is not valid\"}}", HttpStatusCode.Unauthorized));
        await using var tts = Provider(handler, key: Key, baseUrl: "https://api.openai.com/v1");

        var caps = await tts.GetCapabilitiesAsync();
        Assert.False(caps.IsAvailable);
        Assert.Equal("API key refused (401) by the speech server at api.openai.com.", caps.Unavailable);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "alloy", "en", AudioFormat.Mono24000Float32)));
        Assert.DoesNotContain(Key, ex.Message);
        Assert.Contains("401", ex.Message);
    }

    [Fact]
    public async Task TheProbe_ChecksTheModelAgainstTheServersList()
    {
        const string models = """{"data":[{"id":"zonos3","object":"model"}],"object":"list"}""";
        await using (var served = Provider(new StubHandler(_ => Json(models))))
        {
            var caps = await served.GetCapabilitiesAsync();
            Assert.True(caps.IsAvailable);
            Assert.False(caps.SupportsSynthesisRate);
            Assert.Equal(TimingProvenance.None, caps.NativeTiming);
            Assert.Equal(4096, caps.MaxTextChars);
        }
        await using (var other = Provider(new StubHandler(_ => Json(models)), model: "tts-1"))
        {
            var caps = await other.GetCapabilitiesAsync();
            Assert.False(caps.IsAvailable);
            Assert.Contains("'tts-1'", caps.Unavailable);
            Assert.Contains("zonos3", caps.Unavailable);
        }
    }

    [Fact]
    public async Task AServerWithoutTheModelsRoute_IsReachable_AndOneThatDoesNotAnswerIsNot()
    {
        await using (var noRoute = Provider(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))))
            Assert.True((await noRoute.GetCapabilitiesAsync()).IsAvailable);

        await using var down = Provider(new StubHandler(_ => throw new HttpRequestException("connection refused")));
        var caps = await down.GetCapabilitiesAsync();
        Assert.False(caps.IsAvailable);
        Assert.Equal("No answer from the speech server at 127.0.0.1:19191.", caps.Unavailable);
    }

    [Fact]
    public async Task AKeyThatMayNotListModels_CanStillSpeak()
    {
        // An OpenAI project key restricted to audio: 403 on /models, 200 on /audio/speech.
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath.EndsWith("/models")
            ? Json("""{"error":{"message":"insufficient permissions"}}""", HttpStatusCode.Forbidden)
            : Wav(Int16Tone(4410)));
        await using var tts = Provider(handler, key: Key, baseUrl: "https://api.openai.com/v1");

        Assert.True((await tts.GetCapabilitiesAsync()).IsAvailable);
        var result = await tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "alloy", "en", AudioFormat.Mono24000Float32));
        Assert.Equal(4410, result.FrameCount);
    }

    /// <summary>A body that never finishes: the headers came, then the server stalled.</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task AServerThatStallsMidAnswer_FailsThePassageWithinTheTimeout()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) });
        await using var tts = new OpenAiSpeechTtsProvider(
            new OpenAiSpeechSettings("http://127.0.0.1:19191/v1", "zonos3", ["v"], RequestTimeout: TimeSpan.FromMilliseconds(300)),
            new HttpClient(handler));

        // Not a cancellation, which the coordinator would take for a seek and drop quietly.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tts.SynthesizeAsync(new TtsSynthesisRequest("Hello.", "v", "en", AudioFormat.Mono24000Float32)));
        Assert.Contains("did not finish the passage", ex.Message);
    }

    [Fact]
    public void ARejection_LosesAnythingThatMayBeAKey()
    {
        const string key = "sk-proj-AbCdEfGh0123456789ZyXwVuTs";
        Assert.Equal("bad key [key] given", OpenAiSpeechTtsProvider.WithoutSecrets("bad key sk-proj-****VuTs given", null));
        Assert.Equal("ends in [key]", OpenAiSpeechTtsProvider.WithoutSecrets("ends in ZyXwVuTs", key));   // its last eight
        Assert.Equal("header [key]", OpenAiSpeechTtsProvider.WithoutSecrets("header Bearer abc.def", null));
        Assert.Equal("token [key]", OpenAiSpeechTtsProvider.WithoutSecrets("token " + new string('a', 40), null));
        Assert.Equal("unknown voice 'nope'", OpenAiSpeechTtsProvider.WithoutSecrets("unknown voice 'nope'", key));
    }

    [Fact]
    public async Task TheRevision_NamesServerAndModel_NotTheKey()
    {
        // The revision is in the audio's cache key: another server or model is other audio.
        await using var a = Provider(new StubHandler(_ => Json("{}")), key: Key);
        await using var b = Provider(new StubHandler(_ => Json("{}")), model: "kokoro", key: Key);
        Assert.Equal("openai-speech/127.0.0.1:19191/v1/zonos3", a.ModelRevision);
        Assert.NotEqual(a.ModelRevision, b.ModelRevision);
        Assert.DoesNotContain(Key, a.ModelRevision);
    }

    /// <summary>What OpenAI once answered a whole sentence with: 0.3 s at a peak of 0.0019.</summary>
    private static byte[] NearSilence() => WavCodec.Write(new AudioFormat(24000, 1, SampleFormat.Int16LittleEndian),
        Enumerable.Range(0, 7200).SelectMany(i => BitConverter.GetBytes((short)(i % 2 == 0 ? 60 : -60))).ToArray());

    [Fact]
    public async Task ASilentAnswer_IsAskedAgain_AndTheSpokenOneKept()
    {
        int call = 0;
        var handler = new StubHandler(_ => Wav(call++ == 0 ? NearSilence() : Int16Tone(4410)));
        await using var tts = Provider(handler);

        var result = await tts.SynthesizeAsync(new TtsSynthesisRequest("Finite-sample properties are examined by simulation.", "default_b78b", "en", AudioFormat.Mono24000Float32));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(4410, result.FrameCount);
        Assert.Contains(result.Warnings, w => w.Contains("silence once", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SilenceTwice_FailsThePassage_RatherThanKeepIt()
    {
        var handler = new StubHandler(_ => Wav(NearSilence()));
        await using var tts = Provider(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tts.SynthesizeAsync(new TtsSynthesisRequest("Finite-sample properties.", "default_b78b", "en", AudioFormat.Mono24000Float32)));
        Assert.Contains("silence twice", ex.Message);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task TheVoices_AreTheConfiguredOnes_TheFirstTheDefault()
    {
        await using var tts = Provider(new StubHandler(_ => Json("{}")), voices: ["nova", "alloy"]);
        var voices = await tts.ListVoicesAsync();
        Assert.Equal(["nova", "alloy"], voices.Select(v => v.Id));
        Assert.True(voices[0].IsDefault);
        Assert.False(voices[1].IsDefault);

        Assert.Equal(["nova", "alloy"], OpenAiSpeechSettings.ParseVoices(" nova, alloy,,nova "));
    }

    [Fact]
    public void AnAddressThatIsNotHttp_IsRefusedWhenBuilt()
    {
        Assert.Throws<ArgumentException>(() => new OpenAiSpeechTtsProvider(new OpenAiSpeechSettings("127.0.0.1:19191", "zonos3", ["v"])));
        Assert.Throws<ArgumentException>(() => new OpenAiSpeechTtsProvider(new OpenAiSpeechSettings("http://127.0.0.1:19191/v1", " ", ["v"])));
    }
}
