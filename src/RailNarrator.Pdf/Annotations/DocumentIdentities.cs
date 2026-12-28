using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RailNarrator.Domain;
using RailReader.Core.Services;
using RailReader.Renderer.Skia;

namespace RailNarrator.Pdf.Annotations;

/// <summary>
/// Which document a PDF file is, when writing annotations into it has changed its bytes (ADR-0024).
/// </summary>
/// <remarks>
/// <para>
/// Everything kept about a document (extraction, plan, reading position, notes, a saved narration) is
/// found by its id: the SHA-256 of the bytes it had when first seen. A file never written to is its
/// own id, so nothing kept before this existed moves.
/// </para>
/// <para>
/// Another file is the same document when, in this order: this computer wrote it
/// (<c>identities.json</c>, hash to id); it ends with the line Rail Narrator writes, naming the
/// document and the digest of all that comes before it, so an edit by another program ends the claim;
/// or it lies where a document annotated here lay and its pages draw the same and hold the same text
/// (<see cref="Fingerprint"/>), as when RailReader2 saved its own annotations into it. Otherwise it is
/// another document, and an earlier version's notes are offered as before.
/// </para>
/// </remarks>
public sealed partial class DocumentIdentities
{
    private const string FileName = "identities.json";
    private const string StampStart = "%RailNarrator-Document: ";
    private const int StampLength = 24 + 64 + 1 + 64 + 1;

    private readonly string _path;
    private readonly ReviewAnnotationStore _store;
    private readonly Lock _gate = new();

    public DocumentIdentities(ReviewAnnotationStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _path = Path.Combine(store.Root, FileName);
    }

    /// <summary>A file's document id. Reads the whole file: call it off the UI thread.</summary>
    public string Resolve(string pdfPath)
    {
        ArgumentException.ThrowIfNullOrEmpty(pdfPath);
        return Resolve(pdfPath, CacheKey.Sha256HexOfFile(pdfPath), null);
    }

    /// <param name="pdfPath">Where the file lies.</param>
    /// <param name="fileHash">SHA-256 of its bytes.</param>
    /// <param name="bytes">Its bytes, when the caller has them.</param>
    public string Resolve(string pdfPath, string fileHash, byte[]? bytes)
    {
        if (ReadMap().TryGetValue(fileHash, out var known)) return known;
        if (StampOf(pdfPath, bytes) is { } stamped) return stamped;

        // Notes are already kept under the file's own hash: it is a document in its own right.
        if (_store.LastHashFor(pdfPath) is { } last && last != fileHash
            && !Directory.Exists(_store.DirectoryFor(fileHash))
            && _store.LoadPdfState(last)?.Fingerprint is { } expected
            && Fingerprint(bytes ?? File.ReadAllBytes(pdfPath)) == expected)
        {
            Remember(fileHash, last);
            return last;
        }
        return fileHash;
    }

    /// <summary>Records that a file with this hash is that document.</summary>
    public void Remember(string fileHash, string documentId)
    {
        if (fileHash == documentId) return;
        lock (_gate)
        {
            var map = ReadMap();
            if (map.TryGetValue(fileHash, out var known) && known == documentId) return;
            map[fileHash] = documentId;
            Directory.CreateDirectory(_store.Root);
            ReviewAnnotationStore.WriteAtomically(_path, JsonSerializer.Serialize(map, Indented));
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private Dictionary<string, string> ReadMap()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_path) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) is { } map)
                    return new(map, StringComparer.Ordinal);
            }
            // The line at the end of the file and the pages themselves still say which document it is.
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
            return new(StringComparer.Ordinal);
        }
    }

    // ---- the line at the end of a file written here ---------------------------------------------

    /// <summary>The PDF with the line that names its document after its last <c>%%EOF</c>, where a reader ignores it.</summary>
    public static byte[] Stamp(byte[] pdf, string documentId)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        byte[] body = pdf is [.., (byte)'\n'] ? pdf : [.. pdf, (byte)'\n'];
        return [.. body, .. Encoding.ASCII.GetBytes($"{StampStart}{documentId} {CacheKey.Sha256Hex(body)}\n")];
    }

    /// <summary>The document a stamped file names; null when it has no line, or was changed since.</summary>
    private static string? StampOf(string path, byte[]? bytes)
    {
        byte[] tail;
        if (bytes is not null) tail = bytes.Length > StampLength ? bytes[^StampLength..] : [];
        else
        {
            using var file = File.OpenRead(path);
            if (file.Length <= StampLength) return null;
            tail = new byte[StampLength];
            file.Seek(-StampLength, SeekOrigin.End);
            file.ReadExactly(tail);
        }
        if (StampPattern().Match(Encoding.ASCII.GetString(tail)) is not { Success: true } match) return null;
        bytes ??= File.ReadAllBytes(path);
        if (bytes.Length <= StampLength) return null;
        return CacheKey.Sha256Hex(bytes.AsSpan(0, bytes.Length - StampLength)) == match.Groups["body"].Value
            ? match.Groups["id"].Value : null;
    }

    [GeneratedRegex(@"\A%RailNarrator-Document: (?<id>[0-9a-f]{64}) (?<body>[0-9a-f]{64})\n\z")]
    private static partial Regex StampPattern();

    // ---- the pages ------------------------------------------------------------------------------

    /// <summary>
    /// What the pages show and say, without their annotations: each page's size, drawing and text.
    /// It carries the renderer's version, because another PDFium may draw a page otherwise; the
    /// document is then not recognised this way, never taken for another.
    /// </summary>
    public static string Fingerprint(byte[] pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        // Core opens a PDF by path only.
        string temp = Path.Combine(Path.GetTempPath(), $"rail-narrator-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var file = new FileStream(temp, NewPrivateFile())) file.Write(pdf);
            var factory = new SkiaPdfServiceFactory();
            var service = factory.CreatePdfService(temp);
            var text = factory.CreatePdfTextService();
            try
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (int i = 0; i < service.PageCount; i++)
                {
                    var (width, height) = service.GetPageSize(i);
                    var (rgb, w, h) = service.RenderPagePixmap(i, 400);
                    sha.AppendData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"|{width:F2} {height:F2} {w} {h}|")));
                    sha.AppendData(rgb);
                    sha.AppendData(Encoding.UTF8.GetBytes(text.ExtractPageText(pdf, i).Text));
                }
                string version = typeof(PdfAnnotationWriter).Assembly.GetName().Version?.ToString() ?? "0";
                return $"1:{version}:{Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant()}";
            }
            finally { (service as IDisposable)?.Dispose(); }
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>A new file only this user can read (the document may be confidential).</summary>
    private static FileStreamOptions NewPrivateFile()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }
}
