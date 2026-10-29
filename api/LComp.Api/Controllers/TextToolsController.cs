using System.ComponentModel.DataAnnotations;
using LComp.Api.Models;
using LComp.Api.Services;
using LComp.Api.Services.Llm;
using Microsoft.AspNetCore.Mvc;

namespace LComp.Api.Controllers;

/// <summary>
/// Side-panel helpers for the passage text before upload. Nothing is stored: each returns the
/// new text and its cost, and the panel sends the cost along with the upload.
/// </summary>
[ApiController]
[Route("api")]
public sealed class TextToolsController(
    Transcription transcription,
    Paragraphizer paragraphizer,
    ContentFiles content,
    ILogger<TextToolsController> logger) : ControllerBase
{
    /// <summary>Transcribes the recording (only the crop, if given) with the speech-to-text deployment.</summary>
    [HttpPost("transcriptions")]
    [RequestSizeLimit(60 * 1024 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 60 * 1024 * 1024)]
    [ProducesResponseType<TextToolResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public Task<IActionResult> Transcribe([FromForm] TranscriptionRequest request, CancellationToken ct)
    {
        if (request.CropStartMs.HasValue != request.CropEndMs.HasValue || request.CropStartMs >= request.CropEndMs)
        {
            ModelState.AddModelError(nameof(request.CropEndMs), "Send cropStartMs before cropEndMs, both or neither.");
            return Task.FromResult<IActionResult>(ValidationProblem(ModelState));
        }
        return RunAsync("Transcription", async () =>
        {
            await using var audio = request.Audio.OpenReadStream();
            return await transcription.TranscribeAsync(
                audio, request.Language, request.DurationMs, request.CropStartMs, request.CropEndMs, request.Speakers, ct);
        });
    }

    /// <summary>Splits one block of transcript into paragraphs, without changing its words.</summary>
    [HttpPost("paragraphs")]
    [ProducesResponseType<TextToolResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status502BadGateway)]
    public Task<IActionResult> Paragraphize([FromBody] ParagraphizeRequest request, CancellationToken ct) =>
        RunAsync("Paragraphize", async () =>
        {
            var (text, usage) = await paragraphizer.ParagraphizeAsync(content.Language(request.Language), request.Text, ct);
            return (text, [usage]);
        });

    private async Task<IActionResult> RunAsync(string what, Func<Task<(string Text, List<UsageRecord> Usage)>> run)
    {
        try
        {
            var (text, usage) = await run();
            return new JsonResult(new TextToolResponse(text, usage[0], usage[1..]), FilePassageStorage.PassageJson);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ClientModel.ClientResultException)
        {
            logger.LogError(ex, "{What} failed", what);
            return Problem(title: $"{what} failed.", detail: ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}

public sealed class TranscriptionRequest
{
    [Required]
    public IFormFile Audio { get; set; } = default!;

    [RegularExpression("^[a-z]{2,3}$")]
    public string Language { get; set; } = "ru";

    /// <summary>Recording length in milliseconds; prices the call when there's no crop.</summary>
    [Range(1, int.MaxValue)]
    public int DurationMs { get; set; }

    [Range(0, int.MaxValue)]
    public int? CropStartMs { get; set; }

    [Range(1, int.MaxValue)]
    public int? CropEndMs { get; set; }

    /// <summary>Paragraph by speaker with «[Спикер N, ж/м]» labels (diarizing model, costs several times more).</summary>
    public bool Speakers { get; set; }
}

public sealed class ParagraphizeRequest
{
    [Required]
    [MinLength(1)]
    public string Text { get; set; } = "";

    [RegularExpression("^[a-z]{2,3}$")]
    public string Language { get; set; } = "ru";
}

/// <param name="Usage">The main call (its model names the text source).</param>
/// <param name="ExtraUsage">Further calls, e.g. splitting a long speaker turn into paragraphs.</param>
public sealed record TextToolResponse(string Text, UsageRecord Usage, List<UsageRecord> ExtraUsage);
