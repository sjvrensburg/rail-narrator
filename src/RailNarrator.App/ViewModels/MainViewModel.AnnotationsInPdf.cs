using Avalonia.Threading;
using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using RailReader.Core.Models;

namespace RailNarrator.App.ViewModels;

/// <summary>The reader's annotations in their own PDF (ADR-0024): asked once a document, written a little after each change.</summary>
public sealed partial class MainViewModel
{
    /// <summary>How long after the last change the PDF is written: a run of edits is one write.</summary>
    private static readonly TimeSpan PdfWriteDelay = TimeSpan.FromSeconds(3);

    /// <summary>Asks where a document's annotations go. The window's; null when closed without an answer.</summary>
    public Func<string, Task<AnnotationPlace?>>? AskAnnotationPlace { get; set; }

    public RelayCommand ToggleKeepInPdf { get; private set; } = null!;

    /// <summary>True when the open document's annotations are written into the PDF.</summary>
    public bool KeepInPdf => _review?.Pdf.Place == AnnotationPlace.InPdf;

    private readonly SemaphoreSlim _pdfGate = new(1, 1);
    private DispatcherTimer? _pdfTimer;
    private ReviewDocument? _pdfDue;
    private ReviewDocument? _askedAbout;
    private string? _lastPdfWriteError;

    private void SetUpAnnotationsInPdf()
        => ToggleKeepInPdf = new RelayCommand(
            () => ChooseAnnotationPlaceAsync(KeepInPdf ? AnnotationPlace.Beside : AnnotationPlace.InPdf),
            () => _review is not null && !Busy, OnCommandError);

    /// <summary>After every change of the notes: writes them soon, or asks where they go when that is not known.</summary>
    private void OnNotesChangedForPdf(ReviewDocument review)
    {
        if (review.Pdf.Place == AnnotationPlace.InPdf) SchedulePdfWrite(review);
        else if (review.Pdf.Place == AnnotationPlace.NotAsked && !ReferenceEquals(_askedAbout, review)
            && review.File.Pages.Values.Any(p => p.Count > 0))
        {
            _askedAbout = review;
            // Once the change that led here is done with: a dialogue must not open inside it.
            Dispatcher.UIThread.Post(() => RunObserved(AskWhereAsync(review), "Could not ask where the annotations go"));
        }
    }

    private async Task AskWhereAsync(ReviewDocument review)
    {
        if (!ReferenceEquals(_review, review) || DocumentPath is not { } path || AskAnnotationPlace is not { } ask) return;
        if (await Task.Run(() => AnnotationsInPdf.WhyNot(path)) is { } why)
        {
            if (!ReferenceEquals(_review, review)) return;
            ShowNotice($"Your annotations are kept by Rail Narrator and not in {Path.GetFileName(path)}: {why.Reason}.");
            if (why.Signed) await KeepPlaceAsync(review, AnnotationPlace.Beside);
            return;
        }
        if (!ReferenceEquals(_review, review)) return;
        if (await ask(Path.GetFileName(path)) is { } place && ReferenceEquals(_review, review))
            await ChooseAnnotationPlaceAsync(place);
    }

    private async Task ChooseAnnotationPlaceAsync(AnnotationPlace place)
    {
        if (_review is not { } review || DocumentPath is not { } path) return;
        string name = Path.GetFileName(path);
        if (place == AnnotationPlace.Beside)
        {
            if (ReferenceEquals(_pdfDue, review)) StopPdfTimer();
            bool wasIn = review.Pdf.Written.Count > 0;
            await KeepPlaceAsync(review, place);
            if (wasIn) ShowNotice($"{name} is left as it is from now on. The annotations already in it stay there.");
            return;
        }
        if (await Task.Run(() => AnnotationsInPdf.WhyNot(path)) is { } why)
        {
            ShowNotice($"{name} cannot hold your annotations: {why.Reason}. They are kept by Rail Narrator.");
            OnPropertyChanged(nameof(KeepInPdf));
            return;
        }
        await KeepPlaceAsync(review, place);
        if (!ReferenceEquals(_review, review)) return;

        // The reader's own marks already in the PDF (RailReader2's, another computer's) become theirs to change.
        var (inPdf, hash) = await Task.Run(() => (AnnotatedPdfExport.ReadExisting(path), CacheKey.Sha256HexOfFile(path)));
        if (!ReferenceEquals(_review, review)) return;
        if (AnnotationsInPdf.TakeFrom(review, inPdf, hash, Author))
        {
            if (ShowPdfAnnotations) review.SetPdfAnnotations(inPdf);
            review.MarkChanged();
        }
        if (review.File.Pages.Values.Any(p => p.Count > 0)) SchedulePdfWrite(review);
    }

    private async Task KeepPlaceAsync(ReviewDocument review, AnnotationPlace place)
    {
        // After a write under way, which would otherwise put the old choice back.
        await _pdfGate.WaitAsync();
        try
        {
            var state = review.Pdf = review.Pdf with { Place = place };
            await Task.Run(() => _services.ReviewAnnotations.SavePdfState(review.DocumentContentHash, state));
        }
        finally
        {
            _pdfGate.Release();
            OnPropertyChanged(nameof(KeepInPdf));
        }
    }

    private void SchedulePdfWrite(ReviewDocument review)
    {
        _pdfDue = review;
        if (_pdfTimer is null)
        {
            _pdfTimer = new DispatcherTimer { Interval = PdfWriteDelay };
            _pdfTimer.Tick += (_, _) => _ = WriteDueToPdfAsync();
        }
        _pdfTimer.Stop();
        _pdfTimer.Start();
    }

    private void StopPdfTimer()
    {
        _pdfTimer?.Stop();
        _pdfDue = null;
    }

    /// <summary>
    /// Writes the notes into the PDF now if a write is due, and waits for one under way. Never
    /// throws: a PDF that cannot be written loses nothing, because the notes are kept here first.
    /// </summary>
    private async Task WriteDueToPdfAsync()
    {
        var review = _pdfDue;
        string? path = review?.SourcePath;
        StopPdfTimer();
        await _pdfGate.WaitAsync();
        try
        {
            if (review is null || path is null || review.Pdf.Place != AnnotationPlace.InPdf) return;
            bool first = review.Pdf.FileHash is null;
            var job = AnnotationsInPdf.Prepare(review, path);
            var result = await Task.Run(() => AnnotationsInPdf.Write(job, _services.ReviewAnnotations, _services.Identities));
            review.Pdf = result.State;
            _lastPdfWriteError = null;
            if (!result.Changed || !ReferenceEquals(_review, review)) return;
            string name = Path.GetFileName(path);
            if (result.Left > 0)
                ShowNotice($"{result.Left} of your annotations cannot be drawn into {name}; Rail Narrator keeps them.");
            else if (first && result.Count > 0)
                ShowDone($"Your annotation{(result.Count == 1 ? " is" : "s are")} now in {name}, and changes will follow.");
        }
        catch (Exception ex)
        {
            if (_lastPdfWriteError == ex.Message) return;
            _lastPdfWriteError = ex.Message;
            string text = $"Your annotations are kept by Rail Narrator, but {Path.GetFileName(path)} was not changed: {ex.Message.TrimEnd('.')}.";
            Notes.Add(text);
            ShowLastingNotice(text);
        }
        finally { _pdfGate.Release(); }
    }

    /// <summary>Keeps what opening the document took from the PDF.</summary>
    private async Task SaveTakenAsync(ReviewDocument review)
    {
        await SaveReviewAsync(review);
        try { await Task.Run(() => _services.ReviewAnnotations.SavePdfState(review.DocumentContentHash, review.Pdf)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* taken again on the next open */ }
    }

    /// <summary>On opening: a write the last session did not get to, and marks in the PDF that are the reader's though not chosen yet.</summary>
    private void OnReviewOpened(ReviewDocument review, AnnotationFile? inPdf, string path)
    {
        OnPropertyChanged(nameof(KeepInPdf));
        ToggleKeepInPdf.RaiseCanExecuteChanged();
        if (AnnotationsInPdf.IsBehind(review, path)) SchedulePdfWrite(review);
        else if (inPdf is not null && Author is not null && review.Pdf.Place == AnnotationPlace.NotAsked
            && AnnotationsInPdf.ReadersOwn(review, inPdf, Author).Count is > 0 and var count)
            ShowNotice($"{(count == 1 ? "1 annotation" : $"{count} annotations")} in this PDF {(count == 1 ? "is" : "are")} signed with your name. To change {(count == 1 ? "it" : "them")} here, keep your annotations in the PDF.",
                "Keep in the PDF", () => RunObserved(ReferenceEquals(_review, review) ? ChooseAnnotationPlaceAsync(AnnotationPlace.InPdf) : Task.CompletedTask, "Could not keep the annotations in the PDF"));
    }
}
