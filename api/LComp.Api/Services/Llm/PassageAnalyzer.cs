using System.Text.RegularExpressions;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>PLAN.md Step A: rates the passage and lists its testable points, once per passage.</summary>
public sealed partial class PassageAnalyzer(
    FoundryChat chat,
    ContentFiles content,
    IOptions<FoundryOptions> options,
    ILogger<PassageAnalyzer> logger)
{
    public const string SchemaVersion = "1.0";

    /// <summary>ILR levels in order; also the enum the model must use.</summary>
    public static readonly string[] Levels = ["1", "1+", "2", "2+", "3", "3+", "4"];

    private static readonly string[] PointTypes =
        ["stated_fact", "main_idea", "inference", "attitude_tone", "idiom", "cultural_reference", "speaker_purpose"];

    private static readonly string[] Explicitness = ["stated", "implied", "idiomatic"];

    // schema_A without schema_version and language, which the code fills in.
    // Strict mode needs every property listed as required; nullable is ["string","null"].
    private static readonly BinaryData Schema = BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[]
        {
            "passage_level", "passage_level_reason", "max_supportable_level",
            "recommended_question_count", "summary_en", "testable_points",
        },
        properties = new Dictionary<string, object>
        {
            ["passage_level"] = new { type = "string", @enum = Levels },
            ["passage_level_reason"] = new { type = "string" },
            ["max_supportable_level"] = new { type = "string", @enum = Levels },
            ["recommended_question_count"] = new { type = "integer" },
            ["summary_en"] = new { type = "string" },
            ["testable_points"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "id", "span", "meaning", "type", "explicitness", "suggested_level", "translation_note" },
                    properties = new Dictionary<string, object>
                    {
                        ["id"] = new { type = "string" },
                        ["span"] = new { type = "string" },
                        ["meaning"] = new { type = "string" },
                        ["type"] = new { type = "string", @enum = PointTypes },
                        ["explicitness"] = new { type = "string", @enum = Explicitness },
                        ["suggested_level"] = new { type = "string", @enum = Levels },
                        ["translation_note"] = new { type = new[] { "string", "null" } },
                    },
                },
            },
        },
    });

    private sealed record Output(
        string PassageLevel,
        string PassageLevelReason,
        string MaxSupportableLevel,
        int RecommendedQuestionCount,
        string SummaryEn,
        List<TestablePoint> TestablePoints);

    public async Task<(PassageAnalysis Analysis, UsageRecord Usage)> AnalyzeAsync(
        PassageDocument passage, string targetModality, CancellationToken ct)
    {
        if (passage.Paragraphs.Count == 0)
        {
            throw new InvalidOperationException("The passage has no text to analyze.");
        }

        var language = content.Language(passage.Language);
        var transcript = string.Join("\n\n", passage.Paragraphs.Select(p => p.Transcript));
        var prompt = content.Prompt("analysis", new Dictionary<string, string>
        {
            ["language_name"] = language.Name,
            ["language_notes"] = language.LanguageNotes,
            ["target_modality"] = targetModality,
            ["transcript"] = transcript,
            ["translation"] = string.Join("\n\n", passage.Paragraphs.Select(p => p.Translation)),
        });

        var (output, usage) = await chat.CompleteJsonAsync<Output>(
            "analysis", Model, systemPrompt: null, prompt, "schema_A", Schema, ct);

        // The schema fixes the shape; the code enforces what a schema can't.
        var points = output.TestablePoints
            .Select((p, i) => (Point: p, Index: i))
            .OrderBy(x => Array.IndexOf(Levels, x.Point.SuggestedLevel))
            .ThenBy(x => x.Index)
            .Select((x, i) => x.Point with
            {
                Id = $"tp{i + 1}",
                TranslationNote = string.IsNullOrWhiteSpace(x.Point.TranslationNote) ? null : x.Point.TranslationNote,
            })
            .ToList();

        var normalizedTranscript = Normalize(transcript);
        var unmatched = points.Where(p => !normalizedTranscript.Contains(Normalize(p.Span))).Select(p => p.Id).ToList();
        if (unmatched.Count > 0)
        {
            logger.LogWarning(
                "Passage {PassageId}: spans not found verbatim in the transcript: {PointIds}",
                passage.PassageId, string.Join(", ", unmatched));
        }

        var analysis = new PassageAnalysis(
            SchemaVersion,
            passage.Language,
            output.PassageLevel,
            output.PassageLevelReason,
            output.MaxSupportableLevel,
            Math.Clamp(output.RecommendedQuestionCount, 1, 3),
            output.SummaryEn,
            points);
        return (analysis, usage);
    }

    private string Model => string.IsNullOrWhiteSpace(options.Value.AnalysisModel)
        ? options.Value.TranslationModel
        : options.Value.AnalysisModel;

    private static string Normalize(string s) => Whitespace().Replace(s, " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
