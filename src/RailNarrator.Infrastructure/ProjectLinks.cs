namespace RailNarrator.Infrastructure;

/// <summary>
/// Where the project's pages are read from an installed copy. A release carries no <c>docs</c>
/// folder and no scripts, so a message that sends the reader to documentation gives an address,
/// not a path in the source code.
/// </summary>
public static class ProjectLinks
{
    public const string Repository = "https://github.com/sjvrensburg/rail-narrator";

    private const string Docs = Repository + "/blob/main/docs/";

    /// <summary>Installing the optional forced aligner, and what goes wrong with alignment.</summary>
    public const string WordHighlighting = Docs + "word-highlighting.md";

    /// <summary>The three ways maths is read, and what each downloads, sends and costs.</summary>
    public const string Maths = Docs + "maths.md";

    /// <summary>The README's first steps: a voice, the layout model, opening a PDF.</summary>
    public const string GettingStarted = Repository + "#getting-started";

    /// <summary>Where a reader makes an API key for Claude (Anthropic's console).</summary>
    public const string AnthropicKeys = "https://platform.claude.com/settings/keys";

    /// <summary>Where a reader makes an API key for OpenAI.</summary>
    public const string OpenAiKeys = "https://platform.openai.com/api-keys";
}
