namespace LComp.Api.Models;

/// <summary>Step A output, stored as the passage's "analysis" (PLAN.md schema_A, snake_case).</summary>
/// <param name="TestablePoints">Every track's points: big picture (g1...), sequence (s1...), specific (p1...), and word meanings (w1...).</param>
/// <param name="CentralDetails">Details that support the main point, from the big-picture pass. Null for older analyses.</param>
/// <param name="SideDetails">Examples and anecdotes, from the big-picture pass. Null for older analyses.</param>
public sealed record PassageAnalysis(
    string SchemaVersion,
    string Language,
    string PassageLevel,
    string PassageLevelReason,
    string MaxSupportableLevel,
    int RecommendedQuestionCount,
    string SummaryEn,
    List<TestablePoint> TestablePoints,
    List<string>? CentralDetails = null,
    List<string>? SideDetails = null);

/// <param name="Track">See <see cref="PointTracks"/>; null (older analyses) means specific.</param>
/// <param name="Material">What the question writer builds from: evidence, the abstraction ladder, and close wrong answers. Null for older analyses.</param>
public sealed record TestablePoint(
    string Id,
    string Span,
    string Meaning,
    string Type,
    string Explicitness,
    string SuggestedLevel,
    string? TranslationNote,
    string? Track = null,
    PointMaterial? Material = null)
{
    /// <summary>
    /// Whether two copies describe the same point. Material is left out: its lists compare by
    /// reference, and the same point keeps its id, span and meaning.
    /// </summary>
    public bool SamePointAs(TestablePoint other) =>
        Id == other.Id && Span == other.Span && Meaning == other.Meaning && Type == other.Type;
}

/// <summary>The three question tracks (PLAN.md "Three-track redesign").</summary>
public static class PointTracks
{
    public const string General = "general";
    public const string Sequence = "sequence";
    public const string Specific = "specific";

    public static readonly string[] All = [General, Sequence, Specific];

    public static string Of(TestablePoint? point) => point?.Track ?? Specific;
}

/// <param name="Evidence">Exact transcript spans that support the point.</param>
/// <param name="Events">For sequence points: the linked events in order.</param>
/// <param name="Ladder">For specific points: the point from the words up to their purpose.</param>
/// <param name="NearMisses">Close but wrong statements built from the passage, for the writer's wrong answers.</param>
public sealed record PointMaterial(
    List<string>? Evidence,
    List<SequenceEvent>? Events,
    AbstractionLadder? Ladder,
    List<NearMiss> NearMisses);

/// <summary>Any height that doesn't fit the point is null. AskAt names the height a question should ask at.</summary>
public sealed record AbstractionLadder(string? Words, string? Paraphrase, string? Act, string? Purpose, string AskAt);

public sealed record NearMiss(string Text, string CloseBecause, string WrongBecause);

public sealed record SequenceEvent(string Event, string Span, string? Marker);

/// <summary>Optional body of POST /api/passages/{id}/analysis.</summary>
public sealed class AnalysisRequest
{
    /// <summary>listening or reading; defaults to the passage's stored modality.</summary>
    [System.ComponentModel.DataAnnotations.RegularExpression("^(listening|reading)$")]
    public string? TargetModality { get; set; }
}
