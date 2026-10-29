using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>
/// PLAN.md Step A, in three tracks: A1 big picture and A3 specific (the original Step A prompt)
/// run first, side by side; then A2 sequence (which sees A1's points) and A3b specific material
/// (which sees A3's points and A1's side details). Each track may find nothing.
/// </summary>
public sealed partial class PassageAnalyzer(
    FoundryChat chat,
    ContentFiles content,
    IOptions<FoundryOptions> options,
    ILogger<PassageAnalyzer> logger)
{
    public const string SchemaVersion = "2.0";

    /// <summary>ILR levels in order; also the enum the model must use.</summary>
    public static readonly string[] Levels = ["1", "1+", "2", "2+", "3", "3+", "4"];

    private static readonly string[] PointTypes =
        ["stated_fact", "main_idea", "inference", "attitude_tone", "idiom", "cultural_reference", "speaker_purpose"];

    private static readonly string[] Explicitness = ["stated", "implied", "idiomatic"];

    private static readonly string[] GeneralKinds = ["main_point", "purpose", "attitude", "function", "implication", "agreement"];
    private static readonly string[] SequenceKinds = ["order", "cause", "effect", "chain", "condition"];
    private static readonly string[] AskAt = ["words", "paraphrase", "act", "purpose"];

    private static readonly JsonSerializerOptions PromptJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    // A3 is the original Step A: schema_A without schema_version and language, which the code fills in.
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

    private static readonly object NearMissesSchema = new
    {
        type = "array",
        items = new
        {
            type = "object",
            additionalProperties = false,
            required = new[] { "text", "close_because", "wrong_because" },
            properties = new Dictionary<string, object>
            {
                ["text"] = new { type = "string" },
                ["close_because"] = new { type = "string" },
                ["wrong_because"] = new { type = "string" },
            },
        },
    };

    private static readonly object StringList = new { type = "array", items = new { type = "string" } };

    private static readonly BinaryData GeneralSchema = BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "points", "central_details", "side_details" },
        properties = new Dictionary<string, object>
        {
            ["points"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "kind", "statement", "evidence", "suggested_level", "explicitness", "near_misses" },
                    properties = new Dictionary<string, object>
                    {
                        ["kind"] = new { type = "string", @enum = GeneralKinds },
                        ["statement"] = new { type = "string" },
                        ["evidence"] = StringList,
                        ["suggested_level"] = new { type = "string", @enum = Levels },
                        ["explicitness"] = new { type = "string", @enum = new[] { "stated", "implied" } },
                        ["near_misses"] = NearMissesSchema,
                    },
                },
            },
            ["central_details"] = StringList,
            ["side_details"] = StringList,
        },
    });

    private static readonly BinaryData SequenceSchema = BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "points" },
        properties = new Dictionary<string, object>
        {
            ["points"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "kind", "events", "statement", "suggested_level", "explicitness", "near_misses" },
                    properties = new Dictionary<string, object>
                    {
                        ["kind"] = new { type = "string", @enum = SequenceKinds },
                        ["events"] = new
                        {
                            type = "array",
                            items = new
                            {
                                type = "object",
                                additionalProperties = false,
                                required = new[] { "event", "span", "marker" },
                                properties = new Dictionary<string, object>
                                {
                                    ["event"] = new { type = "string" },
                                    ["span"] = new { type = "string" },
                                    ["marker"] = new { type = new[] { "string", "null" } },
                                },
                            },
                        },
                        ["statement"] = new { type = "string" },
                        ["suggested_level"] = new { type = "string", @enum = Levels },
                        ["explicitness"] = new { type = "string", @enum = new[] { "stated", "implied" } },
                        ["near_misses"] = NearMissesSchema,
                    },
                },
            },
        },
    });

    private static readonly BinaryData MaterialSchema = BinaryData.FromObjectAsJson(new
    {
        type = "object",
        additionalProperties = false,
        required = new[] { "materials", "notable_words" },
        properties = new Dictionary<string, object>
        {
            ["materials"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "point_id", "ladder", "near_misses" },
                    properties = new Dictionary<string, object>
                    {
                        ["point_id"] = new { type = "string" },
                        ["ladder"] = new
                        {
                            type = "object",
                            additionalProperties = false,
                            required = new[] { "words", "paraphrase", "act", "purpose", "ask_at" },
                            properties = new Dictionary<string, object>
                            {
                                ["words"] = new { type = new[] { "string", "null" } },
                                ["paraphrase"] = new { type = new[] { "string", "null" } },
                                ["act"] = new { type = new[] { "string", "null" } },
                                ["purpose"] = new { type = new[] { "string", "null" } },
                                ["ask_at"] = new { type = "string", @enum = AskAt },
                            },
                        },
                        ["near_misses"] = NearMissesSchema,
                    },
                },
            },
            ["notable_words"] = new
            {
                type = "array",
                items = new
                {
                    type = "object",
                    additionalProperties = false,
                    required = new[] { "span", "meaning_in_context", "suggested_level", "near_miss_meanings" },
                    properties = new Dictionary<string, object>
                    {
                        ["span"] = new { type = "string" },
                        ["meaning_in_context"] = new { type = "string" },
                        ["suggested_level"] = new { type = "string", @enum = Levels },
                        ["near_miss_meanings"] = NearMissesSchema,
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

    private sealed record GeneralPoint(string Kind, string Statement, List<string> Evidence, string SuggestedLevel, string Explicitness, List<NearMiss> NearMisses);
    private sealed record GeneralOutput(List<GeneralPoint> Points, List<string> CentralDetails, List<string> SideDetails);
    private sealed record SequencePoint(string Kind, List<SequenceEvent> Events, string Statement, string SuggestedLevel, string Explicitness, List<NearMiss> NearMisses);
    private sealed record SequenceOutput(List<SequencePoint> Points);
    private sealed record Material(string PointId, AbstractionLadder Ladder, List<NearMiss> NearMisses);
    private sealed record NotableWord(string Span, string MeaningInContext, string SuggestedLevel, List<NearMiss> NearMissMeanings);
    private sealed record MaterialOutput(List<Material> Materials, List<NotableWord> NotableWords);

    public async Task<(PassageAnalysis Analysis, List<UsageRecord> Usage)> AnalyzeAsync(
        PassageDocument passage, string targetModality, CancellationToken ct)
    {
        if (passage.Paragraphs.Count == 0)
        {
            throw new InvalidOperationException("The passage has no text to analyze.");
        }

        var language = content.Language(passage.Language);
        var transcript = string.Join("\n\n", passage.Paragraphs.Select(p => p.Transcript));
        var translation = string.Join("\n\n", passage.Paragraphs.Select(p => p.Translation));
        Dictionary<string, string> Values(params (string Key, string Value)[] extra)
        {
            var values = new Dictionary<string, string>
            {
                ["language_name"] = language.Name,
                ["language_notes"] = language.LanguageNotesFor(targetModality),
                ["distractor_notes"] = language.DistractorNotesText,
                ["target_modality"] = targetModality,
                ["transcript"] = transcript,
                ["translation"] = translation,
            };
            foreach (var (key, value) in extra) values[key] = value;
            return values;
        }

        // A1 and A3 don't depend on each other.
        var generalTask = chat.CompleteJsonAsync<GeneralOutput>(
            "analysis_general", Model, systemPrompt: null, content.Prompt("analysis_general", Values()), "general_points", GeneralSchema, ct);
        var specificTask = chat.CompleteJsonAsync<Output>(
            "analysis", Model, systemPrompt: null, content.Prompt("analysis", Values()), "schema_A", Schema, ct);
        var (general, generalUsage) = await generalTask;
        var (output, usage) = await specificTask;

        var generalPoints = Number("g", general.Points, p => p.SuggestedLevel, (p, id) => new TestablePoint(
            id, p.Evidence.FirstOrDefault() ?? "", p.Statement, p.Kind, p.Explicitness, p.SuggestedLevel, null,
            PointTracks.General, new PointMaterial(p.Evidence, null, null, p.NearMisses)));

        // The schema fixes the shape; the code enforces what a schema can't.
        var specificPoints = Number("p", output.TestablePoints, p => p.SuggestedLevel, (p, id) => p with
        {
            Id = id,
            TranslationNote = string.IsNullOrWhiteSpace(p.TranslationNote) ? null : p.TranslationNote,
            Track = PointTracks.Specific,
        });

        // A2 sees A1's points; A3b sees A3's points and A1's side details.
        var sequenceTask = chat.CompleteJsonAsync<SequenceOutput>(
            "analysis_sequence", Model, systemPrompt: null,
            content.Prompt("analysis_sequence", Values(("general_points", JsonSerializer.Serialize(
                generalPoints.Select(p => new { p.Id, p.Type, Statement = p.Meaning }), PromptJson)))),
            "sequence_points", SequenceSchema, ct);
        var materialTask = chat.CompleteJsonAsync<MaterialOutput>(
            "analysis_material", Model, systemPrompt: null,
            content.Prompt("analysis_specific_material", Values(
                ("specific_points", JsonSerializer.Serialize(
                    specificPoints.Select(p => new { p.Id, p.Span, p.Meaning, p.Type, p.Explicitness, p.SuggestedLevel }), PromptJson)),
                ("side_details", string.Join("\n", general.SideDetails.Select(d => "- " + d))))),
            "specific_material", MaterialSchema, ct);
        var (sequence, sequenceUsage) = await sequenceTask;
        var (material, materialUsage) = await materialTask;

        var sequencePoints = Number("s", sequence.Points, p => p.SuggestedLevel, (p, id) => new TestablePoint(
            id, string.Join(" … ", p.Events.Select(e => e.Span)), p.Statement, p.Kind, p.Explicitness, p.SuggestedLevel, null,
            PointTracks.Sequence, new PointMaterial(p.Events.Select(e => e.Span).ToList(), p.Events, null, p.NearMisses)));

        var byId = material.Materials.GroupBy(m => m.PointId).ToDictionary(g => g.Key, g => g.First());
        specificPoints = specificPoints.Select(p => byId.TryGetValue(p.Id, out var m)
            ? p with { Material = new PointMaterial([p.Span], null, m.Ladder, m.NearMisses) }
            : p).ToList();
        var missing = specificPoints.Where(p => p.Material is null).Select(p => p.Id).ToList();
        if (missing.Count > 0)
        {
            logger.LogWarning("Passage {PassageId}: no material for {PointIds}", passage.PassageId, string.Join(", ", missing));
        }

        var wordPoints = Number("w", material.NotableWords, w => w.SuggestedLevel, (w, id) => new TestablePoint(
            id, w.Span, w.MeaningInContext, "word_meaning", "idiomatic", w.SuggestedLevel, null,
            PointTracks.Specific, new PointMaterial([w.Span], null, null, w.NearMissMeanings)));

        List<TestablePoint> points = [.. generalPoints, .. sequencePoints, .. specificPoints, .. wordPoints];
        var normalizedTranscript = Normalize(transcript);
        var unmatched = points
            .Where(p => (p.Material?.Evidence ?? [p.Span]).Any(span => !normalizedTranscript.Contains(Normalize(span))))
            .Select(p => p.Id).ToList();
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
            points,
            general.CentralDetails,
            general.SideDetails);
        logger.LogInformation(
            "Passage {PassageId}: {General} big-picture, {Sequence} sequence, {Specific} specific, {Words} word points",
            passage.PassageId, generalPoints.Count, sequencePoints.Count, specificPoints.Count, wordPoints.Count);
        return (analysis, [generalUsage, usage, sequenceUsage, materialUsage]);
    }

    /// <summary>Sorts a track's points by level (keeping the model's order within a level) and numbers them prefix1, prefix2...</summary>
    private static List<TestablePoint> Number<T>(string prefix, IEnumerable<T> items, Func<T, string> level, Func<T, string, TestablePoint> make) =>
        items.Select((item, i) => (Item: item, Index: i))
            .OrderBy(x => Array.IndexOf(Levels, level(x.Item)))
            .ThenBy(x => x.Index)
            .Select((x, i) => make(x.Item, $"{prefix}{i + 1}"))
            .ToList();

    private string Model => string.IsNullOrWhiteSpace(options.Value.AnalysisModel)
        ? options.Value.TranslationModel
        : options.Value.AnalysisModel;

    private static string Normalize(string s) => Whitespace().Replace(s, " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
