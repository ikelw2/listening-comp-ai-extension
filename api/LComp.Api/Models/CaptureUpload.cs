using System.ComponentModel.DataAnnotations;

namespace LComp.Api.Models;

/// <summary>multipart/form-data body sent by the extension after a capture.</summary>
public sealed class CaptureUploadRequest
{
    /// <summary>The tab recording, audio/webm;codecs=opus.</summary>
    [Required]
    public IFormFile Audio { get; set; } = default!;

    /// <summary>Article text from the page, with paragraph breaks kept.</summary>
    public string? Text { get; set; }

    public string? SourceUrl { get; set; }

    [RegularExpression("^[a-z]{2,3}$")]
    public string Language { get; set; } = "ru";

    [RegularExpression("^(listening|reading)$")]
    public string TargetModality { get; set; } = "listening";

    /// <summary>Recording length reported by the extension, in milliseconds.</summary>
    [Range(0, int.MaxValue)]
    public int? DurationMs { get; set; }

    /// <summary>
    /// Optional crop picked in the side panel. The WebM is stored uncut; the MP3
    /// conversion (PLAN.md Step 0.8) keeps only this range. Send both or neither.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int? CropStartMs { get; set; }

    [Range(1, int.MaxValue)]
    public int? CropEndMs { get; set; }

    /// <summary>"article", or "transcribed:{model}" when the side panel's Transcribe audio wrote the text.</summary>
    [RegularExpression("^(article|transcribed:[A-Za-z0-9._-]+)$")]
    public string? TextSource { get; set; }

    /// <summary>
    /// JSON array of UsageRecord (snake_case): model calls made in the side panel before upload
    /// (transcription, paragraphize). Copied into the passage's usage list.
    /// </summary>
    public string? Usage { get; set; }
}

public sealed record CaptureUploadResponse(Guid PassageId, string AudioFile, long AudioBytes);

/// <summary>Body of a 202 while a background step (MP3, translation) is still running.</summary>
public sealed record PendingResponse(string Status);

/// <summary>Written next to {id}.webm as {id}.upload.json; the raw input for paragraph splitting and translation.</summary>
public sealed record CaptureUploadRecord(
    Guid PassageId,
    string Language,
    string TargetModality,
    string? SourceUrl,
    string? Text,
    string AudioFile,
    string AudioContentType,
    long AudioBytes,
    int? DurationMs,
    int? CropStartMs,
    int? CropEndMs,
    DateTimeOffset Created,
    string? TextSource = null,
    List<UsageRecord>? Usage = null);
