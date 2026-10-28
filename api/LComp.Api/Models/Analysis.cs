namespace LComp.Api.Models;

/// <summary>Step A output, stored as the passage's "analysis" (PLAN.md schema_A, snake_case).</summary>
public sealed record PassageAnalysis(
    string SchemaVersion,
    string Language,
    string PassageLevel,
    string PassageLevelReason,
    string MaxSupportableLevel,
    int RecommendedQuestionCount,
    string SummaryEn,
    List<TestablePoint> TestablePoints);

public sealed record TestablePoint(
    string Id,
    string Span,
    string Meaning,
    string Type,
    string Explicitness,
    string SuggestedLevel,
    string? TranslationNote);

/// <summary>Optional body of POST /api/passages/{id}/analysis.</summary>
public sealed class AnalysisRequest
{
    /// <summary>listening or reading; defaults to the passage's stored modality.</summary>
    [System.ComponentModel.DataAnnotations.RegularExpression("^(listening|reading)$")]
    public string? TargetModality { get; set; }
}
