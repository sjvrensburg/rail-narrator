using System.Collections.Concurrent;
using RailNarrator.Domain;
using RailNarrator.Speech;
using RailNarrator.TestFixtures;
using Xunit;

namespace RailNarrator.Domain.Tests;

/// <summary>
/// Work the coordinator has under way is not thrown away by a change that still wants it, maths
/// ahead is interpreted several passages at a time when asked to be, and the window is not handed
/// a snapshot every frame for a position that only a progress bar shows.
/// </summary>
public sealed class CoordinatorPreparationTests
{
    private static NarrationPlan PlanWith(int segments)
    {
        var units = new List<ReadingUnit>();
        for (int i = 0; i < segments; i++)
        {
            var anchor = SyntheticNarration.Anchor($"a{i}", 0, new PageRect(72, 100 + i * 16, 300, 112 + i * 16));
            units.Add(SyntheticNarration.ProseUnit($"u{i}", $"Sentence number {i} of the document.", anchor));
        }
        return SyntheticNarration.Plan(units);
    }

    private static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 < deadline, $"Timed out waiting for {what}.");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Speaks as the fake does, but holds the passages named until released. Counts the requests
    /// for each text. Like a native engine mid-call, it may ignore cancellation while it holds.
    /// </summary>
    internal sealed class HeldTts(bool honoursCancellation = true, params string[] held) : ITtsProvider
    {
        private readonly FakeTtsProvider _inner = new();
        private readonly HashSet<string> _held = new(held, StringComparer.Ordinal);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentDictionary<string, int> Requests { get; } = new(StringComparer.Ordinal);
        public int RequestsFor(string text) => Requests.GetValueOrDefault(text);
        /// <summary>The texts asked for, in the order they were asked for.</summary>
        public ConcurrentQueue<string> Order { get; } = new();
        public string ProviderId => _inner.ProviderId;
        public Task<TtsCapabilities> GetCapabilitiesAsync(CancellationToken ct = default) => _inner.GetCapabilitiesAsync(ct);
        public Task<IReadOnlyList<TtsVoice>> ListVoicesAsync(CancellationToken ct = default) => _inner.ListVoicesAsync(ct);
        public Task<ProviderSelfTestResult> SelfTestAsync(string voiceId, CancellationToken ct = default) => _inner.SelfTestAsync(voiceId, ct);
        public ValueTask DisposeAsync() => _inner.DisposeAsync();

        public async Task<TtsSynthesisResult> SynthesizeAsync(TtsSynthesisRequest request, CancellationToken ct = default)
        {
            Requests.AddOrUpdate(request.Text, 1, (_, n) => n + 1);
            Order.Enqueue(request.Text);
            if (_held.Contains(request.Text))
            {
                if (honoursCancellation) await Release.Task.WaitAsync(ct);
                else await Release.Task;
            }
            return await _inner.SynthesizeAsync(request, honoursCancellation ? ct : CancellationToken.None);
        }
    }

    private sealed class MemoryStore : ISpeechAssetStore
    {
        private readonly ConcurrentDictionary<string, (SpeechAsset Asset, byte[] Pcm)> _items = new(StringComparer.Ordinal);
        public IReadOnlyList<SpeechAsset> Assets => _items.Values.Select(v => v.Asset).ToList();
        public Task<SpeechAsset?> TryGetAsync(string assetId, CancellationToken ct = default)
            => Task.FromResult(_items.TryGetValue(assetId, out var v) ? v.Asset : null);
        public Task StoreAsync(SpeechAsset asset, ReadOnlyMemory<byte> pcm, CancellationToken ct = default)
        {
            _items[asset.Id] = (asset, pcm.ToArray());
            return Task.CompletedTask;
        }
        public Task<ReadOnlyMemory<byte>?> TryLoadPcmAsync(string assetId, CancellationToken ct = default)
            => Task.FromResult(_items.TryGetValue(assetId, out var v) ? (ReadOnlyMemory<byte>?)v.Pcm : null);
        public Task InvalidateAsync(string documentContentHash, CancellationToken ct = default)
        {
            _items.Clear();
            return Task.CompletedTask;
        }
    }

    // ---- synthesis under way is kept -----------------------------------------------------

    /// <summary>
    /// Play pressed while the first passage is being synthesised for the lookahead started at load.
    /// Play advanced the generation, which cancelled that synthesis and began it again: the reader
    /// waited for the passage twice.
    /// </summary>
    [Fact]
    public async Task PlayWhileThePassageIsSynthesised_JoinsThatSynthesis()
    {
        var plan = PlanWith(3);
        string first = plan.Segments[0].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, first);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 1, LookaheadSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        await WaitUntil(() => tts.RequestsFor(first) == 1, "the lookahead to begin the first passage");

        var play = coordinator.PlayAsync();
        await Task.Delay(100);
        tts.Release.SetResult();
        await play.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, transport.PlayCount);
        Assert.Equal(plan.Segments[0].Id, transport.Loaded.Single().SegmentId);
        Assert.Equal(1, tts.RequestsFor(first));
    }

    /// <summary>
    /// Stop, then Play again, while the passage is still being synthesised: the second Play is
    /// given the synthesis the first began, not a second one.
    /// </summary>
    [Fact]
    public async Task StopAndPlayAgainWhileThePassageIsSynthesised_SynthesiseItOnce()
    {
        var plan = PlanWith(3);
        string first = plan.Segments[0].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, first);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 1, LookaheadSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        var play = coordinator.PlayAsync();
        await WaitUntil(() => tts.RequestsFor(first) == 1, "the first passage to be under way");

        await coordinator.StopAsync();
        await play.WaitAsync(TimeSpan.FromSeconds(5));   // overtaken: it gives up quietly
        var again = coordinator.PlayAsync();
        await Task.Delay(100);
        tts.Release.SetResult();
        await again.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, transport.PlayCount);
        Assert.Equal(1, tts.RequestsFor(first));
    }

    /// <summary>
    /// Stop, then Play again, while the lookahead synthesises a passage further ahead than the next.
    /// Neither moves the reading position, but each advanced the generation, and work more than one
    /// passage past the position was cancelled as unwanted and begun again by the new lookahead.
    /// </summary>
    [Fact]
    public async Task StopAndPlayAgain_KeepTheLookaheadsSynthesisFurtherAhead()
    {
        var plan = PlanWith(6);
        string third = plan.Segments[2].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, third);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 4, LookaheadSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        await WaitUntil(() => transport.State == PlaybackState.Playing && tts.RequestsFor(third) >= 1, "reading, and the third passage under way");

        await coordinator.StopAsync();
        await coordinator.PlayAsync();
        await WaitUntil(() => transport.State == PlaybackState.Playing, "reading again");
        await Task.Delay(200);   // the new lookahead reaches the third passage
        Assert.Equal(1, tts.RequestsFor(third));

        tts.Release.SetResult();
        await WaitUntil(() => tts.RequestsFor(plan.Segments[3].SpokenText) >= 1, "the lookahead to go on past the third passage");
        Assert.Equal(1, tts.RequestsFor(third));
    }

    /// <summary>
    /// Pause and Resume while the next passage is being synthesised. Resume restarted the
    /// lookahead, which cancelled that synthesis though the generation had not changed.
    /// </summary>
    [Fact]
    public async Task PauseAndResume_DoNotRestartTheNextPassagesSynthesis()
    {
        var plan = PlanWith(3);
        string second = plan.Segments[1].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, second);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 2, LookaheadSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        await WaitUntil(() => transport.State == PlaybackState.Playing && tts.RequestsFor(second) >= 1, "reading, and the next passage under way");
        Assert.Equal(1, tts.RequestsFor(second));

        await coordinator.PauseAsync();
        await coordinator.ResumeAsync();
        await Task.Delay(100);
        tts.Release.SetResult();
        await WaitUntil(() => transport.QueuedSegmentId == plan.Segments[1].Id, "the next passage to be queued behind the first");

        Assert.Equal(1, tts.RequestsFor(second));
    }

    /// <summary>
    /// A synthesis that finishes after the generation moved on is stored. It was dropped before the
    /// store, so the work was lost whenever an engine (a native call, which cannot be interrupted)
    /// finished a passage after a seek or a voice change; its asset id names its words and voice,
    /// so it is safe to keep. Not played: the reader chose another voice.
    /// </summary>
    [Fact]
    public async Task ASynthesisFinishedAfterAVoiceChange_IsStored_ButNotPlayed()
    {
        var plan = PlanWith(2);
        string first = plan.Segments[0].SpokenText;
        var tts = new HeldTts(honoursCancellation: false, first);
        var store = new MemoryStore();
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport, store,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 1, LookaheadSeconds: 0, VoiceId: "fake-default"));
        await coordinator.LoadPlanAsync(plan);
        await WaitUntil(() => tts.RequestsFor(first) == 1, "the first passage to be under way");

        await coordinator.SetVoiceAsync("fake-alternate");
        tts.Release.SetResult();

        await WaitUntil(() => store.Assets.Any(a => a.SegmentId == plan.Segments[0].Id && a.VoiceId == "fake-default"),
            "the old voice's passage to be stored");
        await WaitUntil(() => store.Assets.Any(a => a.SegmentId == plan.Segments[0].Id && a.VoiceId == "fake-alternate"),
            "the new voice's passage to be stored");

        await coordinator.PlayAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("fake-alternate", transport.Loaded.Single().Asset.VoiceId);
    }

    /// <summary>
    /// Next pressed while the next passage is being synthesised for the lookahead: the seek is
    /// given that synthesis instead of cancelling it and asking for the passage again.
    /// </summary>
    [Fact]
    public async Task NextWhileTheNextPassageIsSynthesised_JoinsThatSynthesis()
    {
        var plan = PlanWith(4);
        string second = plan.Segments[1].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, second);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 2, LookaheadSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        await WaitUntil(() => transport.State == PlaybackState.Playing && tts.RequestsFor(second) >= 1, "reading, and the next passage under way");

        var next = coordinator.NextSegmentAsync();
        await Task.Delay(100);
        tts.Release.SetResult();
        await next.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(plan.Segments[1].Id, transport.Loaded[^1].SegmentId);
        Assert.Equal(1, tts.RequestsFor(second));
    }

    [Fact]
    public async Task ASeekToAPassageTheLookaheadIsSynthesising_JoinsThatSynthesis()
    {
        // "Wanted" was judged at the passage being left (the one read and the next), so a click on
        // a passage further ahead cancelled its synthesis and began it again.
        var plan = PlanWith(6);
        string fourth = plan.Segments[3].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, fourth);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 4, LookaheadSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        await WaitUntil(() => transport.State == PlaybackState.Playing && tts.RequestsFor(fourth) >= 1, "reading, and the fourth passage under way");

        var seek = coordinator.GoToSegmentAsync(plan.Segments[3].Id);
        await Task.Delay(100);
        tts.Release.SetResult();
        await seek.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(plan.Segments[3].Id, transport.Loaded[^1].SegmentId);
        Assert.Equal(1, tts.RequestsFor(fourth));
    }

    /// <summary>
    /// The reading moves on while the lookahead is held at a passage far ahead, until the clips of
    /// the passages it began from are released. Looking again from where it began, the lookahead
    /// prepared those a second time before the ones the reading was about to reach.
    /// </summary>
    [Fact]
    public async Task PassagesReadWhileTheLookaheadWasAtWork_AreNotPreparedAgain()
    {
        var plan = PlanWith(12);
        string ninth = plan.Segments[8].SpokenText;
        var tts = new HeldTts(honoursCancellation: true, ninth);
        var transport = new FakeAudioTransport();
        await using var coordinator = new NarrationCoordinator(tts, transport,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 8, LookaheadSeconds: 0, PreRollSeconds: 0));
        await coordinator.LoadPlanAsync(plan);
        await WaitUntil(() => tts.Order.Count >= 8, "the first eight passages");
        await coordinator.PlayAsync();
        for (int at = 1; at <= 5; at++)
        {
            // The pass begun at the second passage is held at the ninth before the reading goes on.
            if (at == 2) await WaitUntil(() => tts.RequestsFor(ninth) == 1, "the ninth passage to be under way");
            await WaitUntil(() => transport.QueuedSegmentId == plan.Segments[at].Id, $"passage {at} to be queued");
            Assert.True(transport.RaiseClipAdvanced());
        }

        tts.Release.SetResult();
        await WaitUntil(() => tts.RequestsFor(plan.Segments[11].SpokenText) == 1, "the lookahead to reach the last passage");

        Assert.Equal(plan.Segments.Select(s => s.SpokenText), tts.Order);   // each once, in order
    }

    // ---- maths interpreted ahead, several at a time -------------------------------------

    /// <summary>Interprets every pending passage after the test releases it, counting how many it holds at once.</summary>
    private sealed class CountingResolver : ISegmentResolver
    {
        private int _running;
        public int MostAtOnce;
        public ConcurrentQueue<string> Started { get; } = new();
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<NarrationSegment> ResolveAsync(NarrationPlan plan, NarrationSegment segment, CancellationToken ct = default)
        {
            if (segment.Provenance != ScriptProvenance.PendingInterpretation) return segment;
            Started.Enqueue(segment.Id);
            int now = Interlocked.Increment(ref _running);
            int seen;
            while ((seen = Volatile.Read(ref MostAtOnce)) < now && Interlocked.CompareExchange(ref MostAtOnce, now, seen) != seen) { }
            try { await Release.Task.WaitAsync(ct); }
            finally { Interlocked.Decrement(ref _running); }
            string words = $"Interpreted passage {segment.Id}.";
            return segment with { SpokenText = words, Provenance = ScriptProvenance.ModelGenerated, ScriptRevision = segment.ScriptRevision + 1,
                SourceLinks = [new SourceLink(new TextRange(0, words.Length), segment.AnchorIds)] };
        }

        public Task<NarrationSegment> RefreshAsync(NarrationPlan plan, NarrationSegment segment, CancellationToken ct = default)
            => ResolveAsync(plan, segment, ct);
    }

    private static NarrationPlan PendingPlan(int segments)
    {
        var plan = PlanWith(segments);
        return plan with { Segments = plan.Segments.Select(s => s with { Provenance = ScriptProvenance.PendingInterpretation }).ToList() };
    }

    [Fact]
    public async Task InterpretAhead_AsksForSeveralPassagesAtOnce_NearestFirst()
    {
        var plan = PendingPlan(8);
        var resolver = new CountingResolver();
        await using var coordinator = new NarrationCoordinator(new FakeTtsProvider(), new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 1, LookaheadSeconds: 0, PreRollSeconds: 0, InterpretConcurrency: 3),
            resolver: resolver);
        await coordinator.LoadPlanAsync(plan);

        await WaitUntil(() => resolver.Started.Count >= 3, "three interpretations to be asked for");
        await Task.Delay(150);
        Assert.Equal(3, resolver.MostAtOnce);
        Assert.Equal(plan.Segments.Take(3).Select(s => s.Id).Order(), resolver.Started.Take(3).Order());

        resolver.Release.SetResult();
        await WaitUntil(() => coordinator.Plan!.Segments.All(s => s.Provenance == ScriptProvenance.ModelGenerated), "every passage to be interpreted");
        Assert.Equal(plan.SegmentCount, resolver.Started.Count);   // each asked for once
        Assert.Equal(3, resolver.MostAtOnce);
    }

    [Fact]
    public async Task InterpretAhead_AsksForOnePassageAtATime_ByDefault()
    {
        var plan = PendingPlan(5);
        var resolver = new CountingResolver();
        await using var coordinator = new NarrationCoordinator(new FakeTtsProvider(), new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 1, LookaheadSeconds: 0, PreRollSeconds: 0),
            resolver: resolver);
        await coordinator.LoadPlanAsync(plan);

        await WaitUntil(() => !resolver.Started.IsEmpty, "an interpretation to be asked for");
        await Task.Delay(150);
        Assert.Equal(1, resolver.MostAtOnce);
        resolver.Release.SetResult();
        await WaitUntil(() => coordinator.Plan!.Segments.All(s => s.Provenance == ScriptProvenance.ModelGenerated), "every passage to be interpreted");
        Assert.Equal(1, resolver.MostAtOnce);
    }

    // ---- maths does not hold back the passages after it -----------------------------------

    /// <summary>
    /// Passage 2 waits for its maths. The lookahead waited with it, and passages 3 onwards were not
    /// synthesised until the model answered: with a model about as slow as the reading, the reader
    /// waited at every maths passage and at the prose after it.
    /// </summary>
    [Fact]
    public async Task PassagesAfterOneAwaitingItsMaths_AreSynthesisedMeanwhile()
    {
        var plan = PlanWith(8);
        plan = plan with { Segments = plan.Segments.Select((s, i) => i == 2 ? s with { Provenance = ScriptProvenance.PendingInterpretation } : s).ToList() };
        var resolver = new CountingResolver();
        var tts = new HeldTts();
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 6, LookaheadSeconds: 0, PreRollSeconds: 0),
            resolver: resolver);
        await coordinator.LoadPlanAsync(plan);

        await WaitUntil(() => tts.RequestsFor(plan.Segments[5].SpokenText) == 1, "the passages after the maths to be synthesised");
        Assert.Equal(1, tts.RequestsFor(plan.Segments[3].SpokenText));
        Assert.Equal(1, tts.RequestsFor(plan.Segments[4].SpokenText));
        Assert.Equal(PlaybackState.Idle, coordinator.Snapshot.State);
        Assert.Equal(ScriptProvenance.PendingInterpretation, coordinator.Plan!.Segments[2].Provenance);
    }

    /// <summary>
    /// The passage passed over is synthesised as soon as its maths is interpreted, before playback
    /// reaches it, and once.
    /// </summary>
    [Fact]
    public async Task APassagePassedOverForItsMaths_IsSynthesisedWhenItsAnswerArrives()
    {
        var plan = PlanWith(6);
        plan = plan with { Segments = plan.Segments.Select((s, i) => i == 2 ? s with { Provenance = ScriptProvenance.PendingInterpretation } : s).ToList() };
        var resolver = new CountingResolver();
        var tts = new HeldTts();
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 4, LookaheadSeconds: 0, PreRollSeconds: 0),
            resolver: resolver);
        var trace = new ConcurrentQueue<string>();
        coordinator.PreparationTrace += trace.Enqueue;
        await coordinator.LoadPlanAsync(plan);
        await WaitUntil(() => tts.RequestsFor(plan.Segments[3].SpokenText) == 1, "the passage after the maths to be synthesised");

        resolver.Release.SetResult();
        string interpreted = $"Interpreted passage {plan.Segments[2].Id}.";
        await WaitUntil(() => tts.RequestsFor(interpreted) == 1, "the interpreted passage to be synthesised");
        await Task.Delay(150);
        Assert.Equal(1, tts.RequestsFor(interpreted));
        Assert.Equal(0, tts.RequestsFor(plan.Segments[2].SpokenText));   // its fallback was never spoken
        Assert.Equal(PlaybackState.Idle, coordinator.Snapshot.State);
        // The diagnostics say what happened to it, in order.
        var third = trace.Where(l => l.StartsWith("passage 3:", StringComparison.Ordinal)).ToList();
        Assert.Contains(third, l => l.Contains("passes over it", StringComparison.Ordinal));
        int answered = third.FindIndex(l => l.Contains("interpreted in", StringComparison.Ordinal));
        int synthesised = third.FindIndex(l => l.Contains("synthesised", StringComparison.Ordinal));
        Assert.True(answered >= 0 && synthesised > answered, string.Join(" / ", third));
    }

    /// <summary>
    /// Passage 2's answer arrives while the lookahead is at work on passage 5. It was queued behind
    /// the whole of that pass (a minute of listening further on), so the reading reached it
    /// unprepared and stopped: after a click into maths the passage after it paused as well.
    /// </summary>
    [Fact]
    public async Task APassageAnsweredWhileTheLookaheadIsFurtherOn_IsTheNextSynthesised()
    {
        var plan = PlanWith(8);
        plan = plan with { Segments = plan.Segments.Select((s, i) => i == 1 ? s with { Provenance = ScriptProvenance.PendingInterpretation } : s).ToList() };
        var resolver = new CountingResolver();
        var tts = new HeldTts(honoursCancellation: true, plan.Segments[4].SpokenText);
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 8, LookaheadSeconds: 0, PreRollSeconds: 0),
            resolver: resolver);
        await coordinator.LoadPlanAsync(plan);
        await WaitUntil(() => tts.RequestsFor(plan.Segments[4].SpokenText) == 1, "the lookahead to reach the fifth passage");

        string interpreted = $"Interpreted passage {plan.Segments[1].Id}.";
        resolver.Release.SetResult();
        await WaitUntil(() => coordinator.Plan!.Segments[1].Provenance == ScriptProvenance.ModelGenerated, "the second passage to be interpreted");
        tts.Release.SetResult();
        await WaitUntil(() => tts.RequestsFor(plan.Segments[7].SpokenText) == 1 && tts.RequestsFor(interpreted) == 1, "every passage to be synthesised");

        var order = tts.Order.ToList();
        Assert.True(order.IndexOf(interpreted) < order.IndexOf(plan.Segments[5].SpokenText), string.Join(" / ", order));
        Assert.Equal(1, tts.RequestsFor(interpreted));
    }

    /// <summary>Times no passage's words until released (all of them, or the one script named).</summary>
    private sealed class HeldAligner(string? only = null) : IForcedAligner
    {
        public int Calls;
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Revision => "held/1";
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;
        public async Task<WordAlignment> AlignAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, string script, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Calls);
            if (only is null || script == only) await Release.Task.WaitAsync(ct);
            return await new SpreadAligner().AlignAsync(pcm, format, script, ct);
        }
    }

    /// <summary>
    /// The passage after the one being read is due when that one ends. The lookahead timed the
    /// words of the passage being read first, which for a short passage (a heading clicked on) took
    /// longer than the passage, and the reading stopped at the paragraph after it.
    /// </summary>
    [Fact]
    public async Task TheNextPassage_IsNotKeptWaitingForTheWordTimingOfTheOneBeingRead()
    {
        var plan = PlanWith(4);
        var tts = new HeldTts();
        var aligner = new HeldAligner();
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 2, LookaheadSeconds: 0), aligner: aligner);
        await coordinator.LoadPlanAsync(plan);
        await Task.Delay(100);   // the aligner's start-up is over: the wait for a timing applies

        await coordinator.GoToSegmentAsync(plan.Segments[1].Id);
        await WaitUntil(() => tts.RequestsFor(plan.Segments[2].SpokenText) == 1, "the passage after the one being read to be synthesised");
        Assert.False(aligner.Release.Task.IsCompleted);
        // The bound still holds further on: the passage after that waits for a timing.
        await Task.Delay(150);
        Assert.Equal(0, tts.RequestsFor(plan.Segments[3].SpokenText));
        aligner.Release.SetResult();
    }

    /// <summary>
    /// The lookahead waits for a passage's word timing before the next synthesis. An answer for a
    /// nearer passage ends that wait: the passage is due sooner than anything after this one.
    /// </summary>
    [Fact]
    public async Task AnAnswerForANearerPassage_EndsTheWaitForAWordTimingFurtherOn()
    {
        var plan = PlanWith(6);
        plan = plan with { Segments = plan.Segments.Select((s, i) => i == 1 ? s with { Provenance = ScriptProvenance.PendingInterpretation } : s).ToList() };
        var resolver = new CountingResolver();
        // The first passage is held until the aligner's start-up is over: the lookahead waits for a
        // timing only once it is.
        var tts = new HeldTts(honoursCancellation: true, plan.Segments[0].SpokenText);
        var aligner = new HeldAligner(plan.Segments[2].SpokenText);
        await using var coordinator = new NarrationCoordinator(tts, new FakeAudioTransport(),
            options: new NarrationCoordinatorOptions(LookaheadSegments: 6, LookaheadSeconds: 0, PreRollSeconds: 0),
            resolver: resolver, aligner: aligner);
        await coordinator.LoadPlanAsync(plan);
        await Task.Delay(200);
        tts.Release.SetResult();
        await WaitUntil(() => tts.RequestsFor(plan.Segments[2].SpokenText) == 1, "the third passage to be synthesised");
        await Task.Delay(150);
        Assert.Equal(0, tts.RequestsFor(plan.Segments[3].SpokenText));   // waiting for the third passage's timing

        string interpreted = $"Interpreted passage {plan.Segments[1].Id}.";
        resolver.Release.SetResult();
        await WaitUntil(() => tts.RequestsFor(interpreted) == 1, "the interpreted passage to be synthesised");
        Assert.False(aligner.Release.Task.IsCompleted);
        aligner.Release.SetResult();
    }

    // ---- what the frame loop publishes ----------------------------------------------------

    private sealed class ManualClock : IMonotonicClock
    {
        public double NowSeconds { get; set; } = 100;
    }

    private const int ClipFrames = FakeTtsProvider.DefaultSampleRate * 4;   // four seconds

    /// <summary>An aligner that gives every word of the script a time, spread over the clip.</summary>
    private sealed class SpreadAligner : IForcedAligner
    {
        public int Calls;
        public string Revision => "spread/1";
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task WarmUpAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<WordAlignment> AlignAsync(ReadOnlyMemory<byte> pcm, AudioFormat format, string script, CancellationToken ct = default)
        {
            var words = SpokenWord.Tokenize(script);
            long step = pcm.Length / format.BytesPerFrame / words.Count;
            var aligned = words.Select((w, i) => new AlignedWord(w.Range, i * step, (i + 1) * step - 1)).ToArray();
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new WordAlignment(aligned, []));
        }
    }

    /// <summary>
    /// The window calls Tick every frame and the position moves every frame, so every frame was a
    /// snapshot through the whole view model (60 to 144 a second). The position alone is now
    /// published five times a second; a new word is published in the frame it begins.
    /// </summary>
    [Fact]
    public async Task Tick_PublishesThePositionAFewTimesASecond_AndANewWordAtOnce()
    {
        var clock = new ManualClock();
        var transport = new FakeAudioTransport();
        var tts = new FakeTtsProvider(new FakeTtsOptions(FixedFrameCount: ClipFrames));
        var aligner = new SpreadAligner();
        await using var coordinator = new NarrationCoordinator(tts, transport, clock: clock,
            options: new NarrationCoordinatorOptions(LookaheadSegments: 1, LookaheadSeconds: 0), aligner: aligner);
        var plan = PlanWith(2);
        await coordinator.LoadPlanAsync(plan);
        await coordinator.PlayAsync();
        Assert.Equal(PlaybackState.Playing, transport.State);
        // The word timing arrives after the passage can be played; then let the lookahead settle.
        for (int i = 0; i < 300 && aligner.Calls == 0; i++) await Task.Delay(10);
        await Task.Delay(200);

        var published = new List<PlaybackSnapshot>();
        var cues = new List<ActiveCue>();
        coordinator.SnapshotChanged += s => { lock (published) published.Add(s); };
        coordinator.ActiveCueChanged += c => { lock (cues) cues.Add(c); };

        const int frames = 120;   // one second at 120 Hz
        for (int f = 1; f <= frames; f++)
        {
            clock.NowSeconds += 1.0 / frames;
            transport.PositionSeconds = 3.0 * f / frames;   // three of the clip's four seconds
            int cuesBefore, publishedBefore;
            lock (cues) cuesBefore = cues.Count;
            lock (published) publishedBefore = published.Count;
            coordinator.Tick();
            lock (cues)
            lock (published)
            {
                if (cues.Count > cuesBefore)
                {
                    // A new word: published in this frame, with that word.
                    Assert.True(published.Count > publishedBefore, $"Frame {f}: the new word was not published.");
                    Assert.Equal(cues[^1].Cue?.StartSample, published[^1].ActiveCue?.StartSample);
                }
            }
        }

        int words;
        lock (cues) words = cues.Count;
        Assert.True(words >= 3, $"Only {words} words were reached.");
        int count;
        lock (published) count = published.Count;
        // Five position updates in the second, plus one for each new word, at most.
        Assert.InRange(count, 5, 5 + words + 1);
        // The position shown is never more than a fifth of a second (of the clock) behind: here the
        // position moves three times as fast as the clock.
        lock (published) Assert.InRange(published[^1].PositionSeconds, 3.0 - 3 * NarrationCoordinator.PositionPublishSeconds - 0.03, 3.0);
    }
}
