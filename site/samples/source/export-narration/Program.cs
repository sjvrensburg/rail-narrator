// Run from this folder: dotnet run -c Release -- <name>.narration <out-base> <VoiceName>
// Exports a saved narration (.narration) as the website's sample: one WAV of every passage end to
// end, and the JSON the player reads (site/samples/README.md, step 3).
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using RailNarrator.Domain;
using RailNarrator.Infrastructure;

string narrationPath = args[0], outBase = args[1], voiceName = args[2];
string hash;
using (var zip = ZipFile.OpenRead(narrationPath))
using (var s = zip.GetEntry("manifest.json")!.Open())
{
    var m = JsonNode.Parse(s)!.AsObject();
    hash = m.First(kv => kv.Key.Equals("DocumentContentHash", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>();
}
using var saved = SavedNarration.TryOpen(narrationPath, hash, out string? problem) ?? throw new Exception(problem);
var plan = saved.Plan;
var map = new SourceMap(plan);
var known = map.KnownAnchorIds;

var pcm = new List<float>();
int rate = 0;
var passages = new JsonArray();
int interpreted = 0, byRule = 0, asPrinted = 0, unread = 0, wordTimed = 0;
string provider = "";
static JsonArray Rects(IReadOnlyDictionary<int, IReadOnlyList<PageRect>> byPage)
{
    var a = new JsonArray();
    foreach (var (page, rects) in byPage.OrderBy(kv => kv.Key))
        foreach (var r in rects)
            a.Add(new JsonArray(page, Math.Round(r.Left, 1), Math.Round(r.Top, 1), Math.Round(r.Width, 1), Math.Round(r.Height, 1)));
    return a;
}
// NarrationCoordinator.ShownTimings (private there), step for step: each cue bound to the links its
// words overlap; a word linked to a region (SourceLink.About) made a phrase cue, and consecutive
// phrase cues of one region joined.
static IReadOnlyList<TimedCue> Shown(NarrationSegment segment, IReadOnlyList<TimedCue> timings)
{
    var bound = timings.Select(c => c.SpokenRange is { } range
        ? c with
        {
            AnchorIds = segment.SourceLinks.Where(l => l.SpokenRange.Overlaps(range)).SelectMany(l => l.AnchorIds).Distinct().ToArray(),
            Granularity = segment.IsMaths ? CueGranularity.Equation
                : segment.SourceLinks.Any(l => l.About && l.SpokenRange.Overlaps(range)) ? CueGranularity.Phrase : c.Granularity,
        }
        : c).ToList();
    var joined = new List<TimedCue>(bound.Count);
    foreach (var cue in bound)
    {
        if (joined.Count > 0 && joined[^1] is { Granularity: CueGranularity.Phrase } last && cue.Granularity == CueGranularity.Phrase
            && last.AnchorIds.SequenceEqual(cue.AnchorIds) && last.SpokenRange is { } a && cue.SpokenRange is { } b)
            joined[^1] = last with { EndSample = Math.Max(last.EndSample, cue.EndSample), SpokenRange = TextRange.FromBounds(a.Start, Math.Max(a.End, b.End)) };
        else joined.Add(cue);
    }
    return joined;
}

foreach (var seg in plan.Segments)
{
    var clip = await saved.TryGetAsync(seg) ?? throw new Exception($"no clip for {seg.Id}");
    var asset = clip.Asset;
    provider = asset.ProviderId;
    if (rate == 0) rate = asset.Format.SampleRate;
    else if (rate != asset.Format.SampleRate) throw new Exception("mixed sample rates");
    var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(clip.Pcm.Span);
    if (samples.Length != asset.FrameCount) throw new Exception($"{seg.Id}: {samples.Length} samples, asset says {asset.FrameCount}");
    double start = pcm.Count / (double)rate;
    // As the coordinator's AttachTimings does: the cues shown (ShownTimings), validated against the
    // passage as spoken; only validated cues are drawn. A word a paraphrase keeps is a word cue; what
    // it says between such words is a phrase cue ("g": "p") lighting the region it explains.
    var check = TimedCueValidator.Validate(Shown(seg, asset.Timings), asset.FrameCount, seg.SpokenText, known, provenance: asset.TimingProvenance);
    var words = new JsonArray();
    if (check.IsUsable)
        foreach (var c in check.Accepted.Where(c => c.Granularity is CueGranularity.Word or CueGranularity.Phrase && c.SpokenRange is not null))
        {
            var w = new JsonObject
            {
                ["s"] = Math.Round(c.StartSample / (double)rate, 3), ["e"] = Math.Round(c.EndSample / (double)rate, 3),
                ["at"] = c.SpokenRange!.Value.Start, ["n"] = c.SpokenRange.Value.Length,
                ["rects"] = Rects(map.HighlightRectsByPage(c.AnchorIds)),
            };
            if (c.Granularity == CueGranularity.Phrase) w["g"] = "p";
            words.Add(w);
        }
    switch (seg.Provenance)
    {
        case ScriptProvenance.ModelGenerated: interpreted++; break;
        case ScriptProvenance.LocalRule: byRule++; break;
        case ScriptProvenance.FailureAnnouncement: unread++; break;
        default: if (seg.Kind is ReadingUnitKind.DisplayMath or ReadingUnitKind.InlineMath) asPrinted++; break;
    }
    if (words.Count > 0) wordTimed++;
    passages.Add(new JsonObject
    {
        ["start"] = Math.Round(start, 3), ["duration"] = Math.Round(asset.FrameCount / (double)rate, 3),
        ["kind"] = seg.Kind.ToString(), ["provenance"] = seg.Provenance.ToString(),
        ["timing"] = words.Count > 0 ? asset.TimingProvenance.ToString() : "ClipBoundary",
        ["text"] = seg.SpokenText,
        ["rects"] = Rects(map.HighlightRectsByPage(map.AnchorsForSegment(seg.Id))),
        ["words"] = words,
    });
    pcm.AddRange(samples.ToArray());
}
var doc = new JsonObject
{
    ["voice"] = voiceName, ["provider"] = provider, ["seconds"] = Math.Round(pcm.Count / (double)rate, 2),
    ["interpreted"] = interpreted, ["byRule"] = byRule, ["asPrinted"] = asPrinted, ["unread"] = unread, ["wordTimed"] = wordTimed,
    ["passages"] = passages,
};
File.WriteAllText(outBase + ".json", doc.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
// 32-bit float WAV.
using (var w = new BinaryWriter(File.Create(outBase + ".wav")))
{
    int bytes = pcm.Count * 4;
    w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)3); w.Write((short)1);
    w.Write(rate); w.Write(rate * 4); w.Write((short)4); w.Write((short)32); w.Write("data"u8); w.Write(bytes);
    foreach (float f in pcm) w.Write(f);
}
Console.WriteLine($"{outBase}: {passages.Count} passages, {pcm.Count / (double)rate:F2} s at {rate} Hz; interpreted {interpreted}, by rule {byRule}, unread {unread}, word-timed {wordTimed}");
// Passage list, for picking the equation clips.
for (int i = 0; i < plan.Segments.Count; i++)
    Console.WriteLine($"  {i,2} {passages[i]!["start"],8} {plan.Segments[i].Provenance,-20} {plan.Segments[i].SpokenText[..Math.Min(70, plan.Segments[i].SpokenText.Length)]}");
