using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using RailNarrator.TestFixtures;
using RailReader.Core.Models;
using RailReader.Core.Services;
using RailReader.Renderer.Skia;
using SkiaSharp;
using Xunit;

namespace RailNarrator.Pdf.Tests;

/// <summary>
/// Pictures placed on a page in RailReader2 (Core 0.109.0), which Core reads from a PDF since then:
/// Rail Narrator makes none, but shows, keeps, moves and resizes the ones it is given.
/// </summary>
public sealed class PictureAnnotationTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rn-picture-").FullName;
    private readonly ReviewAnnotationStore _store;
    private readonly DocumentIdentities _ids;

    public PictureAnnotationTests()
    {
        _store = new ReviewAnnotationStore(Path.Combine(_dir, "data"));
        _ids = new DocumentIdentities(_store);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>A picture partly see-through, whose pixels come back from a PDF encoded afresh; or a JPEG, kept as it is.</summary>
    private static ImageAnnotation Picture(string id, string author, bool jpeg = false)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(40, 20, SKColorType.Bgra8888, jpeg ? SKAlphaType.Opaque : SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(jpeg ? SKColors.White : SKColors.Transparent);
            using var paint = new SKPaint { Color = new SKColor(200, 30, 90, jpeg ? (byte)255 : (byte)120) };
            canvas.DrawRect(5, 5, 20, 10, paint);
        }
        using var encoded = bitmap.Encode(jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 90);
        var picture = AnnotationImage.Create(encoded.ToArray())!;
        (picture.X, picture.Y, picture.W, picture.H) = (100, 200, 80, 40);
        (picture.NativeId, picture.Author) = (id, author);
        picture.CreatedUtc = picture.ModifiedUtc = DateTimeOffset.UtcNow.AddDays(-3);
        return picture;
    }

    /// <summary>A PDF as RailReader2 leaves it: the pictures in it as stamps.</summary>
    private string PdfWith(params ImageAnnotation[] pictures)
    {
        string pdf = SyntheticPdf.WriteSingleColumn(Path.Combine(_dir, "paper.pdf"), ["The estimator is consistent.", "Its variance is bounded."], pageCount: 2);
        var file = new AnnotationFile { Pages = { [0] = [.. pictures] } };
        File.WriteAllBytes(pdf, new PdfAnnotationWriter().WriteReconciled(File.ReadAllBytes(pdf), file));
        return pdf;
    }

    private ReviewDocument Open(string pdf)
    {
        var document = _store.Load(_ids.Resolve(pdf), pdf).Document;
        document.Pdf = document.Pdf with { Place = AnnotationPlace.InPdf };
        var read = AnnotationsInPdf.Read(pdf, document.Pdf);
        var inPdf = read.Annotations;
        AnnotationsInPdf.TakeFrom(document, read, "Me");
        document.SetPdfAnnotations(inPdf);
        return document;
    }

    private PdfWriteResult Write(ReviewDocument document, string pdf)
    {
        Task.Run(() => _store.SaveAsync(document)).Wait();
        var result = AnnotationsInPdf.Write(AnnotationsInPdf.Prepare(document, pdf), _store, _ids);
        document.Pdf = result.State;
        return result;
    }

    private static List<ImageAnnotation> InFile(string pdf)
        => [.. AnnotatedPdfExport.ReadExisting(pdf).Pages.Values.SelectMany(p => p).OfType<ImageAnnotation>()];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AColleaguesPictureStaysAsItWas_WhenTheReadersNotesAreWritten(bool jpeg)
    {
        string pdf = PdfWith(Picture("theirs", "A Colleague", jpeg));
        var before = Assert.Single(InFile(pdf));
        var document = Open(pdf);
        Assert.Empty(document.File.Pages);
        Assert.IsType<ImageAnnotation>(Assert.Single(document.PdfAnnotations(0)));

        // On its page, and then taken out again.
        var session = new ReviewSession(document) { Author = "Me" };
        session.AddNote(0, 300, 300, "Where is this from?");
        Assert.True(Write(document, pdf).Changed);
        session.Delete(document.File.Pages[0][0]);
        Assert.True(Write(document, pdf).Changed);

        var after = Assert.Single(InFile(pdf));
        Assert.Equal(before.Data, after.Data);
        Assert.Equal((before.X, before.Y, before.W, before.H, "A Colleague"), (after.X, after.Y, after.W, after.H, after.Author));
    }

    [Fact]
    public void TheReadersOwnPicture_IsMovedResizedAndDeletedInThePdf()
    {
        string pdf = PdfWith(Picture("mine", "Me"));
        var document = Open(pdf);
        var picture = Assert.IsType<ImageAnnotation>(Assert.Single(document.File.Pages[0]));
        Assert.False(AnnotationsInPdf.IsBehind(document, pdf));
        var session = new ReviewSession(document) { Author = "Me" };

        var move = AnnotationMove.Begin(picture, 120, 220)!;
        move.To(150, 260);
        session.Moved(move);
        Write(document, pdf);
        var there = Assert.Single(InFile(pdf));
        Assert.Equal((130f, 240f), (MathF.Round(there.X), MathF.Round(there.Y)));

        // By its lower right corner, whose handle stands three points off: the proportions are kept.
        var resize = AnnotationResize.Begin(picture, 213, 283)!;
        resize.To(253, 283);
        session.Resized(resize);
        Assert.Equal((130f, 240f, 120f, 60f), (picture.X, picture.Y, picture.W, picture.H));
        Write(document, pdf);
        Assert.Equal(120, Assert.Single(InFile(pdf)).W, 0.1);
        session.Undo();
        Assert.Equal((130f, 240f, 80f, 40f), (picture.X, picture.Y, picture.W, picture.H));

        session.Delete(picture);
        Write(document, pdf);
        Assert.Empty(InFile(pdf));
    }

    [Fact]
    public void AnEdgeOfAPictureIsNoHandle_AndAResizeTakenAwayLeavesItAsItWas()
    {
        var picture = Picture("p", "Me");
        Assert.Null(AnnotationResize.Begin(picture, 183, 220));
        var resize = AnnotationResize.Begin(picture, 97, 197)!;
        resize.To(57, 177);
        Assert.True(resize.Resized);
        Assert.Equal((60f, 180f), (picture.X, picture.Y));
        resize.Cancel();
        Assert.Equal((100f, 200f, 80f, 40f), (picture.X, picture.Y, picture.W, picture.H));
    }

    [Fact]
    public void ACopySharesThePicturesBytes_WhichCoreKeepsItsDecodedPictureBy()
    {
        var picture = Picture("p", "Me");
        picture.Contents = "Seen at the poster";
        picture.WrittenByRailReader = true;

        var copy = Assert.IsType<ImageAnnotation>(ReviewAnnotationJson.Clone(picture));

        Assert.NotSame(picture, copy);
        Assert.Same(picture.Data, copy.Data);
        Assert.True(copy.WrittenByRailReader);
        AnnotationFile Holding(Annotation a) => new() { Pages = { [0] = [a] } };
        Assert.Equal(ReviewAnnotationJson.Serialize(Holding(picture)), ReviewAnnotationJson.Serialize(Holding(copy)));
        Assert.Equal(picture.Data, Assert.IsType<ImageAnnotation>(ReviewAnnotationJson.Deserialize(ReviewAnnotationJson.Serialize(Holding(picture)))!.Pages[0][0]).Data);
    }

    [Fact]
    public void AColourMeansNothingToAPicture_AndItIsCalledOne()
    {
        var picture = Picture("p", "Me");
        var document = new ReviewDocument("hash", null);
        document.File.Pages[0] = [picture];
        var session = new ReviewSession(document);

        session.Recolour(picture, "#0066FF");

        Assert.False(session.CanUndo);
        Assert.Equal("Picture", ReviewMarkdown.KindOf(picture));
    }

    [Fact]
    public void TheEraserPassesOverAPicture()
    {
        var picture = Picture("p", "Me");
        var stroke = new FreehandAnnotation { Points = [new PointF(110, 220), new PointF(160, 220)], StrokeWidth = 2 };
        Annotation[] page = [stroke, picture];
        Assert.Same(stroke, AnnotationLayer.TopmostAt(page, 130, 220, erasing: true));
        Assert.Null(AnnotationLayer.TopmostAt([picture], 130, 220, erasing: true));
        Assert.Same(stroke, AnnotationLayer.TopmostAt(page, 130, 220));
        Assert.Same(picture, AnnotationLayer.TopmostAt(page, 130, 235));
    }
}
