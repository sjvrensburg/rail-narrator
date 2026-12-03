using RailNarrator.Domain;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// Model files are hashed once and remembered by path, length and modification time, across
/// launches; a file that changes is hashed again.
/// </summary>
public sealed class FileDigestsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rn-digests-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Model(string content, string name = "model.onnx")
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void TheDigestIsTheFilesSha256()
    {
        string path = Model("weights");
        Assert.Equal(CacheKey.Sha256HexOfFile(path), new FileDigests(Path.Combine(_dir, "memo.tsv")).Sha256Hex(path));
    }

    [Fact]
    public void AnUnchangedFile_IsNotReadAgain_ByALaterLaunch()
    {
        string memo = Path.Combine(_dir, "memo.tsv");
        string path = Model("weights");
        var stamp = File.GetLastWriteTimeUtc(path);
        string first = new FileDigests(memo).Sha256Hex(path);

        // Same length and modification time, other bytes: only a digest read from the memo gives
        // the first answer.
        File.WriteAllText(path, "WEIGHTS");
        File.SetLastWriteTimeUtc(path, stamp);

        Assert.Equal(first, new FileDigests(memo).Sha256Hex(path));
    }

    [Fact]
    public void AFileWithANewModificationTime_IsHashedAgain()
    {
        string memo = Path.Combine(_dir, "memo.tsv");
        string path = Model("weights");
        var stamp = File.GetLastWriteTimeUtc(path);
        string first = new FileDigests(memo).Sha256Hex(path);

        File.WriteAllText(path, "WEIGHTS");
        File.SetLastWriteTimeUtc(path, stamp.AddSeconds(1));

        string second = new FileDigests(memo).Sha256Hex(path);
        Assert.NotEqual(first, second);
        Assert.Equal(CacheKey.Sha256HexOfFile(path), second);
    }

    [Fact]
    public void AFileOfAnotherLength_IsHashedAgain()
    {
        string memo = Path.Combine(_dir, "memo.tsv");
        string path = Model("weights");
        var stamp = File.GetLastWriteTimeUtc(path);
        var digests = new FileDigests(memo);
        digests.Sha256Hex(path);

        File.WriteAllText(path, "other weights");
        File.SetLastWriteTimeUtc(path, stamp);

        Assert.Equal(CacheKey.Sha256HexOfFile(path), digests.Sha256Hex(path));
    }

    [Fact]
    public void AMemoThatCannotBeParsed_IsIgnored()
    {
        string memo = Path.Combine(_dir, "memo.tsv");
        File.WriteAllText(memo, "not\ta memo\nat all");
        string path = Model("weights");
        Assert.Equal(CacheKey.Sha256HexOfFile(path), new FileDigests(memo).Sha256Hex(path));
    }

    [Fact]
    public void FilesThatAreGone_AreForgotten()
    {
        string memo = Path.Combine(_dir, "memo.tsv");
        string old = Model("old", "old.onnx");
        var digests = new FileDigests(memo);
        digests.Sha256Hex(old);
        File.Delete(old);

        digests.Sha256Hex(Model("new", "new.onnx"));

        string text = File.ReadAllText(memo);
        Assert.DoesNotContain("old.onnx", text);
        Assert.Contains("new.onnx", text);
    }

    [Fact]
    public void AMissingFile_Throws_AsHashingItDid()
        => Assert.Throws<FileNotFoundException>(() => new FileDigests(null).Sha256Hex(Path.Combine(_dir, "absent.onnx")));
}
