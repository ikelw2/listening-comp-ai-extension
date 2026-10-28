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
    public string Stem { get; set; } = "";
    public string Correct { get; set; } = "";
    public List<Distractor> Distractors { get; set; } = [];
    public string EvidenceSpan { get; set; } = "";
    public string ExplanationForLearner { get; set; } = "";
    public string ItemLevel { get; set; } = "";
    public string QuestionType { get; set; } = "";

    /// <summary>Problems found so far, by issue code (PLAN.md "Issue code registry").</summary>
    public List<ItemIssue> Issues { get; set; } = [];

    public string Model { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public static class CandidateStatus
{
    /// <summary>Generated and well formed; not yet validated (Step C).</summary>
    public const string Pending = "pending";
    /// <summary>Has a hard failure; never shown.</summary>
    public const string Failed = "failed";
}

public sealed record Distractor(string Text, string Type);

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
