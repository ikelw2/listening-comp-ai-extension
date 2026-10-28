using LComp.Api.Models;
using LComp.Api.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LComp.Api.Controllers;

[ApiController]
[Route("api/passages")]
public sealed class PassagesController(
    IPassageStorage storage,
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

        logger.LogInformation(
            "Saved passage {PassageId}: {AudioBytes} bytes of audio, {TextChars} chars of text, from {SourceUrl}",
            passageId, audio.Length, record.Text?.Length ?? 0, record.SourceUrl);

        return StatusCode(StatusCodes.Status201Created, new CaptureUploadResponse(passageId, audioFile, audio.Length));
    }
}
