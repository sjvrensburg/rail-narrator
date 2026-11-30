namespace RailNarrator.Inference;

/// <summary>
/// OpenAI's own API, as distinct from the many servers that speak its chat protocol: its address,
/// the model used when none is named, and the request fields its current models take.
/// </summary>
/// <remarks>
/// <para>
/// Probed on 30 November 2026 against <c>gpt-5.5</c> and <c>gpt-6.2-sol</c> (refused requests, which
/// cost nothing): both refuse <c>max_tokens</c> ("Use 'max_completion_tokens' instead"), a
/// temperature other than 1, and llama.cpp's <c>chat_template_kwargs</c>; <c>gpt-6.2-sol</c> takes a
/// <c>reasoning_effort</c> of low, medium, high or xhigh (not none or minimal). So OpenAI's own API is
/// sent <c>max_completion_tokens</c>, no temperature, and an effort in place of the thinking switch:
/// low where another endpoint would be asked not to think, medium where it may, as for Claude.
/// </para>
/// <para>
/// The default model is <c>gpt-6.2-sol</c>, which OpenAI's model guide names as its balance of
/// capability and cost ($2 / $10 per million tokens on that date); it accepts images. GPT-5, o3,
/// GPT-4o and GPT-4.1 are announced for shutdown between December 2026 and January 2027.
/// </para>
/// </remarks>
public static class OpenAiPlatform
{
    /// <summary>OpenAI's API root, used when no address is given.</summary>
    public const string DefaultAddress = "https://api.openai.com/v1";

    /// <summary>The model used when none is named.</summary>
    public const string DefaultModel = "gpt-6.2-sol";

    /// <summary>The effort asked for where another endpoint would be told not to think.</summary>
    public const string QuickEffort = "low";

    /// <summary>The effort asked for where the model may think.</summary>
    public const string ThinkingEffort = "medium";

    /// <summary>The address to use: the one given, else OpenAI's own.</summary>
    public static string AddressOr(string? address)
        => string.IsNullOrWhiteSpace(address) ? DefaultAddress : address.Trim();

    /// <summary>The model to use: the one named, else <see cref="DefaultModel"/>.</summary>
    public static string ModelOr(string? model)
        => string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();

    /// <summary>True for an address on OpenAI's own API, which takes OpenAI's current fields from the first request.</summary>
    public static bool Is(string? address)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri)
           && uri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase);
}
