using System.Text.Encodings.Web;
using System.Text.Json;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>PLAN.md Step B: writes up to 3 candidate items in one call from the checked testable points.</summary>
public sealed class QuestionGenerator(
    FoundryChat chat,
    ContentFiles content,
    IOptions<FoundryOptions> options)
{
    /// <summary>How many approved examples go into the prompt (PLAN.md: 2 or 3).</summary>
    private const int ExampleCount = 3;

    private static readonly JsonSerializerOptions PromptJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private sealed record Output(List<Item> Items);

    private sealed record Item(
        string PointId,
        string Stem,
        string Correct,
        List<Distractor> Distractors,
        string EvidenceSpan,
        string ExplanationForLearner,
        string ItemLevel,
        string QuestionType);

    public async Task<(List<QuestionCandidate> Candidates, UsageRecord Usage)> GenerateAsync(
        PassageDocument passage, IReadOnlyList<string>? pointIds, int count, CancellationToken ct)
    {
        var analysis = passage.Analysis ?? throw new InvalidOperationException("Run Step A (analysis) first.");
        var points = pointIds is { Count: > 0 }
            ? analysis.TestablePoints.Where(p => pointIds.Contains(p.Id)).ToList()
            : analysis.TestablePoints;
        if (points.Count == 0)
        {
            throw new InvalidOperationException("None of the given point ids are in the analysis.");
        }

        var language = content.Language(passage.Language);
        var maxLevel = analysis.MaxSupportableLevel;
        // Each item aims at its point's level, capped at what the passage supports.
        var targeted = points.Select(p => p with { SuggestedLevel = MinLevel(p.SuggestedLevel, maxLevel) }).ToList();
        var levelsUsed = targeted.Select(p => p.SuggestedLevel).ToHashSet();
        var distractorTypes = content.DistractorTypes().Types;

        var prompt = content.Prompt("generation", new Dictionary<string, string>
        {
            ["language_name"] = language.Name,
            ["language_notes"] = language.LanguageNotes,
            ["distractor_notes"] = language.DistractorNotes,
            ["target_modality"] = passage.TargetModality,
            ["modality_action"] = passage.TargetModality == "reading" ? "read the text" : "listen to the audio",
            ["passage_level"] = analysis.PassageLevel,
            ["max_item_level"] = maxLevel,
            ["testable_points"] = JsonSerializer.Serialize(
                targeted.Select(p => new { p.Id, p.Span, p.Meaning, p.Type, p.Explicitness, p.SuggestedLevel }), PromptJson),
            ["transcript"] = string.Join("\n\n", passage.Paragraphs.Select(p => p.Transcript)),
            ["translation"] = string.Join("\n\n", passage.Paragraphs.Select(p => p.Translation)),
            ["examples"] = Examples(language),
            ["distractor_types"] = string.Join("\n", distractorTypes.Select(t => $"- {t.Type}: {t.Description} (levels {t.SuitsLevels})")),
            ["level_guide"] = string.Join("\n", content.LevelGuide().Rows
                .Where(r => r.Levels.Any(levelsUsed.Contains))
                .Select(r => $"  - Level {string.Join(" / ", r.Levels)}: tests {r.Tests}. Typical questions: {r.QuestionTypes}.")),
            ["candidate_count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

        var (output, usage) = await chat.CompleteJsonAsync<Output>(
            "generation", Model, systemPrompt: null, prompt, "items", Schema(distractorTypes.Select(t => t.Type).ToArray()), ct);

        var batch = passage.Candidates.Select(c => c.Batch).DefaultIfEmpty(0).Max() + 1;
        var nextId = passage.Candidates.Count + 1;
        var pointIdSet = targeted.Select(p => p.Id).ToHashSet();
        var candidates = output.Items.Select(item =>
        {
            var candidate = new QuestionCandidate
            {
                Id = $"c{nextId++}",
                Batch = batch,
                PointId = item.PointId,
                Point = points.FirstOrDefault(p => p.Id == item.PointId),
                Stem = item.Stem.Trim(),
                Correct = item.Correct.Trim(),
                Distractors = item.Distractors.Select(d => d with { Text = d.Text.Trim() }).ToList(),
                EvidenceSpan = item.EvidenceSpan.Trim(),
                ExplanationForLearner = item.ExplanationForLearner.Trim(),
                ItemLevel = item.ItemLevel,
                QuestionType = item.QuestionType,
                Model = Model,
                Created = DateTimeOffset.UtcNow,
            };
            var problems = MalformedProblems(candidate, pointIdSet);
            if (problems.Count > 0)
            {
                candidate.Status = CandidateStatus.Failed;
                candidate.Issues.Add(new ItemIssue("MALFORMED", string.Join(" ", problems)));
            }
            return candidate;
        }).ToList();

        return (candidates, usage);
    }

    /// <summary>The "MALFORMED" hard failure, checked in code (PLAN.md issue code table).</summary>
    private static List<string> MalformedProblems(QuestionCandidate c, IReadOnlySet<string> pointIds)
    {
        var problems = new List<string>();
        if (!pointIds.Contains(c.PointId)) problems.Add($"It names an unknown point '{c.PointId}'.");
        if (string.IsNullOrWhiteSpace(c.Stem)) problems.Add("The stem is empty.");
        if (string.IsNullOrWhiteSpace(c.Correct)) problems.Add("The correct answer is empty.");
        if (c.Distractors.Count != 3) problems.Add($"It has {c.Distractors.Count} wrong answers instead of 3.");
        if (c.Distractors.Any(d => string.IsNullOrWhiteSpace(d.Text))) problems.Add("A wrong answer is empty.");

        var options = c.Distractors.Select(d => d.Text).Prepend(c.Correct).Select(o => o.Trim().ToLowerInvariant()).ToList();
        if (options.Distinct().Count() != options.Count) problems.Add("Two options are the same.");
        if (options.Any(o => o.Contains("all of the above") || o.Contains("none of the above")))
        {
            problems.Add("It uses \"all/none of the above\".");
        }
        return problems;
    }

    private string Examples(LanguageProfile language)
    {
        var examples = content.Examples(language).Take(ExampleCount).ToList();
        return examples.Count == 0
            ? "(none yet)"
            : JsonSerializer.Serialize(examples.Select(e => new { e.Context, e.Stem, e.Correct, e.Distractors }), PromptJson);
    }

    private static string MinLevel(string a, string b) =>
        Array.IndexOf(PassageAnalyzer.Levels, a) <= Array.IndexOf(PassageAnalyzer.Levels, b) ? a : b;

    private string Model => string.IsNullOrWhiteSpace(options.Value.GenerationModel)
        ? options.Value.TranslationModel
        : options.Value.GenerationModel;

    private static BinaryData Schema(string[] distractorTypes) => BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "items" },
        properties = new
        {
            items = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[]
                    {
                        "point_id", "stem", "correct", "distractors", "evidence_span",
                        "explanation_for_learner", "item_level", "question_type",
                    },
                    properties = new Dictionary<string, object>
                    {
                        ["point_id"] = new { type = "string" },
                        ["stem"] = new { type = "string" },
                        ["correct"] = new { type = "string" },
                        ["distractors"] = new
                        {
                            type = "array",
                            items = new
                            {
                                type = "object",
                                additionalProperties = false,
                                required = new[] { "text", "type" },
                                properties = new Dictionary<string, object>
                                {
                                    ["text"] = new { type = "string" },
                                    ["type"] = new { type = "string", @enum = distractorTypes },
                                },
                            },
                        },
                        ["evidence_span"] = new { type = "string" },
                        ["explanation_for_learner"] = new { type = "string" },
                        ["item_level"] = new { type = "string", @enum = PassageAnalyzer.Levels },
                        ["question_type"] = new { type = "string" },
                    },
                },
            },
        },
    });
}
