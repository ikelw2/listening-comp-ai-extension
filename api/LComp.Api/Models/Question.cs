namespace LComp.Api.Models;

/// <summary>
/// A Step B item waiting for validation and review. Kept in the passage file's "candidates"
/// list; accepting one copies it to "questions".
/// </summary>
public sealed class QuestionCandidate
{
    public string Id { get; set; } = "";

    /// <summary>Which Step B call produced it (1, 2, ...). Regenerate draws from the newest batch first.</summary>
    public int Batch { get; set; }

    /// <summary>See <see cref="CandidateStatus"/>.</summary>
    public string Status { get; set; } = CandidateStatus.Pending;

    public string PointId { get; set; } = "";

    /// <summary>
    /// A copy of the testable point as it was when the item was written. Running Step A again
    /// renumbers the points, so <see cref="PointId"/> alone can end up naming a different one.
    /// Null for items written before this was added.
    /// </summary>
    public TestablePoint? Point { get; set; }

    public string Stem { get; set; } = "";
    public string Correct { get; set; } = "";
    public List<Distractor> Distractors { get; set; } = [];
    public string EvidenceSpan { get; set; } = "";
    public string ExplanationForLearner { get; set; } = "";
    public string ItemLevel { get; set; } = "";
    public string QuestionType { get; set; } = "";

    /// <summary>Problems found so far, by issue code (PLAN.md "Issue code registry").</summary>
    public List<ItemIssue> Issues { get; set; } = [];

    /// <summary>What the Step C validators answered; null until validated.</summary>
    public CandidateValidation? Validation { get; set; }

    public string Model { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public static class CandidateStatus
{
    /// <summary>Generated and well formed; not yet validated (Step C).</summary>
    public const string Pending = "pending";
    /// <summary>Has a hard failure; never shown, except as the best attempt when nothing passes.</summary>
    public const string Failed = "failed";
    /// <summary>Validated with no hard failure (soft warnings allowed); waiting to be shown.</summary>
    public const string Ready = "ready";
    /// <summary>Handed to the reviewer by the next-question endpoint.</summary>
    public const string Shown = "shown";
    /// <summary>Accepted by the reviewer and copied to the passage's questions.</summary>
    public const string Accepted = "accepted";
    /// <summary>Passed over by the reviewer (Regenerate).</summary>
    public const string Rejected = "rejected";
}

/// <summary>An accepted item, as stored in the passage's "questions" (PLAN.md "Storage format").</summary>
/// <param name="AcceptedWarnings">Codes of the soft warnings it was accepted with, including NOT_IN_AUDIO if ticked.</param>
public sealed record AcceptedQuestion(
    string Id,
    string CandidateId,
    string PointId,
    string Stem,
    string Correct,
    List<Distractor> Distractors,
    string EvidenceSpan,
    string ExplanationForLearner,
    string ItemLevel,
    string QuestionType,
    List<string> AcceptedWarnings,
    string Model,
    DateTimeOffset Created);

/// <summary>Body of the accept and reject endpoints.</summary>
public sealed class ReviewDecision
{
    /// <summary>The reviewer ticked NOT_IN_AUDIO after listening.</summary>
    public bool NotInAudio { get; set; }
}

/// <summary>One row of GET /api/passages.</summary>
/// <param name="Status">translating, failed, or ready.</param>
public sealed record PassageSummary(
    Guid PassageId,
    DateTimeOffset Created,
    string? SourceUrl,
    string Title,
    string Status,
    int Paragraphs,
    string? PassageLevel,
    int Questions,
    int RecommendedQuestionCount,
    decimal CostUsd);

/// <summary>Step C answers. Letters refer to <see cref="Options"/>, the order the validators saw.</summary>
public sealed record CandidateValidation(
    List<string> Options,
    string Key,
    string BlindAnswer,
    double BlindConfidence,
    string PassageAnswer,
    double PassageConfidence,
    List<string> Defensible);

/// <param name="CloseBecause">How the wrong answer comes close to the truth (writer's note; null for older items).</param>
/// <param name="WrongBecause">Where the passage shows it falls short.</param>
public sealed record Distractor(string Text, string Type, string? CloseBecause = null, string? WrongBecause = null);

public sealed record ItemIssue(string Code, string Note);

/// <summary>Optional body of POST /api/passages/{id}/candidates.</summary>
public sealed class GenerationRequest
{
    /// <summary>The checked testable points (tp1, tp2, ...). Empty or missing means all of them.</summary>
    public List<string>? PointIds { get; set; }

    /// <summary>How many candidates to write, 1 to 3 (PLAN.md: up to 3 per call). Default 3.</summary>
    [System.ComponentModel.DataAnnotations.Range(1, 3)]
    public int? Count { get; set; }
}
