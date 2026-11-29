using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RailNarrator.Domain;
using RailNarrator.Inference;
using RailNarrator.Infrastructure;
using RailNarrator.Pdf;
using RailReader.Core.Models;

namespace RailNarrator.InterpretExport;

/// <summary>A PDF to export and where its records go, with what a corpus manifest says about it.</summary>
internal sealed record SourceDocument(string PdfPath, string OutDir, string Name, string? SourceId, string? Split, string? License);

/// <summary>What one document's export holds, for the line printed about it and for its manifest.</summary>
internal sealed class Coverage
{
    public int Pages, Passages, DisplayEquations, LeadIns, Sentences, WithFormula, FormulaDisagreements,
        WithWarnings, WithoutImage, Duplicates, NotPrepared, PagesWithPassages, TextLayerCharsMedian, TextLayerCharsMax;

    private static readonly (string Name, Func<Coverage, int> Get, Action<Coverage, int> Set)[] Fields =
    [
        ("pages", c => c.Pages, (c, v) => c.Pages = v),
        ("passages", c => c.Passages, (c, v) => c.Passages = v),
        ("display_equations", c => c.DisplayEquations, (c, v) => c.DisplayEquations = v),
        ("lead_ins", c => c.LeadIns, (c, v) => c.LeadIns = v),
        ("sentences", c => c.Sentences, (c, v) => c.Sentences = v),
        ("with_formula", c => c.WithFormula, (c, v) => c.WithFormula = v),
        ("formula_disagreements", c => c.FormulaDisagreements, (c, v) => c.FormulaDisagreements = v),
        ("with_warnings", c => c.WithWarnings, (c, v) => c.WithWarnings = v),
        ("without_image", c => c.WithoutImage, (c, v) => c.WithoutImage = v),
        ("duplicates", c => c.Duplicates, (c, v) => c.Duplicates = v),
        ("not_prepared", c => c.NotPrepared, (c, v) => c.NotPrepared = v),
        ("pages_with_passages", c => c.PagesWithPassages, (c, v) => c.PagesWithPassages = v),
        ("text_layer_chars_median", c => c.TextLayerCharsMedian, (c, v) => c.TextLayerCharsMedian = v),
        ("text_layer_chars_max", c => c.TextLayerCharsMax, (c, v) => c.TextLayerCharsMax = v),
    ];

    public JsonObject ToJson()
    {
        var json = new JsonObject();
        foreach (var (name, get, _) in Fields) json[name] = get(this);
        return json;
    }

    public static Coverage FromJson(JsonNode? json)
    {
        var coverage = new Coverage();
        if (json is JsonObject o)
            foreach (var (name, _, set) in Fields)
                if (o[name] is JsonValue v && v.TryGetValue(out int n)) set(coverage, n);
        return coverage;
    }

    /// <summary>Adds another document's counts; the longest text layer is the longer of the two, and a median is not kept.</summary>
    public void Add(Coverage other)
    {
        foreach (var (name, get, set) in Fields)
            set(this, name switch
            {
                "text_layer_chars_median" => 0,
                "text_layer_chars_max" => Math.Max(get(this), get(other)),
                _ => get(this) + get(other),
            });
    }

    public string Describe() =>
        FormattableString.Invariant($"{Passages} passages ({DisplayEquations} equations, {LeadIns} lead-ins, {Sentences} sentences) on {PagesWithPassages} of {Pages} pages; ") +
        FormattableString.Invariant($"{WithFormula} with a formula, {FormulaDisagreements} disagreeing with the text layer; {WithWarnings} with warnings, {WithoutImage} without an image; ") +
        FormattableString.Invariant($"longest text layer {TextLayerCharsMax} characters") +
        (Duplicates + NotPrepared > 0 ? FormattableString.Invariant($"; left out: {Duplicates} repeated, {NotPrepared} with no request") : "");
}

/// <summary>
/// Writes, for each maths passage of each document, the request the application would send to its
/// interpreter, without sending anything.
/// </summary>
internal static class ExportCommand
{
    /// <summary>The layout of a record and of manifest.json. Bump it when a field changes meaning.</summary>
    public const int Format = 2;

    private static readonly string[] ValueOptions =
        ["--out", "--corpus", "--pdf-dir", "--split", "--layout", "--layout-model", "--formula-model", "--formula-config", "--evidence", "--pages", "--language"];
    private static readonly string[] Flags = ["--no-formula-model", "--force"];

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Indented = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var a = Arguments.Parse(args, ValueOptions, Flags);
        string outRoot = Path.GetFullPath(a.Value("--out") ?? throw new UsageException("--out DIR is needed."));
        // The first form of this tool took the layout model as its second argument.
        string? positionalModel = a.Positional.FirstOrDefault(p => p.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase));
        var documents = Documents(a, outRoot, out bool single);

        string language = a.Value("--language") ?? "en-GB";   // the application's (ServiceRegistry.PlannerOptionsFor); part of an answer's cache key
        string? pageRange = a.Value("--pages");
        var (firstPage, lastPage) = Pages(pageRange);
        var evidence = (a.Value("--evidence") ?? "both") switch
        {
            "image" => MathEvidence.Image,
            "formula" or "latex" => MathEvidence.Formula,
            "both" => MathEvidence.Both,
            var other => throw new UsageException($"--evidence is image, formula or both, not {other}."),
        };

        string? layoutPath = a.Value("--layout-model") ?? positionalModel;
        if (layoutPath is not null && !File.Exists(layoutPath)) throw new UsageException($"The layout model '{layoutPath}' was not found.");
        if (a.Value("--layout") is "none") throw new UsageException("A layout model is needed: its block roles decide what is an equation.");
        var layout = LayoutModelResolver.Resolve(a.Value("--layout"), layoutPath)
            ?? throw new UsageException($"No layout model was found in '{XdgPaths.Models}' or '{XdgPaths.RailReader2Models}'. Install one from the application (Models and endpoints) or pass --layout-model PATH.");

        using var formulas = FormulaModel(a, ref evidence, out string? formulaFile);
        var options = new NarrationPlannerOptions(Language: language, MathMode: MathMode.Interpret, InterpretMaths: true);

        using var source = new RailReaderExtractionSource();
        var architecture = layout.Id == LayoutModelResolver.Heron ? LayoutModelArchitecture.Heron : LayoutModelArchitecture.PPDocLayoutV3;
        source.WithBackend(ExtractionBackend.OnnxLayout(new LayoutModelFiles(architecture, layout.Id, layout.GpuModelPath, layout.CpuModelPath), null, LayoutAcceleration.Cpu));
        // The interpreter is never asked: the resolver only builds each passage's request.
        var resolver = new MathInterpretationResolver(new NeverAsked(), source, null, options, formulas: formulas, evidence: evidence);

        var layoutFile = new FileInfo(layout.CpuModelPath);
        var run = new Run(source, resolver, options, layout.Id, layoutFile, formulas, formulaFile, evidence, pageRange, firstPage, lastPage, a.Flag("--force"));
        Console.Error.WriteLine($"layout {layout.Id} ({layoutFile.Name}); " +
            (formulaFile is null ? "no formula model" : $"formula model {formulaFile}") +
            $"; evidence {EvidenceName(evidence)}; {documents.Count} document{(documents.Count == 1 ? "" : "s")}");

        var total = new Coverage();
        int exported = 0, skipped = 0, failed = 0;
        var log = new List<JsonObject>();
        for (int i = 0; i < documents.Count; i++)
        {
            var document = documents[i];
            var clock = Stopwatch.StartNew();
            string status;
            string? error = null;
            Coverage? coverage = null;
            try
            {
                (status, coverage) = await run.ExportAsync(document, ct).ConfigureAwait(false);
                if (status == "exported") exported++; else skipped++;
                total.Add(coverage);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Console.Error.WriteLine($"stopped at {document.Name}; it has no manifest.json and will be exported again.");
                return 130;
            }
            catch (Exception ex)
            {
                // One PDF that cannot be read must not cost the rest of a corpus.
                (status, error) = ("failed", $"{ex.GetType().Name}: {ex.Message}");
                failed++;
            }
            string prefix = documents.Count == 1 ? "" : $"[{i + 1}/{documents.Count}] ";
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{prefix}{document.Name}: {status}{(status == "exported" ? $" in {clock.Elapsed.TotalSeconds:F1}s" : "")}: {error ?? coverage!.Describe()}"));
            var entry = new JsonObject
            {
                ["name"] = document.Name,
                ["directory"] = single ? "." : Path.GetRelativePath(outRoot, document.OutDir),
                ["document"] = Path.GetFileName(document.PdfPath),
                ["status"] = status,
            };
            if (document.SourceId is not null) entry["source_id"] = document.SourceId;
            if (document.Split is not null) entry["split"] = document.Split;
            if (error is not null) entry["error"] = error;
            if (coverage is not null) entry["summary"] = coverage.ToJson();
            log.Add(entry);
        }

        if (!single)
        {
            // A run over part of a corpus (--split, some directories) keeps what earlier runs listed.
            Directory.CreateDirectory(outRoot);
            string listPath = Path.Combine(outRoot, "exports.jsonl");
            var named = log.Select(e => (string)e["name"]!).ToHashSet(StringComparer.Ordinal);
            var kept = new List<string>();
            if (File.Exists(listPath))
                foreach (string line in File.ReadLines(listPath))
                {
                    try
                    {
                        if (JsonNode.Parse(line) is JsonObject e && e["name"] is JsonValue v && v.TryGetValue(out string? name) && !named.Contains(name)) kept.Add(line);
                    }
                    catch (JsonException) { }
                }
            await File.WriteAllLinesAsync(listPath, kept.Concat(log.Select(e => e.ToJsonString(Compact))), ct).ConfigureAwait(false);
            Console.WriteLine($"{documents.Count} documents: {exported} exported, {skipped} already exported, {failed} failed. In all: {total.Describe()}");
            Console.WriteLine($"one line per document in {Path.Combine(outRoot, "exports.jsonl")}");
        }
        return failed > 0 ? 1 : 0;
    }

    /// <summary>The documents named on the command line: a PDF, the PDFs of a directory, or the rows of a corpus manifest.</summary>
    private static List<SourceDocument> Documents(Arguments a, string outRoot, out bool single)
    {
        var inputs = a.Positional.Where(p => !p.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase)).ToList();
        string? corpus = a.Value("--corpus");
        string? split = a.Value("--split");
        if (corpus is null && (a.Value("--pdf-dir") is not null || split is not null))
            throw new UsageException("--pdf-dir and --split go with --corpus.");

        // One PDF goes into --out itself, as it always did; several each get a directory under it.
        single = corpus is null && inputs.Count == 1 && !Directory.Exists(inputs[0]);
        if (single)
            return [new SourceDocument(Path.GetFullPath(inputs[0]), outRoot, Path.GetFileNameWithoutExtension(inputs[0]), null, null, null)];

        var documents = new List<SourceDocument>();
        void Add(string pdf, string name, string? id, string? rowSplit, string? license)
        {
            string safe = string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
            documents.Add(new SourceDocument(Path.GetFullPath(pdf), Path.Combine(outRoot, safe), safe, id, rowSplit, license));
        }

        foreach (string input in inputs)
        {
            if (Directory.Exists(input))
                foreach (string pdf in Directory.EnumerateFiles(input, "*.pdf").Order(StringComparer.Ordinal))
                    Add(pdf, Path.GetFileNameWithoutExtension(pdf), null, null, null);
            else Add(input, Path.GetFileNameWithoutExtension(input), null, null, null);
        }
        if (corpus is not null)
        {
            if (!File.Exists(corpus)) throw new UsageException($"The corpus manifest '{corpus}' was not found.");
            string pdfDir = a.Value("--pdf-dir") ?? Path.GetDirectoryName(Path.GetFullPath(corpus))!;
            int line = 0;
            foreach (string text in File.ReadLines(corpus))
            {
                line++;
                if (string.IsNullOrWhiteSpace(text)) continue;
                JsonNode? row;
                try { row = JsonNode.Parse(text); }
                catch (JsonException ex) { throw new UsageException($"{corpus}, line {line}: not JSON ({ex.Message})."); }
                string? Field(string name) => row?[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
                string id = Field("id") ?? throw new UsageException($"{corpus}, line {line}: a row needs an \"id\".");
                if (split is not null && Field("split") != split) continue;
                // An arXiv id of the old form has a slash ("math/0501001"); the corpus's files have "_" there.
                string file = Field("file") ?? id.Replace('/', '_') + ".pdf";
                Add(Path.Combine(pdfDir, file), id, id, Field("split"), Field("license"));
            }
        }

        if (documents.Count == 0)
            throw new UsageException(split is not null && corpus is not null
                ? $"No row of '{corpus}' has the split \"{split}\"."
                : "No document to export: give a PDF, a directory of PDFs or --corpus FILE.");
        if (documents.GroupBy(d => d.OutDir).FirstOrDefault(g => g.Count() > 1) is { } clash)
            throw new UsageException($"Two documents would be written to '{clash.Key}': {string.Join(", ", clash.Select(d => d.PdfPath))}.");
        return documents;
    }

    private static (int First, int Last) Pages(string? range)
    {
        if (range is null) return (0, int.MaxValue);
        var parts = range.Split('-');
        if (parts.Length is 1 or 2 && parts.All(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            int first = int.Parse(parts[0], CultureInfo.InvariantCulture), last = int.Parse(parts[^1], CultureInfo.InvariantCulture);
            if (first <= last) return (first, last);
        }
        throw new UsageException($"--pages is a zero-based range such as 2-8, not {range}.");
    }

    /// <summary>
    /// The formula model, when the evidence asked for includes its transcription and it is there:
    /// the one named, else the installed one. Without it the evidence is the image, as in the application.
    /// </summary>
    private static PpFormulaNetRecogniser? FormulaModel(Arguments a, ref MathEvidence evidence, out string? file)
    {
        file = null;
        if (evidence == MathEvidence.Image) return null;
        string? named = a.Value("--formula-model");
        if (a.Flag("--no-formula-model"))
        {
            if (named is not null || evidence == MathEvidence.Formula) throw new UsageException("--no-formula-model goes with neither --formula-model nor --evidence formula.");
            evidence = MathEvidence.Image;
            return null;
        }
        var files = named is null
            ? new FormulaModelFiles(Path.Combine(XdgPaths.Models, ModelManifest.FormulaModel.FileName), Path.Combine(XdgPaths.Models, ModelManifest.FormulaModelConfig.FileName))
            : new FormulaModelFiles(named, a.Value("--formula-config")
                ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(named))!, Path.GetFileNameWithoutExtension(named) + "_inference.yml"));
        if (files.Exist)
        {
            file = Path.GetFileName(files.ModelPath);
            return new PpFormulaNetRecogniser(files);
        }
        if (named is not null || evidence == MathEvidence.Formula)
            throw new UsageException($"The formula model was not found: '{files.ModelPath}' with '{files.ConfigPath}'.");
        Console.Error.WriteLine($"The formula model is not installed in '{XdgPaths.Models}': each passage is exported with its page image only (--no-formula-model says so without this note).");
        evidence = MathEvidence.Image;
        return null;
    }

    private static string EvidenceName(MathEvidence evidence) => evidence switch
    {
        MathEvidence.Image => "image",
        MathEvidence.Formula => "formula",
        _ => "both",
    };

    /// <summary>The models and options of one run, and the export of one document with them.</summary>
    private sealed class Run(
        RailReaderExtractionSource source, MathInterpretationResolver resolver, NarrationPlannerOptions options,
        string layoutId, FileInfo layoutFile, PpFormulaNetRecogniser? formulas, string? formulaFile, MathEvidence evidence,
        string? pageRange, int firstPage, int lastPage, bool force)
    {
        /// <summary>The extractor and the RailReaderCore packages it runs, as the application's extraction cache names them.</summary>
        private static readonly string Assemblies = string.Join(";",
            new[] { typeof(RailReaderExtractionSource).Assembly.GetName() }
                .Concat(typeof(RailReaderExtractionSource).Assembly.GetReferencedAssemblies().Where(n => n.Name?.StartsWith("RailReader", StringComparison.Ordinal) == true))
                .Select(n => $"{n.Name}/{n.Version}")
                .Order(StringComparer.Ordinal));

        public async Task<(string Status, Coverage Coverage)> ExportAsync(SourceDocument document, CancellationToken ct)
        {
            if (!File.Exists(document.PdfPath)) throw new FileNotFoundException($"'{document.PdfPath}' was not found.");
            string sha = CacheKey.Sha256HexOfFile(document.PdfPath);
            // Everything that decides what is written: the same of all of it means the same records.
            string fingerprint = CacheKey.Sha256Hex(string.Join("␟",
                Format.ToString(CultureInfo.InvariantCulture), sha, document.SourceId, document.Split, document.License,
                EvidenceName(evidence), options.Language, pageRange,
                layoutId, layoutFile.Name, layoutFile.Length.ToString(CultureInfo.InvariantCulture), formulas?.Revision,
                MathInterpretationPrompt.Version, RecognisedFormula.EvidenceVersion, ExtractorVersions.Current, NarrationVersions.ProsePipeline, Assemblies));

            string manifestPath = Path.Combine(document.OutDir, "manifest.json");
            string passagesPath = Path.Combine(document.OutDir, "passages.jsonl");
            string imageDir = Path.Combine(document.OutDir, "img");
            if (!force && File.Exists(passagesPath) && ReadManifest(manifestPath) is { } earlier
                && earlier["fingerprint"] is JsonValue f && f.TryGetValue(out string? was) && was == fingerprint)
                return ("already exported", Coverage.FromJson(earlier["summary"]));

            // The manifest is written last, so a directory without one is an export that did not finish.
            // Only an earlier export's own files are removed: its images are named by ids that may have changed.
            bool earlierExport = File.Exists(manifestPath) || File.Exists(passagesPath);
            if (File.Exists(manifestPath)) File.Delete(manifestPath);
            if (earlierExport && Directory.Exists(imageDir))
                foreach (string png in Directory.EnumerateFiles(imageDir, "*.png")) File.Delete(png);
            Directory.CreateDirectory(imageDir);

            source.AttachDocument(document.PdfPath);
            var snapshot = await source.ExtractAsync(new ExtractionRequest(document.PdfPath, null, null,
                new ExtractionOptions(layoutId, OcrPolicy.Off, 1024, false, ExtractorVersions.Current), NarrationFilterSettings.Default), null, ct).ConfigureAwait(false);
            var units = new ReadingUnitBuilder().Build(snapshot);
            var plan = await new NarrationPlanner(options: options).BuildPlanAsync(snapshot, units, NarrationFilterSettings.Default, ct: ct).ConfigureAwait(false);
            var pageOf = plan.Units.ToDictionary(u => u.Id, u => u.PageIndex);

            var coverage = new Coverage { Pages = snapshot.PageCount };
            var lengths = new List<int>();
            var pagesWithPassages = new HashSet<int>();
            var seen = new HashSet<string>();
            await using (var writer = new StreamWriter(passagesPath, append: false))
            {
                foreach (var segment in plan.Segments.Where(s => s.Provenance == ScriptProvenance.PendingInterpretation))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!pageOf.TryGetValue(segment.ReadingUnitIds[0], out int pageIndex) || pageIndex < firstPage || pageIndex > lastPage) continue;
                    if (await resolver.PrepareAsync(plan, segment, ct).ConfigureAwait(false) is not { } prepared) { coverage.NotPrepared++; continue; }
                    var request = prepared.Request;

                    // The request alone, whoever answers it: the same passage keeps its id from one export to the next.
                    string requestHash = MathInterpretationResolver.RequestKey("", request);
                    if (!seen.Add(requestHash)) { coverage.Duplicates++; continue; }
                    string id = string.Create(CultureInfo.InvariantCulture, $"{sha[..10]}-p{pageIndex + 1:D3}-{requestHash[..10]}");

                    var images = new JsonArray();
                    var sizes = new JsonArray();
                    for (int i = 0; i < request.Images.Count; i++)
                    {
                        string name = $"img/{id}-{i}.png";
                        await File.WriteAllBytesAsync(Path.Combine(document.OutDir, name), request.Images[i], ct).ConfigureAwait(false);
                        images.Add(name);
                        var (width, height) = PngSize(request.Images[i].Span);
                        sizes.Add(new JsonArray(width, height));
                    }

                    var notes = request.Formulas.SelectMany(f => f.Notes).Distinct().ToList();
                    var warnings = prepared.Warnings.Where(w => !notes.Contains(w)).Distinct().ToList();
                    bool leadIn = request.Kind == MathPassageKind.SentenceWithMaths && request.HasDisplayEquation;
                    bool disagrees = request.Formulas.Any(f => f.Disagrees);

                    var record = new JsonObject
                    {
                        ["id"] = id,
                        ["request_hash"] = requestHash,
                        ["document"] = Path.GetFileName(document.PdfPath),
                        ["document_sha256"] = sha,
                    };
                    if (document.SourceId is not null) record["source_id"] = document.SourceId;
                    if (document.Split is not null) record["split"] = document.Split;
                    if (document.License is not null) record["license"] = document.License;
                    record["page"] = pageIndex + 1;
                    record["kind"] = request.Kind.ToString();
                    record["has_display_equation"] = request.HasDisplayEquation;
                    record["leads_into_equation"] = leadIn;
                    record["language"] = request.Language;
                    record["evidence"] = EvidenceName(evidence);
                    record["prompt_version"] = MathInterpretationPrompt.Version;
                    record["text_layer"] = request.TextLayer;
                    record["context_before"] = request.ContextBefore;
                    record["context_after"] = request.ContextAfter;
                    record["formulas"] = new JsonArray([.. request.Formulas.Select(f => (JsonNode)f.Latex)]);
                    record["formula_notes"] = new JsonArray([.. notes.Select(n => (JsonNode)n)]);
                    record["formula_disagrees"] = disagrees;
                    record["images"] = images;
                    record["image_sizes"] = sizes;
                    // The user turn exactly as the application writes it; the system text is in manifest.json.
                    record["user_text"] = MathInterpretationPrompt.User(request, withImages: request.Images.Count > 0);
                    record["warnings"] = new JsonArray([.. warnings.Select(w => (JsonNode)w)]);
                    await writer.WriteLineAsync(record.ToJsonString(Compact)).ConfigureAwait(false);

                    coverage.Passages++;
                    if (request.Kind == MathPassageKind.DisplayEquation) coverage.DisplayEquations++;
                    else if (leadIn) coverage.LeadIns++;
                    else coverage.Sentences++;
                    if (request.Formulas.Count > 0) coverage.WithFormula++;
                    if (disagrees) coverage.FormulaDisagreements++;
                    if (warnings.Count > 0) coverage.WithWarnings++;
                    if (request.Images.Count == 0) coverage.WithoutImage++;
                    lengths.Add(request.TextLayer.Length);
                    pagesWithPassages.Add(pageIndex);
                }
            }
            lengths.Sort();
            coverage.PagesWithPassages = pagesWithPassages.Count;
            coverage.TextLayerCharsMedian = lengths.Count == 0 ? 0 : lengths[lengths.Count / 2];
            coverage.TextLayerCharsMax = lengths.Count == 0 ? 0 : lengths[^1];

            var about = new JsonObject
            {
                ["file"] = Path.GetFileName(document.PdfPath),
                ["sha256"] = sha,
                ["pages"] = snapshot.PageCount,
            };
            if (document.SourceId is not null) about["source_id"] = document.SourceId;
            if (document.Split is not null) about["split"] = document.Split;
            if (document.License is not null) about["license"] = document.License;
            var manifest = new JsonObject
            {
                ["format"] = Format,
                ["tool"] = "rail-narrator-interpret-export",
                ["exported_at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["fingerprint"] = fingerprint,
                ["document"] = about,
                ["options"] = new JsonObject { ["evidence"] = EvidenceName(evidence), ["language"] = options.Language, ["pages"] = pageRange },
                ["layout"] = new JsonObject { ["id"] = layoutId, ["file"] = layoutFile.Name, ["bytes"] = layoutFile.Length },
                ["formula_model"] = formulas is null ? null : new JsonObject { ["file"] = formulaFile, ["revision"] = formulas.Revision },
                ["versions"] = new JsonObject
                {
                    ["prompt"] = MathInterpretationPrompt.Version,
                    ["formula_evidence"] = RecognisedFormula.EvidenceVersion,
                    ["extractor"] = ExtractorVersions.Current,
                    ["prose_pipeline"] = NarrationVersions.ProsePipeline,
                    ["assemblies"] = Assemblies,
                },
                ["system"] = MathInterpretationPrompt.System,
                ["summary"] = coverage.ToJson(),
            };
            string temporary = manifestPath + ".tmp";
            await File.WriteAllTextAsync(temporary, manifest.ToJsonString(Indented) + "\n", ct).ConfigureAwait(false);
            File.Move(temporary, manifestPath, overwrite: true);
            return ("exported", coverage);
        }

        private static JsonNode? ReadManifest(string path)
        {
            if (!File.Exists(path)) return null;
            try { return JsonNode.Parse(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is JsonException or IOException) { return null; }
        }

        /// <summary>A PNG's width and height, from its header.</summary>
        private static (int Width, int Height) PngSize(ReadOnlySpan<byte> png)
            => png.Length >= 24 ? (BinaryPrimitives.ReadInt32BigEndian(png[16..]), BinaryPrimitives.ReadInt32BigEndian(png[20..])) : (0, 0);
    }

    /// <summary>Stands where the language model would: the export builds requests and sends none.</summary>
    private sealed class NeverAsked : IMathInterpreter
    {
        public string Revision => "export-only";
        public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<MathInterpretationResult> InterpretAsync(MathInterpretationRequest request, CancellationToken ct = default)
            => throw new InvalidOperationException("The export sends no request.");
    }
}
