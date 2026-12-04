using RailNarrator.Domain;
using RailNarrator.Pdf.Annotations;
using Xunit;
using static RailNarrator.TestFixtures.SyntheticNarration;

namespace RailNarrator.Pdf.Tests;

/// <summary>
/// A note made a moment too late, and moving a note's target by sentences (ADR-0014): which
/// sentence was heard, and the sentence before it when the reader pressed the key just after the
/// narrator moved on.
/// </summary>
public sealed class HeardHistoryTests
{
    // s0 = u0 u1 u2, s1 = u3, s2 = u4 u5.
    private static NarrationPlan Plan()
    {
        ReadingUnit Unit(string id) => ProseUnit(id, id, Anchor("a" + id, 0, new PageRect(0, 0, 10, 10), new TextRange(0, 1)));
        var units = Enumerable.Range(0, 6).Select(i => Unit("u" + i)).ToList();
        NarrationSegment Segment(string id, params int[] at) => new(id, at.Select(i => units[i].Id).ToList(), ReadingUnitKind.Prose,
            "x", "en-GB", [], MathMode.Interpret, ScriptProvenance.SourceVerbatim, [], 1);
        return new NarrationPlan(
            new NarrationPlanHeader("plan", new ExtractionIdentity("deadbeefcafebabe", 1), "en-GB", MathMode.Interpret,
                NarrationVersions.MathPrompt, null, NarrationFilterSettings.Default),
            units, [Segment("s0", 0, 1, 2), Segment("s1", 3), Segment("s2", 4, 5)]);
    }

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void JustAfterTheNarratorMovesOn_TheSentenceBeforeIsTaken()
    {
        var heard = new HeardHistory(Plan());
        heard.Record("s0", "u0", S(0));
        heard.Record("s0", "u1", S(4));

        Assert.Equal(new HeardPick("s0", "u0", true), heard.Pick(S(5), S(2), wholePassage: false));
        Assert.Equal(new HeardPick("s0", "u1", false), heard.Pick(S(6.5), S(2), wholePassage: false));
        // Off: always the latest.
        Assert.Equal(new HeardPick("s0", "u1", false), heard.Pick(S(4.1), TimeSpan.Zero, wholePassage: false));
    }

    [Fact]
    public void ThePassageBeforeIsTakenWhenTheLatestPassageHasOnlyJustBegun()
    {
        var heard = new HeardHistory(Plan());
        heard.Record("s0", "u2", S(0));
        heard.Record("s1", "u3", S(5));

        Assert.Equal(new HeardPick("s0", null, true), heard.Pick(S(6), S(2), wholePassage: true));
        Assert.Equal(new HeardPick("s0", "u2", true), heard.Pick(S(6), S(2), wholePassage: false));
        Assert.Equal(new HeardPick("s1", null, false), heard.Pick(S(9), S(2), wholePassage: true));
    }

    [Fact]
    public void AfterASeek_WhatWasHeardElsewhereIsNeverTheTarget()
    {
        var heard = new HeardHistory(Plan());
        heard.Record("s2", "u5", S(0));
        heard.Record("s0", "u0", S(3));   // the reader went back to the start

        Assert.Equal(new HeardPick("s0", "u0", false), heard.Pick(S(3.5), S(2), wholePassage: false));
        Assert.Equal(new HeardPick("s0", null, false), heard.Pick(S(3.5), S(2), wholePassage: true));
    }

    [Fact]
    public void APassageWhoseSentenceWasNotKnown_TakesTheSentenceWhenItsTimingArrives()
    {
        var heard = new HeardHistory(Plan());
        heard.Record("s1", "u3", S(0));
        heard.Record("s2", null, S(4));           // no word timing yet: the passage
        Assert.Equal(new HeardPick("s1", "u3", true), heard.Pick(S(5), S(2), wholePassage: false));

        heard.Record("s2", "u5", S(8));           // timing arrived, the second sentence is being read
        heard.Record("s2", null, S(9));           // the passage's cue again says nothing new
        Assert.Equal(new HeardPick("s2", "u5", false), heard.Pick(S(10.5), S(2), wholePassage: false));
        // u5 does not follow u3: the passage before is not taken for a sentence...
        Assert.Equal(new HeardPick("s2", "u5", false), heard.Pick(S(8.5), S(2), wholePassage: false));
        // ...and nothing heard is nothing to pick.
        Assert.Null(new HeardHistory(Plan()).Pick(S(1), S(2), wholePassage: false));
    }

    [Fact]
    public void AfterTheSentenceBefore_ThePassageHeardBeforeIsFollowedBySentences()
    {
        var heard = new HeardHistory(Plan());
        heard.Record("s0", null, S(0));           // the whole passage, untimed
        heard.Record("s1", "u3", S(10));
        Assert.Equal(new HeardPick("s0", null, true), heard.Pick(S(11), S(2), wholePassage: false));
    }

    [Fact]
    public void ANewerCopyOfThePlanKeepsWhatWasHeard_APlanOfOtherPassagesDoesNot()
    {
        // Maths interpreted ahead of the reading replaces the plan with a copy whose passage has other words.
        var plan = Plan();
        var heard = new HeardHistory(plan);
        heard.Record("s0", "u0", S(0));
        heard.Record("s0", "u1", S(4));

        var interpreted = plan with { Segments = plan.Segments.Select(s => s.Id == "s2" ? s with { SpokenText = "y" } : s).ToList() };
        Assert.True(heard.Follow(interpreted));
        Assert.Same(interpreted, heard.Plan);
        Assert.Equal(new HeardPick("s0", "u0", true), heard.Pick(S(5), S(2), wholePassage: false));

        var other = plan with { Segments = plan.Segments.Take(2).ToList() };
        Assert.False(heard.Follow(other));
        Assert.False(heard.Follow(plan with { Header = plan.Header with { PlanId = "another" } }));
    }

    [Fact]
    public void StepsMoveOneSentenceAtATime_AcrossPassages_AndExtendOnEitherSide()
    {
        var plan = Plan();
        Assert.Equal(["u2"], SentenceSteps.Step(plan, ["u3"], -1, extend: false));
        Assert.Equal(["u4"], SentenceSteps.Step(plan, ["u3"], +1, extend: false));
        Assert.Equal(["u2", "u3"], SentenceSteps.Step(plan, ["u3"], -1, extend: true));
        Assert.Equal(["u3", "u4"], SentenceSteps.Step(plan, ["u3"], +1, extend: true));
        // From several: back keeps the last (the one just heard), on keeps the first.
        Assert.Equal(["u2"], SentenceSteps.Step(plan, ["u0", "u1", "u2"], -1, extend: false));
        Assert.Equal(["u0"], SentenceSteps.Step(plan, ["u0", "u1", "u2"], +1, extend: false));
        // The ends of the document.
        Assert.Null(SentenceSteps.Step(plan, ["u0"], -1, extend: false));
        Assert.Null(SentenceSteps.Step(plan, ["u5"], +1, extend: true));
        Assert.Null(SentenceSteps.Step(plan, ["nope"], +1, extend: false));
    }
}
