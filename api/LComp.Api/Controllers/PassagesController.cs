using LComp.Api.Models;
using LComp.Api.Services;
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
