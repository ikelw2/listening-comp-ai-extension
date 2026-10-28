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
            DateTimeOffset.UtcNow);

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
    /// Step A: analyzes the passage (levels, question count, summary, testable points), saves the
    /// result as the passage's "analysis", and returns it. Running it again replaces the analysis.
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
        UsageRecord usage;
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
            p.Usage.Add(usage);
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
    public async Task<IActionResult> GenerateCandidates(
        Guid id,
        [FromBody] GenerationRequest? request,
        [FromServices] QuestionGenerator generator,
        CancellationToken ct)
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
        var unknown = request?.PointIds?.Except(passage.Analysis.TestablePoints.Select(p => p.Id)).ToList() ?? [];
        if (unknown.Count > 0)
        {
            return Problem(title: $"Unknown testable points: {string.Join(", ", unknown)}.", statusCode: StatusCodes.Status400BadRequest);
        }

        List<QuestionCandidate> candidates;
        UsageRecord usage;
        try
        {
            (candidates, usage) = await generator.GenerateAsync(passage, request?.PointIds, request?.Count ?? 3, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ClientModel.ClientResultException)
        {
            logger.LogError(ex, "Step B failed for passage {PassageId}", id);
            return Problem(title: "Question generation failed.", detail: ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }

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
            "Step B for passage {PassageId}: {Count} candidates, {Failed} malformed",
            id, candidates.Count, candidates.Count(c => c.Status == CandidateStatus.Failed));
        return new JsonResult(candidates, FilePassageStorage.PassageJson);
    }

    /// <summary>
    /// The passage working copy {id}.json: paragraphs with translations (Steps 0.6–0.7), then
    /// analysis and questions as later steps add them. 202 while it's still being prepared.
    /// </summary>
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
