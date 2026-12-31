using Xunit;
using RailNarrator.Infrastructure;

namespace RailNarrator.Infrastructure.Tests;

public sealed class NoticeBoardTests
{
    private readonly List<Pending> _timers = [];
    private bool _seen = true;
    private readonly NoticeBoard _board;

    public NoticeBoardTests() => _board = new NoticeBoard((time, then) =>
    {
        var timer = new Pending(time, then);
        _timers.Add(timer);
        return timer;
    }, () => _seen);

    private sealed class Pending(TimeSpan time, Action then) : IDisposable
    {
        public TimeSpan Time { get; } = time;
        public bool Live { get; private set; } = true;
        public void Dispose() => Live = false;
        public void Fire() => then();
    }

    private void PassTime() { foreach (var t in _timers.Where(t => t.Live).ToList()) t.Fire(); }

    private string[] Texts => [.. _board.Shown.Select(n => n.Text)];

    private static Notice Job(int done) => new($"{done} of 10", NoticeKind.Progress, "Stop", () => { }) { Key = "job", Fraction = done / 10.0 };

    [Fact]
    public void WhatIsDoneGoesByItself_AQuestionAndAFailureStay()
    {
        _board.Show(new("saved", NoticeKind.Done));
        _board.Show(new("cannot", NoticeKind.Info));
        _board.Show(new("delete?", NoticeKind.Attention));
        _board.Show(new("failed", NoticeKind.Error));
        _board.Show(new("narrated", NoticeKind.Done) { Kept = true });
        PassTime();
        Assert.Equal(["delete?", "failed", "narrated"], Texts);
    }

    [Fact]
    public void APassingCardWaits_WhileItIsPointedAt_AndWhileNobodyCanSeeIt()
    {
        var card = new Notice("saved", NoticeKind.Done);
        _board.Show(card);
        _board.Hold(card);
        PassTime();
        Assert.Single(_board.Shown);

        _board.Release(card);
        _seen = false;
        PassTime();
        Assert.Single(_board.Shown);

        _seen = true;
        PassTime();
        Assert.Empty(_board.Shown);
        Assert.DoesNotContain(_timers, t => t.Live);
    }

    [Fact]
    public void ACardThatWaited_HasItsWholeTimeOnceTheReaderIsBack()
    {
        var pointedAt = new Notice("pointed at", NoticeKind.Done);
        _board.Show(new("saved", NoticeKind.Done));
        _board.Show(new("failed", NoticeKind.Error));
        _board.Show(pointedAt);
        _board.Hold(pointedAt);
        _seen = false;
        PassTime();
        var due = _timers.Single(t => t.Live);   // the round it is waiting in, which may end at once

        _seen = true;
        _board.SeenAgain();
        due.Fire();
        Assert.Equal(["saved", "failed", "pointed at"], Texts);
        Assert.Equal(NoticeBoard.TimeToRead("saved"), Assert.Single(_timers, t => t.Live).Time);

        PassTime();
        Assert.Equal(["failed", "pointed at"], Texts);
    }

    [Fact]
    public void ATimerThatWasOnItsWay_DoesNotCloseACardNowPointedAt()
    {
        var card = new Notice("saved", NoticeKind.Done);
        _board.Show(card);
        var due = _timers.Single();
        _board.Hold(card);
        due.Fire();
        Assert.Single(_board.Shown);
    }

    [Fact]
    public void ALongerMessageStaysLonger()
    {
        Assert.Equal(TimeSpan.FromSeconds(8), NoticeBoard.TimeToRead("Copied."));
        Assert.Equal(TimeSpan.FromSeconds(12), NoticeBoard.TimeToRead(string.Join(' ', Enumerable.Repeat("word", 20))));
    }

    [Fact]
    public void AQuestionIsNotClosedForAPassingCard_ButTheOldestIsForAnother()
    {
        for (int i = 1; i <= NoticeBoard.Most; i++) _board.Show(new($"question {i}", NoticeKind.Attention));
        _board.Show(new("copied", NoticeKind.Done));
        Assert.Equal(["question 1", "question 2", "question 3", "question 4", "copied"], Texts);

        _board.Show(new("question 5", NoticeKind.Attention));
        Assert.Equal(["question 2", "question 3", "question 4", "question 5"], Texts);
    }

    [Fact]
    public void AKeptCardAndAJobNeverMakeRoom()
    {
        for (int i = 1; i <= 3; i++) _board.Show(new($"notes {i}", NoticeKind.Attention) { Kept = true });
        _board.Show(Job(1));
        _board.Show(new("failed", NoticeKind.Error));
        _board.Show(new("failed again", NoticeKind.Error));
        Assert.Equal(["notes 1", "notes 2", "notes 3", "1 of 10", "failed again"], Texts);
    }

    [Fact]
    public void AJobHasOneCard_UpdatedInPlace_AndItsOutcomeTakesItsPlace()
    {
        _board.Show(Job(1));
        var card = _board.Shown.Single();
        var changed = new List<string?>();
        card.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _board.Show(Job(2));
        Assert.Same(card, Assert.Single(_board.Shown));
        Assert.Equal("2 of 10", card.Text);
        Assert.Equal(0.2, card.Fraction);
        Assert.Equal([nameof(Notice.Text), nameof(Notice.SpokenName), nameof(Notice.Fraction)], changed);

        _board.Show(new("done", NoticeKind.Done) { Key = "job" });
        Assert.Equal(["done"], Texts);
    }

    [Fact]
    public void AJobsCardTheReaderClosed_StaysClosed_UntilTheJobEnds()
    {
        _board.Show(Job(1));
        _board.Dismiss(_board.Shown.Single());
        _board.Show(Job(2));
        Assert.Empty(_board.Shown);

        _board.Show(new("done", NoticeKind.Done) { Key = "job" });
        Assert.Equal(["done"], Texts);
        _board.Show(Job(1));
        Assert.Equal(["1 of 10"], Texts);

        _board.Dismiss(_board.Shown.Single());
        _board.EndProgress("job");
        _board.Show(Job(1));
        Assert.Equal(["1 of 10"], Texts);
        _board.EndProgress("job");
        Assert.Empty(_board.Shown);
    }

    [Fact]
    public void EndingAJob_LeavesItsOutcome()
    {
        _board.Show(Job(1));
        _board.Show(new("failed", NoticeKind.Error) { Key = "job" });
        _board.EndProgress("job");
        Assert.Equal(["failed"], Texts);
    }

    [Fact]
    public void TheSameMessageAgain_IsOneCard_WithItsNewAction()
    {
        int first = 0, second = 0;
        _board.Show(new("delete?", NoticeKind.Attention, "Delete", () => first++));
        _board.Show(new("other", NoticeKind.Attention));
        _board.Show(new("delete?", NoticeKind.Attention, "Delete", () => second++));
        Assert.Equal(["other", "delete?"], Texts);
        _board.Act(_board.Shown[1]);
        Assert.Equal((0, 1), (first, second));
        Assert.Equal(["other"], Texts);
    }

    [Fact]
    public void AnActionRunsOnce_AndAfterItsCardIsClosed()
    {
        int runs = 0;
        Notice? card = null;
        card = new Notice("again?", NoticeKind.Attention, "Again", () => { runs++; Assert.DoesNotContain(card!, _board.Shown); });
        _board.Show(card);
        _board.Act(card);
        _board.Act(card);
        Assert.Equal(1, runs);
    }

    [Fact]
    public void CardsAboutADocumentGoWithIt()
    {
        object notes = new(), others = new();
        _board.Show(new("removed", NoticeKind.Attention) { About = notes, Kept = true });
        _board.Show(new("elsewhere", NoticeKind.Attention) { About = others });
        _board.Show(new("general", NoticeKind.Attention));
        _board.Withdraw(notes);
        Assert.Equal(["elsewhere", "general"], Texts);
    }

    [Fact]
    public void ACardThatNoLongerHoldsIsClosedByItsKey()
    {
        _board.Show(new("could not open", NoticeKind.Error) { Key = "open" });
        _board.Show(new("other", NoticeKind.Error));
        _board.Close("open");
        _board.Close("open");
        Assert.Equal(["other"], Texts);
    }

    [Fact]
    public void AFailureIsHeardAsOne()
    {
        Assert.Equal("Error: no file", new Notice("no file", NoticeKind.Error).SpokenName);
        Assert.Equal("saved", new Notice("saved", NoticeKind.Done).SpokenName);
    }
}
