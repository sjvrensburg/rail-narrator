using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using RailNarrator.Domain;
using RailNarrator.Inference;

namespace RailNarrator.InterpretExport;

/// <summary>
/// Says of each answer whether the application would speak it: its own cleaning and its own
/// validator (<see cref="MathAnswerVerdict"/>), so a teacher's filter and a gate count what the
/// application counts.
/// </summary>
/// <remarks>
/// One JSON object a line in, one out in the same order, written as each is read, so a program
/// can keep it running and ask about one answer at a time. A verdict has <c>accepted</c> and
/// <c>speakable</c>: an answer refused for style alone is spoken when its repair is not accepted,
/// so a gate that copies the application's one repair turn keeps the first such answer.
/// </remarks>
internal static class CheckCommand
{
    private static readonly string[] AnswerFields = ["reply", "target", "answer", "spoken", "content"];
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var a = Arguments.Parse(args, ["--field", "--passages"], []);
        if (a.Positional.Count > 1) throw new UsageException("check reads one file, or standard input.");
        string? path = a.Positional.FirstOrDefault() is { } p && p != "-" ? p : null;
        if (path is not null && !File.Exists(path)) throw new UsageException($"'{path}' was not found.");
        string? field = a.Value("--field");

        // An answer's row need not repeat its passage: the text layer (and the formula model's
        // transcriptions, which the length allowed takes in) are then found by id.
        var textLayers = new Dictionary<string, (string TextLayer, string? Kind, string[] Formulas)>(StringComparer.Ordinal);
        foreach (string passages in a.Values("--passages"))
        {
            if (!File.Exists(passages)) throw new UsageException($"'{passages}' was not found.");
            foreach (string line in File.ReadLines(passages))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (JsonNode.Parse(line) is JsonObject row && Text(row, "id") is { } id && Text(row, "text_layer") is { } layer)
                    textLayers[id] = (layer, Text(row, "kind"), Formulas(row));
            }
        }

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var input = path is null ? new StreamReader(Console.OpenStandardInput(), utf8) : new StreamReader(path, utf8);
        await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };

        int answers = 0, accepted = 0, unusable = 0;
        var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
        while (await input.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var result = new JsonObject();
            string? problem = null;
            try
            {
                if (JsonNode.Parse(line) is not JsonObject row) problem = "The line is not a JSON object.";
                else
                {
                    string? id = Text(row, "id");
                    if (id is not null) result["id"] = id;
                    string? name = field ?? AnswerFields.FirstOrDefault(row.ContainsKey);
                    string? layer = Text(row, "text_layer");
                    string? kind = Text(row, "kind");
                    string[] formulas = Formulas(row);
                    if (layer is null && id is not null && textLayers.TryGetValue(id, out var found))
                        (layer, kind, formulas) = (found.TextLayer, kind ?? found.Kind, row.ContainsKey("formulas") ? formulas : found.Formulas);

                    if (name is null || !row.ContainsKey(name)) problem = $"The row has no answer: none of {string.Join(", ", field is null ? AnswerFields : [field])}.";
                    else if (layer is null) problem = "The row has no text_layer, and its id is in no --passages file: the limits depend on it.";
                    else
                    {
                        // Only the passage's text layer and formulas bear on the verdict; the rest of the request is not needed.
                        var request = new MathInterpretationRequest(
                            kind == nameof(MathPassageKind.DisplayEquation) ? MathPassageKind.DisplayEquation : MathPassageKind.SentenceWithMaths,
                            layer, [], "", "", "",
                            Formulas: [.. formulas.Select(latex => new RecognisedFormula(latex, "", [], false))]);
                        var verdict = MathAnswerVerdict.Of(Text(row, name), request);
                        result["accepted"] = verdict.Accepted;
                        result["speakable"] = verdict.Speakable;
                        result["spoken"] = verdict.Spoken;
                        result["problems"] = new JsonArray([.. verdict.Problems.Select(q => (JsonNode)q)]);
                        answers++;
                        if (verdict.Accepted) accepted++;
                        foreach (string reason in verdict.Problems.Select(Reason).Distinct())
                            reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
                    }
                }
            }
            catch (JsonException ex) { problem = $"The line is not JSON: {ex.Message}"; }
            if (problem is not null) { result["error"] = problem; unusable++; }
            await output.WriteLineAsync(result.ToJsonString(Compact)).ConfigureAwait(false);
        }

        // To a person reading a file's verdicts; a program asking line by line has them already.
        if (path is not null)
        {
            Console.Error.WriteLine($"{answers} answers: {accepted} the application would speak, {answers - accepted} it would refuse" +
                (unusable > 0 ? $"; {unusable} rows could not be checked" : ""));
            foreach (var (reason, count) in reasons.OrderByDescending(r => r.Value))
                Console.Error.WriteLine($"  {count,5}  {reason}");
        }
        return unusable > 0 ? 1 : 0;
    }

    private static string? Text(JsonObject row, string name) => row[name] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    /// <summary>The formula model's LaTeX, as an export record holds it (<c>formulas</c>, an array of strings).</summary>
    private static string[] Formulas(JsonObject row) =>
        row["formulas"] is JsonArray a ? [.. a.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>()] : [];

    /// <summary>A problem without its particulars ("It writes notation as symbols"), for counting.</summary>
    private static string Reason(string problem)
    {
        int end = problem.IndexOfAny([':', '(']);
        return (end < 0 ? problem : problem[..end]).Trim().TrimEnd('.');
    }
}
