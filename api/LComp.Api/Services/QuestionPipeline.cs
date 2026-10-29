using LComp.Api.Models;
using LComp.Api.Services.Llm;

namespace LComp.Api.Services;

/// <summary>Result of asking for the next question to review.</summary>
/// <param name="Candidate">The item to review, now marked shown.</param>
/// <param name="BestAttempt">True when nothing passed validation and this is the least-bad failed item.</param>
/// <param name="GenerationRounds">How many Step B calls this request made.</param>
public sealed record NextCandidateResult(QuestionCandidate Candidate, bool BestAttempt, int GenerationRounds);

/// <summary>
/// Runs Steps B and C against the stored passage and applies PLAN.md's handling rules:
/// hard failures are skipped silently, an empty pool reruns Step B at most 2 more times,
/// and after that the best attempt is shown with its warnings.
/// Model calls happen outside the passage lock; each save merges into the latest file.
/// </summary>
public sealed class QuestionPipeline(
    IPassageStorage storage,
    QuestionGenerator generator,
    ItemValidator validator,
    ContentFiles content,
    ILogger<QuestionPipeline> logger)
{
    /// <summary>The first Step B call plus PLAN.md's "at most 2 more times".</summary>
    private const int MaxGenerationRounds = 3;

    /// <summary>Step B on one point, picked from the checked points the way <see cref="NextAsync"/> picks.</summary>
    public async Task<List<QuestionCandidate>> GenerateAsync(Guid id, IReadOnlyList<string>? pointIds, int count, CancellationToken ct)
    {
        var passage = await ReadAsync(id, ct);
        var (_, trackPoints) = PickTrack(passage, pointIds);
        return await GenerateAsync(id, PickPoint(passage, trackPoints), count, ct);
    }

    private async Task<List<QuestionCandidate>> GenerateAsync(Guid id, TestablePoint point, int count, CancellationToken ct)
    {
        var passage = await ReadAsync(id, ct);
        var (candidates, usage) = await generator.GenerateAsync(passage, point, count, ct);

        await storage.UpdatePassageAsync(id, p =>
        {
            // Ids were numbered from the copy read before the model call; renumber if another batch landed meanwhile.
            var next = p.Candidates.Count + 1;
            foreach (var c in candidates) c.Id = $"c{next++}";
            p.Candidates.AddRange(candidates);
            p.Usage.Add(usage);
            return Task.CompletedTask;
        }, ct);

        logger.LogInformation(
            "Step B for passage {PassageId}, point {PointId} ({Track}): {Count} candidates, {Failed} malformed",
            id, point.Id, PointTracks.Of(point), candidates.Count, candidates.Count(c => c.Status == CandidateStatus.Failed));
        return candidates;
    }

    /// <summary>Step C on every pending candidate. Returns them with their new status and issues.</summary>
    public async Task<List<QuestionCandidate>> ValidatePendingAsync(Guid id, CancellationToken ct)
    {
        var passage = await ReadAsync(id, ct);
        var pending = passage.Candidates.Where(c => c.Status == CandidateStatus.Pending).ToList();
        if (pending.Count == 0) return [];

        var usage = await validator.ValidateAsync(passage, pending, ct);

        await storage.UpdatePassageAsync(id, p =>
        {
            foreach (var validated in pending)
            {
                var i = p.Candidates.FindIndex(c => c.Id == validated.Id);
                if (i >= 0) p.Candidates[i] = validated;
            }
            p.Usage.AddRange(usage);
            return Task.CompletedTask;
        }, ct);

        logger.LogInformation(
            "Step C for passage {PassageId}: {Ready} ready, {Failed} failed, {Pending} still pending",
            id,
            pending.Count(c => c.Status == CandidateStatus.Ready),
            pending.Count(c => c.Status == CandidateStatus.Failed),
            pending.Count(c => c.Status == CandidateStatus.Pending));
        return pending;
    }

    /// <summary>
    /// The next item for review. Picks a track at random among those with checked points (leaning
    /// toward tracks with no accepted question yet), then shows the oldest ready candidate in that
    /// track, validating and generating on a random checked point of the track as needed.
    /// Marks it shown, so calling again acts as Regenerate.
    /// </summary>
    public async Task<NextCandidateResult> NextAsync(Guid id, IReadOnlyList<string>? pointIds, CancellationToken ct)
    {
        var (track, trackPoints) = PickTrack(await ReadAsync(id, ct), pointIds);
        logger.LogInformation("Passage {PassageId}: next question from the {Track} track", id, track);
        var rounds = 0;
        while (true)
        {
            await ValidatePendingAsync(id, ct);

            var passage = await ReadAsync(id, ct);
            var ready = passage.Candidates.FirstOrDefault(c => c.Status == CandidateStatus.Ready && InPoints(passage, c, trackPoints));
            if (ready is not null)
            {
                return new NextCandidateResult(await MarkShownAsync(id, ready.Id, ct), BestAttempt: false, rounds);
            }

            if (rounds == MaxGenerationRounds) break;
            rounds++;
            await GenerateAsync(id, PickPoint(passage, trackPoints), 3, ct);
        }

        // Nothing passed. Show the failed item with the fewest hard problems, never a broken one.
        var registry = content.IssueCodes().Codes;
        var final = await ReadAsync(id, ct);
        int HardCount(QuestionCandidate c) => c.Issues.Count(i =>
            registry.FirstOrDefault(r => r.Code == i.Code)?.IsHardFor(ItemValidator.QuestionTypes(final, c), c.ItemLevel) ?? false);
        var best = final.Candidates
            .Where(c => c.Status == CandidateStatus.Failed && c.Validation is not null && InPoints(final, c, trackPoints))
            .Where(c => c.Issues.All(i => i.Code != "MALFORMED"))
            .OrderBy(HardCount)
            .ThenBy(c => c.Issues.Count)
            .FirstOrDefault()
            ?? throw new InvalidOperationException($"No usable question after {rounds} rounds of generation.");

        logger.LogWarning("Passage {PassageId}: nothing passed after {Rounds} rounds; showing best attempt {CandidateId}", id, rounds, best.Id);
        return new NextCandidateResult(await MarkShownAsync(id, best.Id, ct), BestAttempt: true, rounds);
    }

    /// <summary>
    /// Accept: copies the candidate to the passage's questions with the warnings it was accepted
    /// with (plus NOT_IN_AUDIO if the reviewer ticked it) and marks it accepted.
    /// </summary>
    public async Task<AcceptedQuestion> AcceptAsync(Guid id, string candidateId, bool notInAudio, CancellationToken ct)
    {
        AcceptedQuestion? accepted = null;
        await storage.UpdatePassageAsync(id, p =>
        {
            var c = Reviewable(p, candidateId);
            if (notInAudio) AddNotInAudio(c);
            c.Status = CandidateStatus.Accepted;
            accepted = new AcceptedQuestion(
                $"q{p.Questions.Count + 1}", c.Id, c.PointId, c.Stem, c.Correct, c.Distractors, c.EvidenceSpan,
                c.ExplanationForLearner, c.ItemLevel, c.QuestionType,
                c.Issues.Select(i => i.Code).Distinct().ToList(), c.Model, DateTimeOffset.UtcNow);
            p.Questions.Add(accepted);
            return Task.CompletedTask;
        }, ct);
        return accepted!;
    }

    /// <summary>Regenerate: marks the candidate rejected, keeping NOT_IN_AUDIO if ticked so it can be counted.</summary>
    public async Task<QuestionCandidate> RejectAsync(Guid id, string candidateId, bool notInAudio, CancellationToken ct)
    {
        QuestionCandidate? rejected = null;
        await storage.UpdatePassageAsync(id, p =>
        {
            rejected = Reviewable(p, candidateId);
            if (notInAudio) AddNotInAudio(rejected);
            rejected.Status = CandidateStatus.Rejected;
            return Task.CompletedTask;
        }, ct);
        return rejected!;
    }

    private static QuestionCandidate Reviewable(PassageDocument p, string candidateId)
    {
        var c = p.Candidates.FirstOrDefault(x => x.Id == candidateId)
            ?? throw new KeyNotFoundException($"No candidate {candidateId}.");
        if (c.Status is CandidateStatus.Accepted or CandidateStatus.Rejected)
        {
            throw new InvalidOperationException($"Candidate {candidateId} is already {c.Status}.");
        }
        return c;
    }

    private static void AddNotInAudio(QuestionCandidate c)
    {
        if (c.Issues.All(i => i.Code != "NOT_IN_AUDIO"))
        {
            c.Issues.Add(new ItemIssue("NOT_IN_AUDIO", "The reviewer marked that the answer isn't in the audio."));
        }
    }

    private async Task<QuestionCandidate> MarkShownAsync(Guid id, string candidateId, CancellationToken ct)
    {
        QuestionCandidate? shown = null;
        await storage.UpdatePassageAsync(id, p =>
        {
            shown = p.Candidates.First(c => c.Id == candidateId);
            shown.Status = CandidateStatus.Shown;
            return Task.CompletedTask;
        }, ct);
        return shown!;
    }

    /// <summary>
    /// Whether the item tests one of the chosen points of the current analysis. An item written
    /// for an earlier analysis (its point copy differs from the point now under that id) never is.
    /// </summary>
    private static bool InPoints(PassageDocument passage, QuestionCandidate c, IReadOnlyList<string> pointIds)
    {
        var current = passage.Analysis?.TestablePoints.FirstOrDefault(p => p.Id == c.PointId);
        if (current is null || (c.Point is not null && !c.Point.SamePointAs(current))) return false;
        return pointIds.Contains(c.PointId);
    }

    /// <summary>
    /// A random track among those with checked points, weighted 2 for a track no accepted question
    /// comes from yet and 1 otherwise; returns it with its checked point ids.
    /// </summary>
    private static (string Track, List<string> PointIds) PickTrack(PassageDocument passage, IReadOnlyList<string>? pointIds)
    {
        var analysis = passage.Analysis ?? throw new InvalidOperationException("Run Step A (analysis) first.");
        var byTrack = analysis.TestablePoints
            .Where(p => pointIds is not { Count: > 0 } || pointIds.Contains(p.Id))
            .GroupBy(PointTracks.Of)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Id).ToList());
        if (byTrack.Count == 0) throw new InvalidOperationException("None of the given point ids are in the analysis.");

        var acceptedTracks = AcceptedPoints(passage).Select(PointTracks.Of).ToHashSet();
        var track = Weighted(byTrack.Keys.ToList(), t => acceptedTracks.Contains(t) ? 1 : 2);
        return (track, byTrack[track]);
    }

    /// <summary>A random point of the given ids, weighted 2 if no accepted question tests it yet and 1 otherwise.</summary>
    private static TestablePoint PickPoint(PassageDocument passage, IReadOnlyList<string> pointIds)
    {
        var points = passage.Analysis!.TestablePoints.Where(p => pointIds.Contains(p.Id)).ToList();
        var accepted = AcceptedPoints(passage).Select(p => p.Id).ToHashSet();
        return Weighted(points, p => accepted.Contains(p.Id) ? 1 : 2);
    }

    /// <summary>The points of the passage's accepted questions, as copied when each was written.</summary>
    private static IEnumerable<TestablePoint> AcceptedPoints(PassageDocument passage) =>
        passage.Questions
            .Select(q => passage.Candidates.FirstOrDefault(c => c.Id == q.CandidateId)?.Point
                ?? passage.Analysis?.TestablePoints.FirstOrDefault(p => p.Id == q.PointId))
            .OfType<TestablePoint>();

    private static T Weighted<T>(IReadOnlyList<T> items, Func<T, int> weight)
    {
        var roll = Random.Shared.Next(items.Sum(weight));
        foreach (var item in items)
        {
            roll -= weight(item);
            if (roll < 0) return item;
        }
        return items[^1];
    }

    private async Task<PassageDocument> ReadAsync(Guid id, CancellationToken ct) =>
        await storage.ReadPassageAsync(id, ct) ?? throw new FileNotFoundException($"Passage {id:D} has no {PassageFiles.Passage} yet.");
}
