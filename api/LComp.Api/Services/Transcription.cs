using LComp.Api.Models;
using LComp.Api.Services.Llm;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services;

/// <summary>
/// The side panel's Transcribe audio: cuts the recording to the crop with ffmpeg (as the MP3
/// step will), then sends it to the speech-to-text deployment. Nothing is stored; the text goes
/// back to the panel, and its cost comes back with the upload.
/// </summary>
public sealed class Transcription(FoundryChat chat, IOptions<FoundryOptions> foundry, IOptions<AudioOptions> audio, ILogger<Transcription> logger)
{
    public async Task<(string Text, UsageRecord Usage)> TranscribeAsync(
        Stream webm, string language, int durationMs, int? cropStartMs, int? cropEndMs, CancellationToken ct)
    {
        var model = foundry.Value.TranscriptionModel;
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Foundry:TranscriptionModel is not set in appsettings.json.");
        }

        var dir = Directory.CreateTempSubdirectory("lcomp-transcribe-");
        try
        {
            var input = Path.Combine(dir.FullName, "capture.webm");
            var output = Path.Combine(dir.FullName, "capture.mp3");
            await using (var file = File.Create(input))
            {
                await webm.CopyToAsync(file, ct);
            }

            // Mono at 64k keeps a 5-minute clip near 2.5 MB, well under the API's 25 MB limit.
            var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-y" };
            if (cropStartMs is int start && cropEndMs is int end)
            {
                args.AddRange(["-ss", Mp3ConversionService.Seconds(start), "-i", input, "-t", Mp3ConversionService.Seconds(end - start)]);
            }
            else
            {
                args.AddRange(["-i", input]);
            }
            args.AddRange(["-vn", "-ac", "1", "-c:a", "libmp3lame", "-b:a", "64k", "-f", "mp3", output]);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(audio.Value.ConversionTimeout);
            var (exitCode, stderr) = await Mp3ConversionService.RunAsync(audio.Value.FfmpegPath, args, timeout.Token);
            if (exitCode != 0)
            {
                throw new InvalidOperationException($"ffmpeg exited with code {exitCode}: {stderr.Trim()}");
            }

            var lengthMs = cropStartMs is int s && cropEndMs is int e ? e - s : durationMs;
            await using var mp3 = File.OpenRead(output);
            logger.LogInformation("Transcribing {Bytes} bytes ({Seconds:0} s) with {Model}", mp3.Length, lengthMs / 1000.0, model);
            return await chat.TranscribeAsync("transcription", model, mp3, "capture.mp3", language, ct);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
