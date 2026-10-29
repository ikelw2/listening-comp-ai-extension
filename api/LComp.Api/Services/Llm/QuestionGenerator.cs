using System.Text.Encodings.Web;
using System.Text.Json;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>
/// PLAN.md Step B: writes up to 3 candidate items in one call, all on one testable point, with
/// that point's track rules and prepared material (PLAN.md "Three-track redesign").
/// </summary>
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
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Output(List<Item> Items);

    private sealed record Item(
        string Stem,
        string Correct,
        List<Distractor> Distractors,
        string EvidenceSpan,
        string ExplanationForLearner,
        string ItemLevel,
        string QuestionType);

    public async Task<(List<QuestionCandidate> Candidates, UsageRecord Usage)> GenerateAsync(
        PassageDocument passage, TestablePoint point, int count, CancellationToken ct)
    {
        var analysis = passage.Analysis ?? throw new InvalidOperationException("Run Step A (analysis) first.");
        var language = content.Language(passage.Language);
        var maxLevel = analysis.MaxSupportableLevel;
        // The item aims at its point's level, capped at what the passage supports.
        var level = MinLevel(point.SuggestedLevel, maxLevel);
        var track = PointTracks.Of(point);
        // Opposites, negations and invented options are only allowed in items at ILR level 1;
        // above that the writer isn't even offered them.
        var allTypes = content.DistractorTypes().Types;
        var distractorTypes = level == "1" ? allTypes : allTypes.Where(t => t.Proximity != "far").ToList();
        var values = new Dictionary<string, string> { ["language_name"] = language.Name };

        var prompt = content.Prompt("generation", new Dictionary<string, string>
        {
            ["language_name"] = language.Name,
            ["language_notes"] = language.LanguageNotesFor(passage.TargetModality),
            ["distractor_notes"] = language.DistractorNotesText,
            ["target_modality"] = passage.TargetModality,
            ["modality_action"] = passage.TargetModality == "reading" ? "read the text" : "listen to the audio",
            ["passage_level"] = analysis.PassageLevel,
            ["max_item_level"] = maxLevel,
            ["point"] = JsonSerializer.Serialize(new
            {
                point.Id,
                Track = track,
                point.Type,
                Statement = point.Meaning,
                point.Span,
                point.Explicitness,
                SuggestedLevel = level,
                point.TranslationNote,
                point.Material,
            }, PromptJson),
            ["accepted"] = passage.Questions.Count == 0
                ? "(none yet)"
                : JsonSerializer.Serialize(passage.Questions.Select(q => new { q.Stem, q.Correct }), PromptJson),
            ["transcript"] = string.Join("\n\n", passage.Paragraphs.Select(p => p.Transcript)),
            ["translation"] = string.Join("\n\n", passage.Paragraphs.Select(p => p.Translation)),
            ["examples"] = Examples(language, track),
            ["distractor_types"] = string.Join("\n", distractorTypes.Select(t =>
                $"- {t.Type} ({t.Proximity ?? "close"}): {t.Description} (levels {t.SuitsLevels})")),
            ["level_guide"] = string.Join("\n", content.LevelGuide().Rows
                .Where(r => r.Levels.Contains(level))
                .Select(r => $"  - Level {string.Join(" / ", r.Levels)}: tests {r.Tests}. Typical questions: {r.QuestionTypes}.")),
            ["candidate_count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["track_rules"] = content.Prompt("track_" + track, values),
        });

        var (output, usage) = await chat.CompleteJsonAsync<Output>(
            "generation", Model, systemPrompt: null, prompt, "items", Schema(distractorTypes.Select(t => t.Type).ToArray()), ct);

        var far = allTypes.Where(t => t.Proximity == "far").Select(t => t.Type).ToHashSet();
        var batch = passage.Candidates.Select(c => c.Batch).DefaultIfEmpty(0).Max() + 1;
        var nextId = passage.Candidates.Count + 1;
        var candidates = output.Items.Select(item =>
        {
            var candidate = new QuestionCandidate
            {
                Id = $"c{nextId++}",
                Batch = batch,
                PointId = point.Id,
                Point = point,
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
            var problems = MalformedProblems(candidate);
            if (problems.Count > 0)
            {
                candidate.Status = CandidateStatus.Failed;
                candidate.Issues.Add(new ItemIssue("MALFORMED", string.Join(" ", problems)));
            }
            var farOnes = candidate.Distractors.Where(d => far.Contains(d.Type)).ToList();
            if (farOnes.Count >= 2)
            {
                candidate.Issues.Add(new ItemIssue("TOO_MANY_FAR",
                    $"{farOnes.Count} wrong answers are far from the key ({string.Join(", ", farOnes.Select(d => d.Type.Replace('_', ' ')))})."));
            }
            return candidate;
        }).ToList();

        return (candidates, usage);
    }

    /// <summary>The "MALFORMED" hard failure, checked in code (PLAN.md issue code table).</summary>
    private static List<string> MalformedProblems(QuestionCandidate c)
    {
        var problems = new List<string>();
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

    /// <summary>Approved examples for the track first (best first), then others to fill up.</summary>
    private string Examples(LanguageProfile language, string track)
    {
        var all = content.Examples(language);
        var examples = all.Where(e => e.Track == track).Concat(all.Where(e => e.Track != track)).Take(ExampleCount).ToList();
        return examples.Count == 0
            ? "(none yet)"
            : JsonSerializer.Serialize(examples.Select(e => new { e.Track, e.Context, e.Stem, e.Correct, e.Distractors, e.Why }), PromptJson);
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
                        "stem", "correct", "distractors", "evidence_span",
                        "explanation_for_learner", "item_level", "question_type",
                    },
                    properties = new Dictionary<string, object>
                    {
                        ["stem"] = new { type = "string" },
                        ["correct"] = new { type = "string" },
                        ["distractors"] = new
                        {
                            type = "array",
                            items = new
                            {
                                type = "object",
                                additionalProperties = false,
                                required = new[] { "text", "type", "close_because", "wrong_because" },
                                properties = new Dictionary<string, object>
                                {
                                    ["text"] = new { type = "string" },
                                    ["type"] = new { type = "string", @enum = distractorTypes },
                                    ["close_because"] = new { type = "string" },
                                    ["wrong_because"] = new { type = "string" },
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
