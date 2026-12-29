using Avalonia.Media;
using RailReader.Core.Models;

namespace RailNarrator.App.ViewModels;

/// <summary>One entry of the sidebar's Review notes: an annotation (or a group made as one), where it is and what it says.</summary>
/// <param name="Annotation">The annotation, or the first of its group, which carries the note.</param>
/// <param name="PageIndex">Zero-based page it starts on.</param>
/// <param name="SegmentId">The passage it was made on, when it was made while listening.</param>
/// <param name="Quote">The document's text it is on; empty for a mark not made on text.</param>
/// <param name="Note">What the reader wrote; null for a highlight without a note.</param>
/// <param name="FromPdf">Carried by the PDF itself (a co-reviewer's), shown read-only.</param>
/// <param name="Unplaced">
/// Brought from an earlier version of the PDF and not placed on this one; <paramref name="PageIndex"/>
/// is its page there.
/// </param>
public sealed record ReviewNoteItem(Annotation Annotation, int PageIndex, string? SegmentId, string Quote, string? Note,
    bool FromPdf = false, bool Unplaced = false)
{
    /// <summary>For a note not placed, the page of this version "Place as before" puts it on.</summary>
    public int PageNow { get; init; }

    /// <summary>A reply, listed under the note it answers.</summary>
    public bool IsReply { get; init; }

    /// <summary>For a reply: the note it answers is one the PDF carries.</summary>
    public bool RootFromPdf { get; init; }

    public ReviewState State => Annotation.State;

    /// <summary>The review state in words; empty when none was set.</summary>
    public string StateLabel => State == ReviewState.None ? "" : State.ToString();

    /// <summary>A note on this version, the reader's or the PDF's, can be answered.</summary>
    public bool CanReply => !Unplaced;

    public Avalonia.Thickness Indent => IsReply ? new Avalonia.Thickness(14, 0, 0, 0) : default;

    public string PageLabel => IsReply
        ? "Reply" + (Annotation.Author is { Length: > 0 } by ? $" · {by}" : "")
            + (Annotation.CreatedUtc is { } at ? $" · {at.ToLocalTime():d MMM yyyy}" : "") + (FromPdf ? " · in the PDF" : "")
            + (StateLabel.Length > 0 ? $" · {StateLabel}" : "")
        : PlaceLabel + (StateLabel.Length > 0 ? $" · {StateLabel}" : "");

    private string PlaceLabel => Unplaced
        ? $"Not placed · was on page {PageIndex + 1}" + (PageNow != PageIndex ? $", now page {PageNow + 1}" : "") + $" · {Kind}"
        : $"Page {PageIndex + 1} · {Kind}" + (FromPdf ? " · in the PDF" + (Annotation.Author is { Length: > 0 } a ? $", {a}" : "") : "");

    /// <summary>The reader's own, on this version, which may be edited and deleted here.</summary>
    public bool IsOwn => !FromPdf && !Unplaced;

    /// <summary>What the annotation is, in the reader's words: a drawing has no quote or note to show.</summary>
    public string Kind => IsReply ? "Reply" : RailNarrator.Pdf.Annotations.ReviewMarkdown.KindOf(Annotation);

    public bool HasNote => !string.IsNullOrEmpty(Note);

    public bool HasQuote => Quote.Length > 0;

    /// <summary>The annotation's own colour, for the swatch beside it; a picture has none.</summary>
    public IBrush Swatch => Annotation is ImageAnnotation ? Brushes.Transparent : Color.TryParse(Annotation.Color, out var colour)
        ? new SolidColorBrush(colour)
        : Brushes.Gold;

    /// <summary>For a screen reader: the whole entry in one sentence.</summary>
    public string Description => $"{PageLabel}. " + (HasNote ? $"Note: {Note}. " : "") + (HasQuote ? $"On: {Quote}" : "");
}
