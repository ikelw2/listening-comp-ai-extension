namespace LComp.Api.Models;

/// <summary>
/// The working copy of one passage, saved as {id}.json in the format of PLAN.md "Storage format".
/// Serialized in snake_case.
/// </summary>
public sealed class PassageDocument
{
    public string SchemaVersion { get; set; } = "1.0";
    public Guid PassageId { get; set; }
    public string Language { get; set; } = "";
    public string TargetModality { get; set; } = "listening";
    public string? SourceUrl { get; set; }

    /// <summary>Where the transcript text came from: "article", or "transcribed:{model}". Null for older passages.</summary>
    public string? TextSource { get; set; }

    public string AudioFile { get; set; } = "";
    public List<ParagraphPair> Paragraphs { get; set; } = [];

    /// <summary>Step A output; null until analysis runs.</summary>
    public PassageAnalysis? Analysis { get; set; }

    /// <summary>Accepted items, in the order accepted (PLAN.md storage format).</summary>
    public List<AcceptedQuestion> Questions { get; set; } = [];

    /// <summary>Step B items not yet accepted, with their status and issues. Export leaves these out.</summary>
    public List<QuestionCandidate> Candidates { get; set; } = [];

    /// <summary>Token use and cost of every model call made for this passage.</summary>
    public List<UsageRecord> Usage { get; set; } = [];

    public DateTimeOffset Created { get; set; }
}

public sealed record ParagraphPair(string Transcript, string Translation);

public sealed record UsageRecord(
    string Step,
    string Model,
    int InputTokens,
    int OutputTokens,
    int ReasoningTokens,
    decimal? CostUsd,
    DateTimeOffset At);
