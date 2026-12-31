using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RailNarrator.Infrastructure;

/// <summary>What a <see cref="Notice"/> is about, which decides its look and how long it stays.</summary>
public enum NoticeKind
{
    /// <summary>Why what the reader asked for did not happen. Goes by itself.</summary>
    Info,
    /// <summary>Something the reader asked for is done. Goes by itself, unless it is kept.</summary>
    Done,
    /// <summary>Something to decide or to know about. Stays until it is answered or closed.</summary>
    Attention,
    /// <summary>Something failed. Stays until it is closed.</summary>
    Error,
    /// <summary>A long job under way: one card for the whole of it, updated in place.</summary>
    Progress,
}

/// <summary>A message card over the corner of the reading area.</summary>
/// <remarks>Only a progress card's words and fraction change once it is shown; the rest is replaced by another card.</remarks>
public sealed class Notice(string text, NoticeKind kind, string? actionLabel = null, Action? action = null) : INotifyPropertyChanged
{
    private string _text = text;
    private double _fraction;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text
    {
        get => _text;
        internal set { if (_text != value) { _text = value; Changed(); } }
    }

    public NoticeKind Kind { get; } = kind;
    public string? ActionLabel { get; } = actionLabel;
    public Action? Action { get; } = action;

    /// <summary>What the card stands for: another with the same key takes its place. The text itself when not given.</summary>
    public string? Key { get; init; }

    /// <summary>Never makes room for another card, and never goes by itself: about the reader's own work, or the outcome of a long job.</summary>
    public bool Kept { get; init; }

    /// <summary>The document's notes it is about, when it goes with them (<see cref="NoticeBoard.Withdraw"/>).</summary>
    public object? About { get; init; }

    /// <summary>How far a job has got, 0 to 1.</summary>
    public double Fraction
    {
        get => _fraction;
        set { if (_fraction != value) { _fraction = value; Changed(); } }
    }

    public bool HasAction => ActionLabel is not null && Action is not null;
    public bool IsDone => Kind == NoticeKind.Done;
    public bool IsAttention => Kind == NoticeKind.Attention;
    public bool IsError => Kind == NoticeKind.Error;
    public bool IsProgress => Kind == NoticeKind.Progress;

    /// <summary>What a screen reader calls the card: the colour that tells a failure is not heard.</summary>
    public string SpokenName => IsError ? $"Error: {Text}" : Text;

    /// <summary>Goes by itself after <see cref="NoticeBoard.TimeToRead"/>.</summary>
    public bool Passes => !Kept && Kind is NoticeKind.Info or NoticeKind.Done;

    internal string Slot => Key ?? Text;
    internal IDisposable? Timer { get; set; }

    private void Changed([CallerMemberName] string? name = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name == nameof(Text)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SpokenName)));
    }
}

/// <summary>
/// The message cards on screen, oldest first: which stay, which go and which make room. After
/// RailReader2's (MIT, same author), where a line in the status bar proved too easy to miss.
/// </summary>
/// <remarks>Used from the window's thread only, on which <paramref name="after"/> must call back.</remarks>
/// <param name="after">Runs an action once after a time, until disposed.</param>
/// <param name="canBeSeen">Whether the reader has the cards in view; a passing one waits while they have not.</param>
public sealed class NoticeBoard(Func<TimeSpan, Action, IDisposable> after, Func<bool>? canBeSeen = null)
{
    /// <summary>More would cover the page: the oldest that may go makes room.</summary>
    public const int Most = 4;

    private readonly HashSet<string> _hidden = new(StringComparer.Ordinal);

    public ObservableCollection<Notice> Shown { get; } = [];

    /// <summary>Eight seconds, and half a second more for each word past the twelfth.</summary>
    public static TimeSpan TimeToRead(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        return TimeSpan.FromSeconds(8 + 0.5 * Math.Max(0, words - 12));
    }

    public void Show(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (notice.IsProgress)
        {
            if (_hidden.Contains(notice.Slot)) return;   // closed by the reader: the job's outcome is still said
            if (Shown.FirstOrDefault(n => n.IsProgress && n.Slot == notice.Slot) is { } running)
            {
                // In place, so that its button is not replaced under the pointer.
                running.Text = notice.Text;
                running.Fraction = notice.Fraction;
                return;
            }
        }
        else _hidden.Remove(notice.Slot);

        if (Shown.FirstOrDefault(n => n.Slot == notice.Slot) is { } same) Remove(same);
        MakeRoomFor(notice);
        Shown.Add(notice);
        Release(notice);
    }

    /// <summary>A question or a failure is never closed for a passing card; one that is kept, or a job's progress, for none.</summary>
    private void MakeRoomFor(Notice notice)
    {
        while (Shown.Count >= Most)
        {
            var goes = Shown.FirstOrDefault(n => n.Passes)
                ?? (notice.Passes ? null : Shown.FirstOrDefault(n => !n.Kept && !n.IsProgress));
            if (goes is null) return;
            Remove(goes);
        }
    }

    /// <summary>The reader closed the card. A job's is not shown again until the job ends.</summary>
    public void Dismiss(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!Shown.Contains(notice)) return;
        if (notice.IsProgress) _hidden.Add(notice.Slot);
        Remove(notice);
    }

    /// <summary>Closes the card, then does what its button says.</summary>
    public void Act(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!Shown.Contains(notice)) return;
        Dismiss(notice);
        notice.Action?.Invoke();
    }

    /// <summary>A job is over: a progress card its outcome did not replace goes, and the next job's is shown.</summary>
    public void EndProgress(string key)
    {
        _hidden.Remove(key);
        if (Shown.FirstOrDefault(n => n.IsProgress && n.Slot == key) is { } left) Remove(left);
    }

    /// <summary>What the card stands for is no longer so.</summary>
    public void Close(string key)
    {
        if (Shown.FirstOrDefault(n => n.Slot == key) is { } card) Remove(card);
    }

    /// <summary>Closes the cards about a document's notes, which are no longer the ones shown.</summary>
    public void Withdraw(object about)
    {
        foreach (var notice in Shown.Where(n => ReferenceEquals(n.About, about)).ToList()) Remove(notice);
    }

    /// <summary>The pointer is on the card: it stays while it is being read.</summary>
    public void Hold(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        notice.Timer?.Dispose();
        notice.Timer = null;
    }

    /// <summary>The pointer left the card: its time starts again.</summary>
    public void Release(Notice notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        if (!notice.Passes || notice.Timer is not null || !Shown.Contains(notice)) return;
        IDisposable? timer = null;
        timer = after(TimeToRead(notice.Text), () =>
        {
            if (timer is null || notice.Timer != timer) return;   // held, begun again or gone while the call was on its way
            timer.Dispose();
            notice.Timer = null;
            // An outcome is news when the reader comes back to the window.
            if (canBeSeen?.Invoke() ?? true) Remove(notice);
            else Release(notice);
        });
        notice.Timer = timer;
    }

    /// <summary>The reader is back at the cards: what waited for them has its whole time from now, not what was left of a round.</summary>
    public void SeenAgain()
    {
        foreach (var notice in Shown.Where(n => n.Timer is not null).ToList())
        {
            Hold(notice);
            Release(notice);
        }
    }

    private void Remove(Notice notice)
    {
        Hold(notice);
        Shown.Remove(notice);
    }
}
