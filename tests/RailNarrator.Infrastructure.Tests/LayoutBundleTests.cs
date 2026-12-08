using System.Text.RegularExpressions;
using RailNarrator.Infrastructure;
using Xunit;

namespace RailNarrator.Infrastructure.Tests;

/// <summary>
/// The layout model a release carries is the one the application downloads: the package build's
/// script (tools/fetch-layout-model.sh) names the same file, address and digest as
/// <see cref="ModelManifest.LayoutHeronInt8"/>, so the two cannot drift apart.
/// </summary>
public sealed class LayoutBundleTests
{
    private static string Script()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string script = Path.Combine(dir.FullName, "tools", "fetch-layout-model.sh");
            if (File.Exists(script) && File.Exists(Path.Combine(dir.FullName, "RailNarrator.slnx"))) return File.ReadAllText(script);
        }
        throw new InvalidOperationException("tools/fetch-layout-model.sh not found above the test's folder.");
    }

    private static string Value(string script, string name)
        => Regex.Match(script, $"^{name}=\"([^\"]+)\"$", RegexOptions.Multiline).Groups[1].Value;

    [Fact]
    public void TheFetchScript_FetchesTheFileTheApplicationDownloads()
    {
        string script = Script();
        var asset = ModelManifest.LayoutHeronInt8;

        Assert.Equal(asset.FileName, Value(script, "file"));
        Assert.Equal(asset.Sha256, Value(script, "sha256"));
        Assert.Equal(asset.Url, "https://huggingface.co/" + Value(script, "url_path"));
    }

    [Fact]
    public void TheFetchScript_ChecksTheDigestBeforeTheFileTakesItsName()
    {
        string script = Script();
        int check = script.IndexOf("sha256sum -c --quiet ||", StringComparison.Ordinal);
        int rename = script.IndexOf("mv \"$to.part\" \"$to\"", StringComparison.Ordinal);
        Assert.True(check > 0 && rename > check, "The download is verified as a .part file and renamed only then.");
    }
}
