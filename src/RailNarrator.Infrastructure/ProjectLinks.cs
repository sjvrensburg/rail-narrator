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
}
