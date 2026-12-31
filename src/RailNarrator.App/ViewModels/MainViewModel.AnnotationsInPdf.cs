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

    /// <summary>Puts back the notes last taken out because another program had deleted them.</summary>
    public RelayCommand BringBackDeleted { get; private set; } = null!;

    /// <summary>True when the open document's annotations are written into the PDF.</summary>
    public bool KeepInPdf => _review?.Pdf.Place == AnnotationPlace.InPdf;

    private readonly SemaphoreSlim _pdfGate = new(1, 1);
    private DispatcherTimer? _pdfTimer;
    private ReviewDocument? _pdfDue;
    private ReviewDocument? _askedAbout;
    private string? _lastPdfWriteError;

    /// <summary>Notes missing from the PDF that the reader was asked about, until a write has put them back.</summary>
    private readonly HashSet<string> _askedMissing = new(StringComparer.Ordinal);

    private void SetUpAnnotationsInPdf()
    {
        ToggleKeepInPdf = new RelayCommand(
            () => ChooseAnnotationPlaceAsync(KeepInPdf ? AnnotationPlace.Beside : AnnotationPlace.InPdf),
            () => _review is not null && !Busy, OnCommandError);
        BringBackDeleted = new RelayCommand(() => _session?.BringBackDeletedElsewhere(),
            () => _review?.DeletedElsewhere.Count > 0 && !IsNoteEditorOpen, OnCommandError);
    }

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
            if (wasIn) ShowDone($"{name} is left as it is from now on. The annotations already in it stay there.");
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
        var read = await Task.Run(() => AnnotationsInPdf.Read(path, review.Pdf));
        if (!ReferenceEquals(_review, review)) return;
        var news = AnnotationsInPdf.TakeFrom(review, read, Author);
        if (news.Changed)
        {
            if (ShowPdfAnnotations) review.SetPdfAnnotations(read.Annotations);
            review.MarkChanged();
        }
        ReportFromPdf(review, news, path);
        _askedMissing.UnionWith(news.Missing);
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
            // Those asked about when the document was opened are only now put back: that is no news.
            string[] putBack = [.. result.PutBack.Where(id => !_askedMissing.Contains(id))];
            if (result.Changed) _askedMissing.Clear();
            if (result.DeletedThere.Count > 0 || putBack.Length > 0)
            {
                ReportFromPdf(review, new PdfNews(true, result.DeletedThere, putBack, []), path);
                // The document may be on its way out: what was taken out is kept before it goes.
                if (result.DeletedThere.Count > 0) await SaveReviewAsync(review);
            }
            if (!result.Changed || !ReferenceEquals(_review, review)) return;
            string name = Path.GetFileName(path);
            if (result.Left > 0)
                ShowNotice($"{result.Left} of your annotations cannot be drawn into {name}; Rail Narrator keeps them.", about: review);
            else if (first && result.Count > 0)
                ShowDone($"Your annotation{(result.Count == 1 ? " is" : "s are")} now in {name}, and changes will follow.");
        }
        catch (Exception ex)
        {
            if (_lastPdfWriteError == ex.Message) return;
            _lastPdfWriteError = ex.Message;
            string text = $"Your annotations are kept by Rail Narrator, but {Path.GetFileName(path)} was not changed: {ex.Message.TrimEnd('.')}.";
            Notes.Add(text);
            ShowLastingError(text);
        }
        finally { _pdfGate.Release(); }
    }

    /// <summary>
    /// What another program did to the reader's notes (ADR-0024): takes out those it deleted, which can
    /// be brought back, and asks about those that may have been deleted or were brought back by an
    /// older copy. Those are kept unless the reader says otherwise.
    /// </summary>
    private void ReportFromPdf(ReviewDocument review, PdfNews news, string path)
    {
        bool open = ReferenceEquals(_review, review);
        string name = Path.GetFileName(path);
        if (news.DeletedThere.Count > 0)
        {
            var session = open && _session is { } current ? current : new ReviewSession(review);
            // The note whose card is open is being written on, or answered: it stays.
            string? inHand = open ? (_draft?.Existing ?? _draft?.ReplyTo)?.NativeId : null;
            bool due = ReferenceEquals(_pdfDue, review);
            int count = session.TakeOutDeletedElsewhere(news.DeletedThere, a => inHand is not null && a.NativeId == inHand);
            if (AnnotationsInPdf.HoldsNotes(review))
            {
                // The PDF lacks them already: taking them out here is no reason to write it.
                if (!due && ReferenceEquals(_pdfDue, review)) StopPdfTimer();
            }
            else if (open) SchedulePdfWrite(review);
            if (open && count > 0)
                // Lasting, as the question below: about the reader's own work, and start-up has notices of its own.
                ShowLastingNotice(count == 1 ? $"An annotation deleted from {name} in another program was removed here too."
                        : $"{count} annotations deleted from {name} in another program were removed here too.",
                    "Bring back", () => { if (ReferenceEquals(_review, review)) _session?.BringBackDeletedElsewhere(); }, about: review);
        }
        if (!open || news.Missing.Count + news.Returned.Count == 0) return;
        int missing = CountTogether(review, news.Missing), returned = CountTogether(review, news.Returned);
        string text = (missing, returned) switch
        {
            (1, 0) => $"An annotation was missing from {name}: deleted in another program, or lost when it saved an older copy. Rail Narrator kept it.",
            (_, 0) => $"{missing} annotations were missing from {name}: deleted in another program, or lost when it saved an older copy. Rail Narrator kept them.",
            (0, 1) => $"An annotation you deleted is back in {name}: another program saved an older copy.",
            (0, _) => $"{returned} annotations you deleted are back in {name}: another program saved an older copy.",
            _ => $"Another program changed {name}: {missing} of your annotations were missing, and {returned} you had deleted came back. Rail Narrator kept them all.",
        };
        string[] ids = [.. news.Missing, .. news.Returned];
        ShowLastingNotice(text, missing + returned == 1 ? "Remove it" : "Remove them", () =>
        {
            if (!ReferenceEquals(_review, review) || _session is not { } session) return;
            foreach (string id in ids)
                if (review.File.Pages.Values.SelectMany(p => p).FirstOrDefault(a => a.NativeId == id) is { } annotation)
                    session.Delete(annotation);
        }, about: review);
    }

    /// <summary>How many annotations the reader would count: a sentence marked across a page break is one.</summary>
    private static int CountTogether(ReviewDocument review, IEnumerable<string> ids)
        => ids.Select(id => review.Links.GetValueOrDefault(id)?.GroupId ?? id).Distinct().Count();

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
                "Keep in the PDF", () => RunObserved(ReferenceEquals(_review, review) ? ChooseAnnotationPlaceAsync(AnnotationPlace.InPdf) : Task.CompletedTask, "Could not keep the annotations in the PDF"), about: review);
    }
}
