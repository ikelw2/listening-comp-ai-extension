using LComp.Api.Models;
using LComp.Api.Services;
using LComp.Api.Services.Llm;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LComp.Api.Controllers;

[ApiController]
[Route("api/passages")]
public sealed class PassagesController(
    IPassageStorage storage,
    Mp3ConversionQueue mp3Queue,
    PassagePreparationQueue preparationQueue,
    IOptions<StorageOptions> storageOptions,
    ILogger<PassagesController> logger) : ControllerBase
{
    private static readonly string[] AllowedAudioTypes = ["audio/webm", "video/webm"];

    /// <summary>Step 0.5: receives the captured tab audio and article text, and creates the passage.</summary>
    [HttpPost]
    [RequestSizeLimit(60 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 60 * 1024 * 1024)]
    [ProducesResponseType<CaptureUploadResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Upload([FromForm] CaptureUploadRequest request, CancellationToken ct)
    {
        var audio = request.Audio;

        // "audio/webm;codecs=opus" -> "audio/webm"
        var mediaType = audio.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        if (!AllowedAudioTypes.Contains(mediaType))
        {
            ModelState.AddModelError(nameof(request.Audio), $"Expected audio/webm, got '{audio.ContentType}'.");
        }
        if (audio.Length == 0)
        {
            ModelState.AddModelError(nameof(request.Audio), "The recording is empty.");
        }
        if (audio.Length > storageOptions.Value.MaxAudioBytes)
        {
            ModelState.AddModelError(nameof(request.Audio), $"The recording is larger than {storageOptions.Value.MaxAudioBytes} bytes.");
        }
        if (request.CropStartMs.HasValue != request.CropEndMs.HasValue)
        {
            ModelState.AddModelError(nameof(request.CropEndMs), "Send both cropStartMs and cropEndMs, or neither.");
        }
        else if (request.CropStartMs >= request.CropEndMs)
        {
            ModelState.AddModelError(nameof(request.CropEndMs), "cropEndMs must be after cropStartMs.");
        }
        else if (request.CropEndMs > request.DurationMs)
        {
            ModelState.AddModelError(nameof(request.CropEndMs), "cropEndMs is past the end of the recording.");
        }
        List<UsageRecord>? earlyUsage = null;
        try
        {
            earlyUsage = string.IsNullOrWhiteSpace(request.Usage)
                ? null
                : System.Text.Json.JsonSerializer.Deserialize<List<UsageRecord>>(request.Usage, FilePassageStorage.PassageJson);
        }
        catch (System.Text.Json.JsonException ex)
        {
            ModelState.AddModelError(nameof(request.Usage), $"Not a JSON array of usage records: {ex.Message}");
        }
        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var passageId = Guid.NewGuid();
        var audioFile = $"{passageId:D}.webm";
        var record = new CaptureUploadRecord(
            passageId,
            request.Language,
            request.TargetModality,
            string.IsNullOrWhiteSpace(request.SourceUrl) ? null : request.SourceUrl.Trim(),
            string.IsNullOrWhiteSpace(request.Text) ? null : request.Text,
            audioFile,
            audio.ContentType,
            audio.Length,
            request.DurationMs,
            request.CropStartMs,
            request.CropEndMs,
            DateTimeOffset.UtcNow,
            request.TextSource,
            earlyUsage);

        await using (var stream = audio.OpenReadStream())
        {
            await storage.SaveUploadAsync(passageId, stream, record, ct);
        }
        mp3Queue.Enqueue(passageId);
        preparationQueue.Enqueue(passageId);

        logger.LogInformation(
            "Saved passage {PassageId}: {AudioBytes} bytes of audio, {TextChars} chars of text, from {SourceUrl}",
            passageId, audio.Length, record.Text?.Length ?? 0, record.SourceUrl);

        return StatusCode(StatusCodes.Status201Created, new CaptureUploadResponse(passageId, audioFile, audio.Length));
    }

    /// <summary>
    /// Step A: analyzes the passage in three tracks (big picture, sequence, specific: levels,
    /// question count, summary, testable points with their material), saves the result as the
    /// passage's "analysis", and returns it. Running it again replaces the analysis.
    /// </summary>
    [HttpPost("{id:guid}/analysis")]
    [ProducesResponseType<PassageAnalysis>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> Analyze(
        Guid id,
        [FromBody] AnalysisRequest? request,
        [FromServices] PassageAnalyzer analyzer,
        CancellationToken ct)
    {
        var passage = await storage.ReadPassageAsync(id, ct);
        if (passage is null)
        {
            return System.IO.File.Exists(storage.FilePath(id, PassageFiles.Webm))
                ? Problem(title: "The passage is still being translated. Try again shortly.", statusCode: StatusCodes.Status409Conflict)
                : Problem(title: "No such passage.", statusCode: StatusCodes.Status404NotFound);
        }
        if (passage.Paragraphs.Count == 0)
        {
            return Problem(title: "The passage has no text to analyze.", statusCode: StatusCodes.Status409Conflict);
        }

        var modality = request?.TargetModality ?? passage.TargetModality;
        PassageAnalysis analysis;
        List<UsageRecord> usage;
        try
        {
            // The model call runs outside the passage lock; only the save takes it.
            (analysis, usage) = await analyzer.AnalyzeAsync(passage, modality, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ClientModel.ClientResultException)
        {
            logger.LogError(ex, "Step A failed for passage {PassageId}", id);
            return Problem(title: "Analysis failed.", detail: ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }

        await storage.UpdatePassageAsync(id, p =>
        {
            p.TargetModality = modality;
            p.Analysis = analysis;
            p.Usage.AddRange(usage);
            return Task.CompletedTask;
        }, ct);

        // Same snake_case names as the stored passage file (schema_A).
        return new JsonResult(analysis, FilePassageStorage.PassageJson);
    }

    /// <summary>
    /// Step B: writes up to 3 candidate items from the checked testable points and adds them to the
    /// passage's "candidates". Items that fail the code checks are kept with status "failed" and a
    /// MALFORMED issue. Returns the new candidates.
    /// </summary>
    [HttpPost("{id:guid}/candidates")]
    [ProducesResponseType<List<QuestionCandidate>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public Task<IActionResult> GenerateCandidates(
        Guid id,
        [FromBody] GenerationRequest? request,
        [FromServices] QuestionPipeline pipeline,
        CancellationToken ct) =>
        RunPipelineStepAsync(id, request?.PointIds, "Question generation",
            async () => Json(await pipeline.GenerateAsync(id, request?.PointIds, request?.Count ?? 3, ct)), ct);

    /// <summary>
    /// Step C: validates every pending candidate (C1 blind check, C2 passage check and critique),
    /// setting each to "ready" or "failed" with its issues. Returns the candidates it validated.
    /// </summary>
    [HttpPost("{id:guid}/candidates/validate")]
    [ProducesResponseType<List<QuestionCandidate>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public Task<IActionResult> ValidateCandidates(Guid id, [FromServices] QuestionPipeline pipeline, CancellationToken ct) =>
        RunPipelineStepAsync(id, null, "Validation", async () => Json(await pipeline.ValidatePendingAsync(id, ct)), ct);

    /// <summary>
    /// The next question to review: validates and generates as needed (Steps B and C, with the
    /// plan's retry limits) and returns the oldest item without a hard failure, marked shown.
    /// Calling it again is Regenerate. If nothing passes, returns the best attempt with its warnings.
    /// </summary>
    [HttpPost("{id:guid}/candidates/next")]
    [ProducesResponseType<NextCandidateResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public Task<IActionResult> NextCandidate(
        Guid id,
        [FromBody] GenerationRequest? request,
        [FromServices] QuestionPipeline pipeline,
        CancellationToken ct) =>
        RunPipelineStepAsync(id, request?.PointIds, "Getting the next question",
            async () => Json(await pipeline.NextAsync(id, request?.PointIds, ct)), ct);

    /// <summary>Shared checks and error handling for Steps B and C.</summary>
    private async Task<IActionResult> RunPipelineStepAsync(
        Guid id, IReadOnlyList<string>? pointIds, string what, Func<Task<IActionResult>> run, CancellationToken ct)
    {
        var passage = await storage.ReadPassageAsync(id, ct);
        if (passage is null)
        {
            return System.IO.File.Exists(storage.FilePath(id, PassageFiles.Webm))
                ? Problem(title: "The passage is still being translated. Try again shortly.", statusCode: StatusCodes.Status409Conflict)
                : Problem(title: "No such passage.", statusCode: StatusCodes.Status404NotFound);
        }
        if (passage.Analysis is null)
        {
            return Problem(title: "Run Step A first: POST /api/passages/{id}/analysis.", statusCode: StatusCodes.Status409Conflict);
        }
        var unknown = pointIds?.Except(passage.Analysis.TestablePoints.Select(p => p.Id)).ToList() ?? [];
        if (unknown.Count > 0)
        {
            return Problem(title: $"Unknown testable points: {string.Join(", ", unknown)}.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            return await run();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ClientModel.ClientResultException)
        {
            logger.LogError(ex, "{What} failed for passage {PassageId}", what, id);
            return Problem(title: $"{what} failed.", detail: ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>Same snake_case names as the stored passage file.</summary>
    private static JsonResult Json(object value) => new(value, FilePassageStorage.PassageJson);

    /// <summary>
    /// The passage working copy {id}.json: paragraphs with translations (Steps 0.6–0.7), then
    /// analysis and questions as later steps add them. 202 while it's still being prepared.
    /// </summary>
    /// <summary>
    /// Every uploaded passage, newest first, with its status: translating (no {id}.json yet),
    /// failed, or ready.
    /// </summary>
    [HttpGet]
    [ProducesResponseType<List<PassageSummary>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListPassages(CancellationToken ct)
    {
        var rows = new List<PassageSummary>();
        foreach (var id in storage.ListAll())
        {
            var upload = await storage.ReadUploadAsync(id, ct);
            if (upload is null) continue;
            var passage = await storage.ReadPassageAsync(id, ct);
            var status = passage is not null ? "ready"
                : System.IO.File.Exists(storage.FilePath(id, PassageFiles.PassageError)) ? "failed"
                : "translating";
            var firstLine = (upload.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            rows.Add(new PassageSummary(
                id,
                upload.Created,
                upload.SourceUrl,
                firstLine.Length > 90 ? firstLine[..90] + "…" : firstLine,
                status,
                passage?.Paragraphs.Count ?? 0,
                passage?.Analysis?.PassageLevel,
                passage?.Questions.Count ?? 0,
                passage?.Analysis?.RecommendedQuestionCount ?? 0,
                passage?.Usage.Sum(u => u.CostUsd ?? 0) ?? 0));
        }
        return Json(rows.OrderByDescending(r => r.Created).ToList());
    }

    /// <summary>Accept: copies the candidate to the passage's questions. Body: { "notInAudio": true } if ticked.</summary>
    [HttpPost("{id:guid}/candidates/{candidateId}/accept")]
    [ProducesResponseType<AcceptedQuestion>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Accept(
        Guid id, string candidateId, [FromBody] ReviewDecision? decision, [FromServices] QuestionPipeline pipeline, CancellationToken ct) =>
        ReviewAsync(async () => Json(await pipeline.AcceptAsync(id, candidateId, decision?.NotInAudio ?? false, ct)));

    /// <summary>Regenerate: marks the candidate rejected. Then ask for the next one.</summary>
    [HttpPost("{id:guid}/candidates/{candidateId}/reject")]
    [ProducesResponseType<QuestionCandidate>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Reject(
        Guid id, string candidateId, [FromBody] ReviewDecision? decision, [FromServices] QuestionPipeline pipeline, CancellationToken ct) =>
        ReviewAsync(async () => Json(await pipeline.RejectAsync(id, candidateId, decision?.NotInAudio ?? false, ct)));

    private async Task<IActionResult> ReviewAsync(Func<Task<IActionResult>> run)
    {
        try
        {
            return await run();
        }
        catch (Exception ex) when (ex is KeyNotFoundException or FileNotFoundException)
        {
            return Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(title: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PassageDocument))]
    [ProducesResponseType<PendingResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public IActionResult GetPassage(Guid id)
    {
        var json = storage.FilePath(id, PassageFiles.Passage);
        if (System.IO.File.Exists(json))
        {
            // Served as stored, so it's byte for byte the file people share.
            return PhysicalFile(json, "application/json; charset=utf-8");
        }

        var error = storage.FilePath(id, PassageFiles.PassageError);
        if (System.IO.File.Exists(error))
        {
            return Problem(
                title: "Translating the passage failed. Restart the API to retry.",
                detail: System.IO.File.ReadAllText(error),
                statusCode: StatusCodes.Status500InternalServerError);
        }

        if (System.IO.File.Exists(storage.FilePath(id, PassageFiles.Webm)))
        {
            return Accepted(new PendingResponse("pending"));
        }

        return Problem(title: "No such passage.", statusCode: StatusCodes.Status404NotFound);
    }

    /// <summary>
    /// The passage's MP3 (Step 0.8), cropped if a crop was given. 202 while it's still
    /// being converted, so export can wait for it.
    /// </summary>
    [HttpGet("{id:guid}/mp3")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "audio/mpeg")]
    [ProducesResponseType<PendingResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
    public IActionResult GetMp3(Guid id)
    {
        var mp3 = storage.FilePath(id, PassageFiles.Mp3);
        if (System.IO.File.Exists(mp3))
        {
            return PhysicalFile(mp3, "audio/mpeg", $"{id:D}.mp3", enableRangeProcessing: true);
        }

        var error = storage.FilePath(id, PassageFiles.Mp3Error);
        if (System.IO.File.Exists(error))
        {
            return Problem(
                title: "MP3 conversion failed. Restart the API to retry.",
                detail: System.IO.File.ReadAllText(error),
                statusCode: StatusCodes.Status500InternalServerError);
        }

        if (System.IO.File.Exists(storage.FilePath(id, PassageFiles.Webm)))
        {
            return Accepted(new PendingResponse("pending"));
        }

        return Problem(title: "No such passage.", statusCode: StatusCodes.Status404NotFound);
    }
}
