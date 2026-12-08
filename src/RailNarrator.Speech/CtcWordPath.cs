namespace RailNarrator.Speech;

/// <summary>
/// Where each word of a known transcript lies in the audio, from the two outputs of Cohere Transcribe 2's
/// alignment heads: a score per 80 ms frame for every label (<see cref="LabelSpans"/>, the best path through
/// the transcript's labels), and a score per 10 ms frame for "a word starts here" and "a word ends here"
/// (<see cref="PlaceWordBoundaries"/>, which moves each word's edges to the nearest likely boundary).
/// </summary>
/// <remarks>
/// Both follow the Hugging Face Transformers implementation for Cohere ASR V2 (Apache-2.0) step for step,
/// ties included: the model's published word times are reproduced only if the same path wins a tie.
/// Nothing here measures how well the audio fits the transcript. The label scores are not a recogniser's
/// (the best label of a frame is often not the spoken one), and a transcript with a wrong word is placed
/// as confidently as a right one (measured: a replaced word scored inside the range of untouched clips).
/// </remarks>
public static class CtcWordPath
{
    /// <summary>
    /// The best path through blank, label 1, blank, label 2, … and where each label lies on it.
    /// </summary>
    /// <param name="scores">Label scores, <paramref name="frames"/> rows of <paramref name="vocabulary"/>.</param>
    /// <param name="labels">The transcript's labels, in order, without blanks.</param>
    /// <param name="blank">The blank label.</param>
    /// <param name="subsampling">Feature frames (10 ms) per row of <paramref name="scores"/>.</param>
    /// <returns>
    /// For each label its first feature frame and the one after its last, or null when the audio has too
    /// few frames to hold the labels even at two steps a frame.
    /// </returns>
    public static (int Start, int End)[]? LabelSpans(
        ReadOnlySpan<float> scores, int frames, int vocabulary, IReadOnlyList<int> labels, int blank, int subsampling)
    {
        ArgumentNullException.ThrowIfNull(labels);
        if (frames <= 0 || vocabulary <= 0 || scores.Length != (long)frames * vocabulary)
            throw new ArgumentException("The scores are not frames × vocabulary.", nameof(scores));
        if (labels.Count == 0) return [];

        // A label repeated needs a blank between its two occurrences. When the frames are too few for one
        // step each, the path takes two steps a frame, and a step is half a frame long.
        int needed = labels.Count;
        for (int i = 1; i < labels.Count; i++) if (labels[i] == labels[i - 1]) needed++;
        int split = frames >= needed ? 1 : 2 * frames >= needed ? 2 : 0;
        if (split == 0) return null;

        int stateCount = 2 * labels.Count + 1;
        var states = new int[stateCount];
        Array.Fill(states, blank);
        for (int i = 0; i < labels.Count; i++) states[2 * i + 1] = labels[i];
        // From a label straight to the next, over the blank between them, only when the two differ.
        var skip = new bool[stateCount];
        for (int s = 2; s < stateCount; s++) skip[s] = states[s] != blank && states[s] != states[s - 2];

        int steps = frames * split;
        var previous = new double[stateCount];
        Array.Fill(previous, double.NegativeInfinity);
        previous[0] = scores[states[0]];
        if (stateCount > 1) previous[1] = scores[states[1]];
        var back = new byte[(long)steps * stateCount];
        var current = new double[stateCount];
        for (int t = 1; t < steps; t++)
        {
            var row = scores.Slice(t / split * vocabulary, vocabulary);
            var backRow = back.AsSpan(t * stateCount, stateCount);
            for (int s = 0; s < stateCount; s++)
            {
                // The first of equal scores wins: stay, then advance, then skip.
                double best = previous[s];
                byte from = 0;
                if (s >= 1 && previous[s - 1] > best) { best = previous[s - 1]; from = 1; }
                if (s >= 2 && skip[s] && previous[s - 2] > best) { best = previous[s - 2]; from = 2; }
                backRow[s] = from;
                current[s] = best + row[states[s]];
            }
            (previous, current) = (current, previous);
        }

        // The path ends on the last label or on the blank after it.
        int state = stateCount - 2 + (previous[stateCount - 1] > previous[stateCount - 2] ? 1 : 0);
        var path = new int[steps];
        for (int t = steps - 1; t >= 0; t--)
        {
            path[t] = state;
            state -= back[(long)t * stateCount + state];
        }

        // States occur in order along the path, so a label's steps are one run.
        int hop = subsampling / split;
        var spans = new (int Start, int End)[labels.Count];
        int at = 0;
        for (int i = 0; i < labels.Count; i++)
        {
            int wanted = 2 * i + 1;
            while (at < steps && path[at] < wanted) at++;
            int start = at;
            while (at < steps && path[at] == wanted) at++;
            spans[i] = (start * hop, at * hop);
        }
        return spans;
    }

    /// <summary>
    /// Places the start and end of every word: start₁ &lt; end₁ ≤ start₂ &lt; end₂ ≤ …, each word at least
    /// <paramref name="minDuration"/> frames long and each edge within <paramref name="window"/> frames of
    /// where the label path put it, so as to make the sum of the edges' scores largest, less
    /// <paramref name="penalty"/> for each frame an edge moves from the path's.
    /// </summary>
    /// <param name="startScores">Log-probability that a word starts at each feature frame.</param>
    /// <param name="endScores">Log-probability that a word ends at each feature frame.</param>
    /// <param name="anchors">Each word's start and end from the label path, in feature frames.</param>
    /// <returns>The frames, or null when no placement keeps to the limits.</returns>
    public static (int Start, int End)[]? PlaceWordBoundaries(
        ReadOnlySpan<double> startScores, ReadOnlySpan<double> endScores, IReadOnlyList<(int Start, int End)> anchors,
        double window, double penalty, int minDuration)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        if (startScores.Length != endScores.Length) throw new ArgumentException("One score of each kind per frame.", nameof(endScores));
        if (anchors.Count == 0) return [];
        int positions = startScores.Length;
        const double Unreachable = -1e18;

        int boundaries = 2 * anchors.Count;
        var lows = new int[boundaries];
        // For each edge and each frame in its window: the frame of the edge before it on the best way here.
        var backpointers = new int[boundaries][];
        double[] previousBest = [];
        int[] previousBestIndex = [];
        double[] values = [];
        int previousStart = 0, previousLength = 0;

        for (int boundary = 0; boundary < boundaries; boundary++)
        {
            bool isEnd = boundary % 2 == 1;
            double anchor = isEnd ? anchors[boundary / 2].End : anchors[boundary / 2].Start;
            int low = (int)Math.Max(0, Math.Floor(anchor - window));
            int high = (int)Math.Min(positions - 1, Math.Ceiling(anchor + window));
            if (low > high) return null;
            int length = high - low + 1;
            var source = isEnd ? endScores : startScores;
            values = new double[length];
            var pointers = new int[length];
            // An end comes at least the minimum length after its start; a start no earlier than the end before it.
            int gap = isEnd ? minDuration : 0;
            double largest = double.NegativeInfinity;
            for (int i = 0; i < length; i++)
            {
                int position = low + i;
                double score = source[position] - penalty * Math.Abs(position - anchor);
                if (boundary == 0)
                {
                    values[i] = score;
                }
                else
                {
                    int latest = Math.Min(position - gap, previousStart + previousLength - 1) - previousStart;
                    if (latest >= 0 && previousBest[latest] > Unreachable / 2)
                    {
                        values[i] = score + previousBest[latest];
                        pointers[i] = previousBestIndex[latest];
                    }
                    else
                    {
                        values[i] = Unreachable;
                        pointers[i] = latest >= 0 ? previousBestIndex[latest] : 0;
                    }
                }
                if (values[i] > largest) largest = values[i];
            }
            if (largest < Unreachable / 2) return null;

            lows[boundary] = low;
            backpointers[boundary] = pointers;
            previousStart = low;
            previousLength = length;
            // The best value at or before each frame, and where it is: among equals, the latest.
            previousBest = new double[length];
            previousBestIndex = new int[length];
            double running = double.NegativeInfinity;
            int runningIndex = 0;
            for (int i = 0; i < length; i++)
            {
                if (values[i] > running) running = values[i];
                if (values[i] >= running) runningIndex = i;
                previousBest[i] = running;
                previousBestIndex[i] = runningIndex;
            }
        }

        int best = 0;
        for (int i = 1; i < values.Length; i++) if (values[i] > values[best]) best = i;
        var path = new int[boundaries];
        int index = best;
        path[boundaries - 1] = lows[boundaries - 1] + index;
        for (int boundary = boundaries - 1; boundary > 0; boundary--)
        {
            index = backpointers[boundary][index];
            path[boundary - 1] = lows[boundary - 1] + index;
        }

        var placed = new (int Start, int End)[anchors.Count];
        for (int word = 0; word < anchors.Count; word++) placed[word] = (path[2 * word], path[2 * word + 1]);
        return placed;
    }
}
