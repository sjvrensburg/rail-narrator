using System.Net;
using System.Text;
using System.Text.Json;
using RailNarrator.Domain;
using RailNarrator.Inference;
using Xunit;

namespace RailNarrator.Inference.Tests;

/// <summary>
/// OpenAI's own API as a maths endpoint: sent the fields its current models take from the first
/// request, and any endpoint that refuses one of those fields asked again without it, never taken
/// for one that cannot see images. The refusals are OpenAI's words as probed on 30 November 2026.
/// </summary>
public sealed class OpenAiPlatformTests
{
    private const string Good = "The variance today is a baseline plus the effect of past shocks and of past variances.";

    private const string MaxTokensRefused = """
        {"error":{"message":"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.","type":"invalid_request_error","param":"max_tokens","code":"unsupported_parameter"}}
        """;

    private const string TemperatureRefused = """
        {"error":{"message":"Unsupported value: 'temperature' does not support 0.2 with this model. Only the default (1) value is supported.","type":"invalid_request_error","param":"temperature","code":"unsupported_value"}}
        """;

    private const string EffortRefused = """
        {"error":{"message":"Unrecognized request argument supplied: reasoning_effort","type":"invalid_request_error","param":null,"code":null}}
        """;

    private static MathInterpretationRequest Request() => new(
        MathPassageKind.DisplayEquation,
        "ht = α0 + Xqi=1 αiε∗2t−i + Xpj=1 βjht−j, (3)",
        [new byte[] { 0x89, 0x50, 0x4E, 0x47 }],
        "To allow an asymmetric response of volatility, ht is modelled as the GJR-GARCH process.",
        "where the indicator is one when the shock is negative.",
        "en-GB");

    private sealed class Stub(params Func<HttpResponseMessage>[] responses) : HttpMessageHandler
    {
        private readonly Queue<Func<HttpResponseMessage>> _responses = new(responses);
        public List<JsonDocument> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Get) return Json("""{"data":[{"id":"m"}]}""");
            Bodies.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)));
            return (_responses.Count > 1 ? _responses.Dequeue() : _responses.Peek())();
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Answer(string content)
        => Json(JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content } } } }));

    private static OpenAiCompatibleMathInterpreter Make(Stub stub, string address, string? key = "sk-test", MathThinking thinking = MathThinking.EquationsOnly)
        => new(new MathEndpointSettings(address, "m", key, Temperature: 0.2, MaxTokens: 16000, MaxRetries: 1),
            new HttpClient(stub) { BaseAddress = new Uri(address.TrimEnd('/') + "/") }, thinking);

    private static bool Has(JsonDocument body, string field) => body.RootElement.TryGetProperty(field, out _);

    private static bool SentImage(JsonDocument body) => body.RootElement.GetRawText().Contains("image_url", StringComparison.Ordinal);

    [Fact]
    public async Task OpenAisOwnApi_IsSentItsFieldsFromTheFirstRequest()
    {
        var stub = new Stub(() => Answer(Good));
        using var interpreter = Make(stub, OpenAiPlatform.DefaultAddress);

        var equation = await interpreter.InterpretAsync(Request());
        await interpreter.InterpretAsync(Request() with { Kind = MathPassageKind.SentenceWithMaths });

        Assert.True(equation.Succeeded);
        Assert.Equal(2, stub.Bodies.Count);   // nothing refused, nothing sent twice
        var first = stub.Bodies[0];
        Assert.Equal(16000, first.RootElement.GetProperty("max_completion_tokens").GetInt32());
        Assert.False(Has(first, "max_tokens"));
        Assert.False(Has(first, "temperature"));
        Assert.False(Has(first, "chat_template_kwargs"));
        Assert.True(SentImage(first));
        // An effort in place of the thinking switch: medium for an equation, low for a sentence.
        Assert.Equal(OpenAiPlatform.ThinkingEffort, first.RootElement.GetProperty("reasoning_effort").GetString());
        Assert.Equal(OpenAiPlatform.QuickEffort, stub.Bodies[1].RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task OpenAiThroughAGateway_IsSentOpenAisFieldsFromTheFirstRequest()
    {
        // The reader chose OpenAI and gave a gateway's address: the choice decides, not the host.
        var stub = new Stub(() => Answer(Good));
        const string gateway = "https://gateway.example/v1";
        using var interpreter = new OpenAiCompatibleMathInterpreter(
            new MathEndpointSettings(gateway, "m", null, Temperature: 0.2, MaxTokens: 16000, MaxRetries: 1, OpenAiFields: true),
            new HttpClient(stub) { BaseAddress = new Uri(gateway + "/") }, MathThinking.EquationsOnly);

        Assert.True(await interpreter.IsAvailableAsync());   // a gateway may hold the key itself
        var result = await interpreter.InterpretAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Single(stub.Bodies);
        Assert.True(Has(stub.Bodies[0], "max_completion_tokens"));
        Assert.False(Has(stub.Bodies[0], "temperature"));
        Assert.Equal(OpenAiPlatform.ThinkingEffort, stub.Bodies[0].RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task AnotherEndpointRefusingMaxTokens_IsAskedWithMaxCompletionTokens_AndKeepsItsImages()
    {
        // A gateway to OpenAI's models at another address: the old client sent max_tokens, took
        // the 400 for a model that cannot see, and asked again without the image.
        var stub = new Stub(() => Json(MaxTokensRefused, HttpStatusCode.BadRequest), () => Answer(Good));
        using var interpreter = Make(stub, "https://gateway.example/v1", thinking: MathThinking.Always);

        var result = await interpreter.InterpretAsync(Request());
        await interpreter.InterpretAsync(Request());

        Assert.True(result.Succeeded);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("images", StringComparison.Ordinal));
        Assert.True(Has(stub.Bodies[0], "max_tokens"));
        Assert.True(Has(stub.Bodies[1], "max_completion_tokens"));
        Assert.False(Has(stub.Bodies[1], "max_tokens"));
        Assert.True(SentImage(stub.Bodies[1]));
        // Remembered: the next passage is asked rightly the first time.
        Assert.Equal(3, stub.Bodies.Count);
        Assert.True(Has(stub.Bodies[2], "max_completion_tokens"));
    }

    [Fact]
    public async Task AnEndpointRefusingTheTemperature_IsAskedWithoutIt()
    {
        var stub = new Stub(() => Json(TemperatureRefused, HttpStatusCode.BadRequest), () => Answer(Good));
        using var interpreter = Make(stub, "https://gateway.example/v1", thinking: MathThinking.Always);

        var result = await interpreter.InterpretAsync(Request());

        Assert.True(result.Succeeded);
        Assert.True(Has(stub.Bodies[0], "temperature"));
        Assert.False(Has(stub.Bodies[1], "temperature"));
        Assert.True(SentImage(stub.Bodies[1]));
    }

    [Fact]
    public async Task AnOpenAiModelWithoutReasoning_IsAskedWithoutAnEffort()
    {
        var stub = new Stub(() => Json(EffortRefused, HttpStatusCode.BadRequest), () => Answer(Good));
        using var interpreter = Make(stub, OpenAiPlatform.DefaultAddress);

        var result = await interpreter.InterpretAsync(Request());
        await interpreter.InterpretAsync(Request());

        Assert.True(result.Succeeded);
        Assert.True(Has(stub.Bodies[0], "reasoning_effort"));
        Assert.False(Has(stub.Bodies[1], "reasoning_effort"));
        Assert.False(Has(stub.Bodies[2], "reasoning_effort"));
        Assert.True(SentImage(stub.Bodies[1]));
    }

    [Fact]
    public async Task ARefusalNamingNoField_StillMeansNoImages()
    {
        // The images fallback is untouched for the endpoints it was made for.
        var stub = new Stub(() => Json("""{"error":"image input is not supported"}""", HttpStatusCode.BadRequest), () => Answer(Good));
        using var interpreter = Make(stub, "http://127.0.0.1:9/v1", key: null);

        var result = await interpreter.InterpretAsync(Request());

        Assert.True(result.Succeeded);
        Assert.Contains(result.Warnings, w => w.Contains("did not accept images", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OpenAiWithoutAKey_IsUnavailable_AndSaysSo()
    {
        var stub = new Stub(() => Answer(Good));
        using var interpreter = Make(stub, OpenAiPlatform.DefaultAddress, key: null);

        Assert.False(await interpreter.IsAvailableAsync());
        Assert.Equal("OpenAI needs an API key, and none is set (nor OPENAI_API_KEY).", interpreter.UnavailableReason);
    }

    [Theory]
    [InlineData("https://api.openai.com/v1", true)]
    [InlineData("https://API.OpenAI.com/v1/", true)]
    [InlineData("https://gateway.example/v1", false)]
    [InlineData("http://127.0.0.1:8080/v1", false)]
    [InlineData("not an address", false)]
    [InlineData(null, false)]
    public void OpenAisAddress_IsKnownByItsHost(string? address, bool expected)
        => Assert.Equal(expected, OpenAiPlatform.Is(address));

    [Fact]
    public void AnEmptyAddressAndModel_AreOpenAisDefaults()
    {
        Assert.Equal(OpenAiPlatform.DefaultAddress, OpenAiPlatform.AddressOr("  "));
        Assert.Equal(OpenAiPlatform.DefaultModel, OpenAiPlatform.ModelOr(null));
        Assert.Equal("gpt-6.2-astra", OpenAiPlatform.ModelOr(" gpt-6.2-astra "));
    }
}
