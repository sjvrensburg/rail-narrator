using RailNarrator.Infrastructure;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

public sealed class EndpointLocalityTests
{
    [Theory]
    [InlineData("http://localhost:8080/v1")]
    [InlineData("http://127.0.0.1:11434/v1")]
    [InlineData("http://[::1]:8000/v1")]
    [InlineData("http://192.168.1.20:8000/v1")]
    [InlineData("http://10.0.0.5/v1")]
    [InlineData("http://172.20.3.4/v1")]
    [InlineData("http://100.101.102.103:8000/v1")]   // Tailscale
    [InlineData("http://[fd12:3456::1]/v1")]
    [InlineData("http://gpu-box:8000/v1")]
    [InlineData("http://llm.local/v1")]
    [InlineData("http://llm.home.arpa/v1")]
    [InlineData("not an address")]
    [InlineData(null)]
    public void AModelOnThisMachineOrNetwork_IsLocal(string? address) => Assert.True(EndpointLocality.IsLocal(address));

    [Theory]
    [InlineData("https://token-plan.maas.qwencloudapi.com/compatible-mode/v1")]
    [InlineData("https://openrouter.ai/api/v1")]
    [InlineData("https://api.deepseek.com/v1")]
    [InlineData("http://172.32.0.1/v1")]
    [InlineData("http://8.8.8.8/v1")]
    public void AHostedService_IsNotLocal(string address) => Assert.False(EndpointLocality.IsLocal(address));

    [Fact]
    public void MathsConcurrency_SeveralForAHostedService_OneForALocalModel()
    {
        Assert.Equal(3, EndpointLocality.MathsConcurrency(LlmProvider.Anthropic, null));
        Assert.Equal(3, EndpointLocality.MathsConcurrency(LlmProvider.OpenAi, null));
        Assert.Equal(3, EndpointLocality.MathsConcurrency(LlmProvider.OpenAiCompatible, "https://token-plan.maas.qwencloudapi.com/compatible-mode/v1"));
        Assert.Equal(1, EndpointLocality.MathsConcurrency(LlmProvider.OpenAiCompatible, "http://localhost:8080/v1"));
    }
}
