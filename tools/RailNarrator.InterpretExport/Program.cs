using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RailNarrator.Domain;
using RailNarrator.Inference;
using RailNarrator.InterpretExport;

// Training and evaluation data for a model that takes the place of the application's maths
// interpreter, made with the application's own code and with no model call:
//
//   export   for each maths passage of each document, the request the application would send:
//            page crops, text layer, context, formula transcriptions and the user turn as written
//   check    whether the application would speak an answer (its cleaning, its validator)
//   prompt   the system text and its version
//
// rail-narrator-interpret-export export <pdf> --out DIR
// rail-narrator-interpret-export export <dir-of-pdfs>... --out ROOT
// rail-narrator-interpret-export export --corpus corpus.jsonl [--pdf-dir DIR] [--split NAME] --out ROOT
//   --corpus FILE          JSON lines: "id", and optionally "file" (default <id>.pdf), "split", "license", copied to every record
//   --layout NAME          pp-doclayout-v4 | heron | pp-doclayout-v3 (default: the installed one, PP-DocLayoutV4 first, as the application chooses)
//   --layout-model PATH    a layout model elsewhere than the application's models directory
//   --formula-model PATH   PP-FormulaNet_plus-M .onnx elsewhere (default: the installed one); --formula-config PATH for its inference.yml
//   --no-formula-model     page images only, as for a reader without the formula model
//   --evidence WHAT        image | formula | both (default both, the application's default): what the request carries for a display equation
//   --pages A-B            zero-based page range (default all)
//   --language TAG         narration language (default en-GB, the application's)
//   --force                export again what is already exported
//
// One PDF is written into DIR: passages.jsonl, img/<id>-<n>.png and manifest.json (versions, models,
// the system text, a summary). Several are written each into a directory under ROOT, with
// ROOT/exports.jsonl listing them; a document whose manifest.json matches is skipped, and one that
// fails is reported and the rest go on (exit status 1).
//
// rail-narrator-interpret-export check [FILE|-] [--field NAME] [--passages passages.jsonl]...
//   JSON lines in (an answer in --field, else reply, target, answer, spoken or content; the passage's
//   "text_layer" and "formulas" in the row or found by "id" in a --passages file), one verdict a line
//   out: {"id", "accepted", "speakable", "spoken", "problems"}. "speakable": refused for style alone,
//   so spoken when its repair is not accepted.

const string Usage = """
    usage: rail-narrator-interpret-export export <pdf|dir>... --out DIR [--corpus FILE [--pdf-dir DIR] [--split NAME]]
               [--layout pp-doclayout-v4|heron|pp-doclayout-v3] [--layout-model PATH] [--formula-model PATH [--formula-config PATH]] [--no-formula-model]
               [--evidence image|formula|both] [--pages A-B] [--language TAG] [--force]
           rail-narrator-interpret-export check [FILE|-] [--field NAME] [--passages passages.jsonl]...
           rail-narrator-interpret-export prompt
    """;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
try
{
    switch (args.FirstOrDefault())
    {
        case null or "--help" or "-h":
            Console.Error.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        case "export":
            return await ExportCommand.RunAsync(args[1..], stop.Token);
        case "check":
            return await CheckCommand.RunAsync(args[1..], stop.Token);
        case "prompt":
            Console.WriteLine(new JsonObject
            {
                ["version"] = MathInterpretationPrompt.Version,
                ["formula_evidence_version"] = RecognisedFormula.EvidenceVersion,
                ["system"] = MathInterpretationPrompt.System,
            }.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true }));
            return 0;
        default:
            // The first form of this tool had no command: <pdf> <layout.onnx> --out DIR.
            return await ExportCommand.RunAsync(args, stop.Token);
    }
}
catch (UsageException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine(Usage);
    return 2;
}
