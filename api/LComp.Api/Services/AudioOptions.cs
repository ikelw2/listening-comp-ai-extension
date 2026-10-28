namespace LComp.Api.Services;

public sealed class AudioOptions
{
    public const string SectionName = "Audio";

    /// <summary>ffmpeg executable; a bare name is looked up on PATH.</summary>
    public string FfmpegPath { get; set; } = "ffmpeg";

    /// <summary>Constant bitrate for the exported MP3. CBR keeps seeking accurate in players.</summary>
    public string Mp3Bitrate { get; set; } = "128k";

    /// <summary>Longest a single conversion may run before it is abandoned.</summary>
    public TimeSpan ConversionTimeout { get; set; } = TimeSpan.FromMinutes(5);
}
