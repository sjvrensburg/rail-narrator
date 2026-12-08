// Reading-order survey through the application's own extraction adapter (layout model, resolver,
// Core's post-processing), as status.md items 70 and 80 report it.
//
//   rail-narrator-order-survey <heron|pp-doclayout-v3|pp-doclayout-v4> <model.onnx> <out.json> [--max-pages N] [--script-dir DIR] [--list Kind,Kind] <pdf or dir>...
//
// A block is "after-below" when it is read after the nearest content block directly below it in its
// column: x-overlapping, starting no more than 2 pt above its bottom. Header, Footer and PageNumber
// are not content. Headings and titles are counted apart from other blocks. This is the measure of
// RailReaderCore's tools/order-eval compare.py (issue #223), applied to what the application reads.
// CPU, OCR off: ordering does not depend on OCR, and the run is then deterministic.
//
// To compare two layout models by what would be read, it also counts the blocks by kind, the reading
// units by kind and the passages and characters of the script the planner makes (default options,
// maths left as its fallback), and times each document; --script-dir writes each document's script,
// a passage a line, for a diff between two runs.
using System.Text.Json;
using RailNarrator.Domain;
using RailNarrator.Pdf;
using RailReader.Core.Models;

if (args.Length < 4)
{
    Console.Error.WriteLine("usage: rail-narrator-order-survey <heron|pp-doclayout-v3|pp-doclayout-v4> <model.onnx> <out.json> [--max-pages N] [--script-dir DIR] <pdf or dir>...");
    return 2;
}
string analyzer = args[0], model = args[1], output = args[2];
int maxPages = 20;
string? scriptDir = null;
var listed = new HashSet<BlockKind>();
var listing = new List<object>();
var inputs = new List<string>();
for (int i = 3; i < args.Length; i++)
{
    if (args[i] == "--max-pages") { maxPages = int.Parse(args[++i]); continue; }
    if (args[i] == "--script-dir") { scriptDir = args[++i]; Directory.CreateDirectory(scriptDir); continue; }
    if (args[i] == "--list") { listed.UnionWith(args[++i].Split(',').Select(Enum.Parse<BlockKind>)); continue; }
    if (Directory.Exists(args[i])) inputs.AddRange(Directory.EnumerateFiles(args[i], "*.pdf").Order(StringComparer.Ordinal));
    else inputs.Add(args[i]);
}

var backend = ExtractionBackend.OnnxLayout(LayoutModelFiles.For(analyzer, model, model), null, LayoutAcceleration.Cpu);
var furniture = new HashSet<BlockKind> { BlockKind.Header, BlockKind.Footer, BlockKind.PageNumber };
int headingBad = 0, headingTotal = 0, otherBad = 0, otherTotal = 0, pagesSurveyed = 0;
var findings = new List<object>();
var documents = new List<object>();
var blockKinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
var unitKinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
int passages = 0, mathsPassages = 0;
long spokenCharacters = 0;
double seconds = 0;
var planner = new NarrationPlanner();

foreach (string pdf in inputs)
{
    try
    {
        using var source = new RailReaderExtractionSource();
        source.WithBackend(backend);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var snapshot = await source.ExtractAsync(new ExtractionRequest(pdf, null, Enumerable.Range(0, maxPages).ToList(),
            new ExtractionOptions(analyzer, OcrPolicy.Off, 1024, false, ExtractorVersions.Current), NarrationFilterSettings.Default));
        double docSeconds = clock.Elapsed.TotalSeconds;
        seconds += docSeconds;

        // What would be read: the units the builder makes of these blocks, and the planner's script.
        var units = new ReadingUnitBuilder(new ReadingUnitBuilderOptions(NarrationFilterSettings.Default)).Build(snapshot, out _);
        foreach (var unit in units) unitKinds[unit.Kind.ToString()] = unitKinds.GetValueOrDefault(unit.Kind.ToString()) + 1;
        var plan = await planner.BuildPlanAsync(snapshot, units, NarrationFilterSettings.Default);
        int docCharacters = plan.Segments.Sum(s => s.SpokenText.Length);
        passages += plan.SegmentCount;
        mathsPassages += plan.Segments.Count(s => s.Provenance == ScriptProvenance.PendingInterpretation);
        spokenCharacters += docCharacters;
        if (scriptDir is not null)
            File.WriteAllLines(Path.Combine(scriptDir, Path.GetFileNameWithoutExtension(pdf) + ".txt"),
                plan.Segments.Select(s => $"[{s.Kind}/{s.Provenance}] {s.SpokenText.ReplaceLineEndings(" ")}"));

        int docBad = 0;
        foreach (var page in snapshot.Pages)
        {
            pagesSurveyed++;
            foreach (var block in page.Blocks) blockKinds[block.Kind.ToString()] = blockKinds.GetValueOrDefault(block.Kind.ToString()) + 1;
            foreach (var block in page.Blocks.Where(b => listed.Contains(b.Kind)))
                listing.Add(new
                {
                    Pdf = Path.GetFileName(pdf), Page = page.PageIndex + 1, Kind = block.Kind.ToString(),
                    // Where on the page, as fractions of its width and height.
                    Left = Math.Round(block.BBox.Left / page.PageWidth, 3), Top = Math.Round(block.BBox.Top / page.PageHeight, 3),
                    Right = Math.Round(block.BBox.Right / page.PageWidth, 3), Bottom = Math.Round(block.BBox.Bottom / page.PageHeight, 3),
                    Lines = block.LineIndices.Count, block.UprightTurns,
                    // How its glyphs are turned, clockwise degrees: sideways text is 90 or 270.
                    GlyphAngles = block.LineIndices.Where(i => i >= 0 && i < page.Lines.Count).Select(i => page.Lines[i].Text)
                        .SelectMany(r => page.Chars.Where(c => c.Index >= r.Start && c.Index < r.End && !c.Rect.IsEmpty))
                        .GroupBy(c => (int)c.Angle).OrderBy(g => g.Key).ToDictionary(g => g.Key.ToString(), g => g.Count()),
                    Text = Snippet(page, block),
                });
            var content = page.Blocks.Where(b => !furniture.Contains(b.Kind) && !b.BBox.IsEmpty).ToList();
            foreach (var a in content)
            {
                ExtractedBlock? below = null;
                foreach (var b in content)
                {
                    if (ReferenceEquals(a, b) || !(a.BBox.Left < b.BBox.Right && b.BBox.Left < a.BBox.Right)) continue;
                    if (b.BBox.Top < a.BBox.Bottom - 2) continue;
                    if (below is null || b.BBox.Top < below.BBox.Top) below = b;
                }
                if (below is null) continue;
                bool heading = a.Kind is BlockKind.Heading or BlockKind.Title;
                bool bad = a.Order > below.Order;
                if (heading) { headingTotal++; if (bad) headingBad++; } else { otherTotal++; if (bad) otherBad++; }
                if (!bad) continue;
                docBad++;
                findings.Add(new
                {
                    Pdf = Path.GetFileName(pdf), Page = page.PageIndex + 1, Kind = a.Kind.ToString(), BelowKind = below.Kind.ToString(),
                    Text = Snippet(page, a), BelowText = Snippet(page, below),
                });
            }
        }
        documents.Add(new
        {
            Pdf = Path.GetFileName(pdf), Pages = snapshot.Pages.Count, AfterBelow = docBad,
            Units = units.Count, Passages = plan.SegmentCount, SpokenCharacters = docCharacters, Seconds = Math.Round(docSeconds, 2),
        });
        Console.Error.WriteLine($"{Path.GetFileName(pdf)}: {snapshot.Pages.Count} pages, {docBad} after-below, {plan.SegmentCount} passages, {docSeconds:F1} s");
    }
    catch (Exception ex)
    {
        documents.Add(new { Pdf = Path.GetFileName(pdf), Error = ex.Message });
        Console.Error.WriteLine($"{Path.GetFileName(pdf)}: failed: {ex.Message}");
    }
}

var summary = new
{
    Core = typeof(LayoutModelArchitecture).Assembly.GetName().Version?.ToString(),
    Analyzer = analyzer, Model = Path.GetFileName(model), MaxPages = maxPages, Documents = documents.Count, Pages = pagesSurveyed,
    HeadingsAfterBelow = headingBad, Headings = headingTotal, OthersAfterBelow = otherBad, Others = otherTotal,
    Passages = passages, MathsPassages = mathsPassages, SpokenCharacters = spokenCharacters,
    ExtractionSeconds = Math.Round(seconds, 1), Blocks = blockKinds, Units = unitKinds,
};
File.WriteAllText(output, JsonSerializer.Serialize(new { summary, documents, findings, listing }, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(JsonSerializer.Serialize(summary));
return 0;

static string Snippet(PageExtraction page, ExtractedBlock block)
{
    string text = string.Join(" ", block.LineIndices.Where(i => i >= 0 && i < page.Lines.Count)
        .Select(i => page.Lines[i].Text)
        .Where(r => r.Start >= 0 && r.End <= page.Text.Length)
        .Select(r => page.Text.Substring(r.Start, r.Length)));
    return text.Length > 80 ? text[..80] + "…" : text;
}
