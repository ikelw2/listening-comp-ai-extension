using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>
/// PLAN.md Step C. C1 answers the items without the passage; C2 answers them with the transcript
/// (no translation) and critiques them with the registry codes. Neither sees the answer key; the
/// code compares their answers with it. C2 is one call per batch; C1 is one call per item by
/// default (see FoundryOptions.BlindCheckSeparately).
/// </summary>
public sealed class ItemValidator(
    FoundryChat chat,
    ContentFiles content,
    IOptions<FoundryOptions> options,
    ILogger<ItemValidator> logger)
{
    private static readonly string[] Letters = ["A", "B", "C", "D"];

    private static readonly JsonSerializerOptions PromptJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private sealed record BlindOutput(List<BlindResult> Results);
    private sealed record BlindResult(string ItemId, string Answer, double Confidence);
    private sealed record CritiqueOutput(List<CritiqueResult> Results);
    private sealed record CritiqueResult(string ItemId, string Answer, double Confidence, List<string> Defensible, List<ItemIssue> Issues);

    /// <summary>
    /// Validates the candidates in place: fills Validation, adds issues, and sets Status to ready
    /// or failed. An item a validator skipped stays pending, to be tried again.
    /// </summary>
    public async Task<List<UsageRecord>> ValidateAsync(PassageDocument passage, List<QuestionCandidate> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0) return [];

        var registry = content.IssueCodes().Codes.Where(c => c.Active).ToList();
        var critiqueCodes = registry.Where(c => c.Source == "validator").ToList();
        var language = content.Language(passage.Language);

        // Shuffle each item's options once, so the key isn't always in the same place.
        var shuffled = candidates.ToDictionary(c => c.Id, c =>
        {
            var opts = c.Distractors.Select(d => d.Text).Prepend(c.Correct).ToArray();
            Random.Shared.Shuffle(opts);
            return opts.ToList();
        });
        var items = candidates.Select(c => new
        {
            ItemId = c.Id,
            c.Stem,
            Options = Letters.Zip(shuffled[c.Id]).ToDictionary(x => x.First, x => x.Second),
        }).ToList();

        // C1: no passage. One call per item unless configured otherwise, so items can't hint at each other.
        var groups = options.Value.BlindCheckSeparately ? items.Select(i => new[] { i }.AsEnumerable()) : [items];
        var blindRuns = await Task.WhenAll(groups.Select(group => chat.CompleteJsonAsync<BlindOutput>(
            "validation_c1", BlindModel, systemPrompt: null,
            content.Prompt("blind_check", new Dictionary<string, string> { ["items"] = JsonSerializer.Serialize(group, PromptJson) }),
            "blind_check", BlindSchema, ct)));
        var blind = new BlindOutput(blindRuns.SelectMany(r => r.Result.Results).ToList());

        // C2: transcript only, plus the target level for LEVEL_BELOW_TARGET.
        var critiquePrompt = content.Prompt("critique", new Dictionary<string, string>
        {
            ["language_name"] = language.Name,
            ["modality_action"] = passage.TargetModality == "reading" ? "read the text" : "listen to the audio",
            ["transcript"] = string.Join("\n\n", passage.Paragraphs.Select(p => p.Transcript)),
            ["items"] = JsonSerializer.Serialize(
                candidates.Zip(items).Select(x => new { x.Second.ItemId, TargetLevel = x.First.ItemLevel, x.Second.Stem, x.Second.Options }),
                PromptJson),
            ["issue_codes"] = string.Join("\n", critiqueCodes.Select(c => $"- {c.Code}: {c.DescriptionForAi}")),
        });
        var (critique, critiqueUsage) = await chat.CompleteJsonAsync<CritiqueOutput>(
            "validation_c2", ValidationModel, systemPrompt: null, critiquePrompt, "critique",
            CritiqueSchema(critiqueCodes.Select(c => c.Code).ToArray()), ct);

        var threshold = options.Value.BlindFailConfidence;
        foreach (var c in candidates)
        {
            var b = blind.Results.FirstOrDefault(r => r.ItemId == c.Id);
            var p = critique.Results.FirstOrDefault(r => r.ItemId == c.Id);
            if (b is null || p is null)
            {
                logger.LogWarning("Validator skipped candidate {CandidateId}; it stays pending.", c.Id);
                continue;
            }

            var opts = shuffled[c.Id];
            var key = Letters[opts.IndexOf(c.Correct)];
            var defensible = p.Defensible.Distinct().Order().ToList();
            c.Validation = new CandidateValidation(opts, key, b.Answer, b.Confidence, p.Answer, p.Confidence, defensible);

            var issues = new List<ItemIssue>();
            if (b.Answer == key && b.Confidence >= threshold)
            {
                issues.Add(new ItemIssue("ANSWERABLE_WITHOUT_PASSAGE",
                    $"Without the passage, the validator still chose the right answer ({Percent(b.Confidence)} sure)."));
            }
            if (p.Answer != key)
            {
                issues.Add(new ItemIssue("UNSUPPORTED_ANSWER",
                    $"With the passage, the validator chose \"{Option(opts, p.Answer)}\" instead of the key."));
            }
            if (defensible.Count > 1)
            {
                issues.Add(new ItemIssue("MULTIPLE_CORRECT",
                    $"The validator found these defensible: {string.Join("; ", defensible.Select(l => $"\"{Option(opts, l)}\""))}."));
            }
            issues.AddRange(p.Issues.Where(i => critiqueCodes.Any(code => code.Code == i.Code)));

            // One entry per code; keep MALFORMED or anything else already there.
            foreach (var issue in issues.DistinctBy(i => i.Code))
            {
                if (c.Issues.All(i => i.Code != issue.Code)) c.Issues.Add(issue);
            }
            var types = QuestionTypes(passage, c);
            c.Status = c.Issues.Any(i => registry.FirstOrDefault(r => r.Code == i.Code)?.IsHardFor(types, c.ItemLevel) ?? false)
                ? CandidateStatus.Failed
                : CandidateStatus.Ready;
        }

        return [.. blindRuns.Select(r => r.Usage), critiqueUsage];
    }

    /// <summary>The item's own question type and its testable point's type, e.g. "idiom".</summary>
    public static IReadOnlyList<string> QuestionTypes(PassageDocument passage, QuestionCandidate c)
    {
        var pointType = (c.Point ?? passage.Analysis?.TestablePoints.FirstOrDefault(p => p.Id == c.PointId))?.Type;
        return pointType is null ? [c.QuestionType] : [c.QuestionType, pointType];
    }

    private static string Option(List<string> opts, string letter)
    {
        var i = Array.IndexOf(Letters, letter);
        return i >= 0 && i < opts.Count ? opts[i] : letter;
    }

    private static string Percent(double confidence) => confidence.ToString("P0", CultureInfo.InvariantCulture);

    private string BlindModel => Pick(options.Value.BlindCheckModel);
    private string ValidationModel => Pick(options.Value.ValidationModel);
    private string Pick(string model) => string.IsNullOrWhiteSpace(model) ? options.Value.TranslationModel : model;

    private static readonly BinaryData BlindSchema = BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "results" },
        properties = new
        {
            results = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "item_id", "answer", "confidence" },
                    properties = new Dictionary<string, object>
                    {
                        ["item_id"] = new { type = "string" },
                        ["answer"] = new { type = "string", @enum = Letters },
                        ["confidence"] = new { type = "number" },
                    },
                },
            },
        },
    });

    private static BinaryData CritiqueSchema(string[] codes) => BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "results" },
        properties = new
        {
            results = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "item_id", "answer", "confidence", "defensible", "issues" },
                    properties = new Dictionary<string, object>
                    {
                        ["item_id"] = new { type = "string" },
                        ["answer"] = new { type = "string", @enum = Letters },
                        ["confidence"] = new { type = "number" },
                        ["defensible"] = new { type = "array", items = new { type = "string", @enum = Letters } },
                        ["issues"] = new
                        {
                            type = "array",
                            items = new
                            {
                                type = "object",
                                additionalProperties = false,
                                required = new[] { "code", "note" },
                                properties = new Dictionary<string, object>
                                {
                                    ["code"] = new { type = "string", @enum = codes },
                                    ["note"] = new { type = "string" },
                                },
                            },
                        },
                    },
                },
            },
        },
    });
}
