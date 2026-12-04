using RailNarrator.Domain;

namespace RailNarrator.Pdf.Annotations;

/// <summary>
/// Moving a note's target by sentences, in the order the narration reads them: the reader heard the
/// sentence that mattered a moment before pressing the key, or wants the one after it as well.
/// </summary>
public static class SentenceSteps
{
    /// <summary>Every reading unit the narration reads, in reading order (the plan's passages, in order).</summary>
    public static IReadOnlyList<string> Order(NarrationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return plan.Segments.SelectMany(s => s.ReadingUnitIds).Where(id => plan.Unit(id) is not null)
            .Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The sentences after a step from <paramref name="units"/> (a run in reading order).
    /// </summary>
    /// <param name="direction">-1 for back (the sentence before), +1 for on.</param>
    /// <param name="extend">
    /// Take in the neighbouring sentence and keep the rest. Without it, the target becomes one
    /// sentence: the one before or after a single sentence; from several, the last (back) or the
    /// first (on), so a passage taken whole narrows to the sentence at the end just heard.
    /// </param>
    /// <returns>Null when there is no sentence that way (the start or end of the document), or the run is not in the plan.</returns>
    public static IReadOnlyList<string>? Step(NarrationPlan plan, IReadOnlyList<string> units, int direction, bool extend)
    {
        ArgumentNullException.ThrowIfNull(units);
        if (direction is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(direction));
        var order = Order(plan);
        var at = units.Select(id => IndexOf(order, id)).Where(i => i >= 0).ToList();
        if (at.Count == 0) return null;
        int first = at.Min(), last = at.Max();
        if (extend)
        {
            int next = direction < 0 ? first - 1 : last + 1;
            if (next < 0 || next >= order.Count) return null;
            return Run(order, Math.Min(first, next), Math.Max(last, next));
        }
        if (first != last) return [order[direction < 0 ? last : first]];
        int to = first + direction;
        return to < 0 || to >= order.Count ? null : [order[to]];
    }

    private static List<string> Run(IReadOnlyList<string> order, int from, int to)
        => Enumerable.Range(from, to - from + 1).Select(i => order[i]).ToList();

    internal static int IndexOf(IReadOnlyList<string> order, string id)
    {
        for (int i = 0; i < order.Count; i++)
            if (string.Equals(order[i], id, StringComparison.Ordinal)) return i;
        return -1;
    }
}

/// <summary>What <see cref="HeardHistory.Pick"/> chose.</summary>
/// <param name="SegmentId">The passage.</param>
/// <param name="UnitId">The sentence; null when the narration could not say which of the passage's sentences it was reading.</param>
/// <param name="LookedBack">The one before the latest was taken, because the latest had only just begun.</param>
public sealed record HeardPick(string SegmentId, string? UnitId, bool LookedBack);

/// <summary>
/// The sentences most recently heard, each with when it began in listening time (time with the
/// narration audible; a pause does not count). A note made a moment after the narrator moved on is
/// meant for the sentence before: <see cref="Pick"/> takes that one when the latest began less than
/// the reader's look-back ago (ADR-0014).
/// </summary>
/// <remarks>
/// Only what was heard in reading order counts as "before": after a seek, the sentence heard before
/// it is elsewhere in the document, and is never the target. Used on one thread.
/// </remarks>
public sealed class HeardHistory
{
    /// <summary>How many sentences are remembered.</summary>
    public const int Capacity = 16;

    private NarrationPlan _plan;
    private readonly IReadOnlyList<string> _order;
    private readonly Dictionary<string, int> _segmentIndex;
    private readonly List<Heard> _heard = [];

    private sealed record Heard(string SegmentId, string? UnitId, TimeSpan Since);

    public HeardHistory(NarrationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        _plan = plan;
        _order = SentenceSteps.Order(plan);
        _segmentIndex = plan.Segments.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
    }

    /// <summary>The plan the history is of.</summary>
    public NarrationPlan Plan => _plan;

    /// <summary>
    /// Takes a newer copy of the same plan: the same passages of the same sentences, some passage's
    /// words changed (maths interpreted ahead of the reading, a script edit). What was heard stands.
    /// </summary>
    /// <returns>False for a plan of other passages or sentences, whose history must start again.</returns>
    public bool Follow(NarrationPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (ReferenceEquals(plan, _plan)) return true;
        if (plan.Header.PlanId != _plan.Header.PlanId || plan.Segments.Count != _plan.Segments.Count) return false;
        for (int i = 0; i < plan.Segments.Count; i++)
            if (plan.Segments[i].Id != _plan.Segments[i].Id || !plan.Segments[i].ReadingUnitIds.SequenceEqual(_plan.Segments[i].ReadingUnitIds))
                return false;
        _plan = plan;
        return true;
    }

    /// <summary>
    /// A cue heard at <paramref name="listened"/>: its passage and, when the cue says, its sentence.
    /// The same sentence again records nothing; a sentence learnt for a passage whose sentence was
    /// not known (its word timing arrived while it played) takes the passage's place, from now.
    /// </summary>
    public void Record(string segmentId, string? unitId, TimeSpan listened)
    {
        ArgumentNullException.ThrowIfNull(segmentId);
        if (!_segmentIndex.ContainsKey(segmentId)) return;
        if (_heard.Count > 0 && _heard[^1] is { } last && last.SegmentId == segmentId)
        {
            if (last.UnitId == unitId || unitId is null) return;
            if (last.UnitId is null) { _heard[^1] = new Heard(segmentId, unitId, listened); return; }
        }
        _heard.Add(new Heard(segmentId, unitId, listened));
        if (_heard.Count > Capacity) _heard.RemoveAt(0);
    }

    public void Clear() => _heard.Clear();

    /// <summary>
    /// What a note made now is for: the latest sentence heard (with <paramref name="wholePassage"/>,
    /// the latest passage), or the one before it when the latest began less than
    /// <paramref name="lookBack"/> ago and was heard straight after it.
    /// </summary>
    /// <returns>Null when nothing has been heard.</returns>
    public HeardPick? Pick(TimeSpan listened, TimeSpan lookBack, bool wholePassage)
    {
        if (_heard.Count == 0) return null;
        var latest = _heard[^1];
        if (wholePassage)
        {
            // The passage's first entry at the end of the list: when the passage began.
            int start = _heard.Count - 1;
            while (start > 0 && _heard[start - 1].SegmentId == latest.SegmentId) start--;
            var began = _heard[start];
            if (lookBack > TimeSpan.Zero && listened - began.Since < lookBack && start > 0
                && _segmentIndex[_heard[start - 1].SegmentId] + 1 == _segmentIndex[latest.SegmentId])
                return new HeardPick(_heard[start - 1].SegmentId, null, true);
            return new HeardPick(latest.SegmentId, null, false);
        }
        if (lookBack > TimeSpan.Zero && listened - latest.Since < lookBack && _heard.Count > 1
            && _heard[^2] is { } before && Follows(before, latest))
            return new HeardPick(before.SegmentId, before.UnitId, true);
        return new HeardPick(latest.SegmentId, latest.UnitId, false);
    }

    /// <summary>The later one was heard straight after the earlier, in reading order.</summary>
    private bool Follows(Heard earlier, Heard later)
    {
        var (_, earlierLast) = Span(earlier);
        var (laterFirst, _) = Span(later);
        return earlierLast >= 0 && laterFirst >= 0 && earlierLast + 1 == laterFirst;
    }

    /// <summary>The first and last positions in reading order an entry covers: its sentence, or its passage's.</summary>
    private (int First, int Last) Span(Heard heard)
    {
        if (heard.UnitId is { } unit)
        {
            int i = SentenceSteps.IndexOf(_order, unit);
            return (i, i);
        }
        var ids = _plan.Segment(heard.SegmentId)?.ReadingUnitIds ?? [];
        var at = ids.Select(id => SentenceSteps.IndexOf(_order, id)).Where(i => i >= 0).ToList();
        return at.Count == 0 ? (-1, -1) : (at.Min(), at.Max());
    }
}
