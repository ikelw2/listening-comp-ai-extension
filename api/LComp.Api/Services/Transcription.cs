using System.Text.RegularExpressions;
using LComp.Api.Models;
using LComp.Api.Services.Llm;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services;

/// <summary>
/// The side panel's Transcribe audio: cuts the recording to the crop with ffmpeg (as the MP3
/// step will), then sends it to the speech-to-text deployment. Nothing is stored; the text goes
/// back to the panel, and its cost comes back with the upload.
///
/// When speakers are asked for, the diarizing model is used and the text is laid out by speaker: a new paragraph at each change of
/// speaker, long turns split further, and each paragraph labelled «[Спикер 1, ж]», numbered by
/// first appearance, with the voice judged female (ж) or male (м) from its pitch.
/// </summary>
public sealed partial class Transcription(
    FoundryChat chat,
    Paragraphizer paragraphizer,
    ContentFiles content,
    IOptions<FoundryOptions> foundry,
    IOptions<AudioOptions> audio,
    ILogger<Transcription> logger)
{
    /// <summary>A turn this short, between two turns of the same speaker, is folded into them (usually background speech).</summary>
    private const double ShortTurnSeconds = 1.5;

    /// <summary>A turn longer than this many words is split into paragraphs.</summary>
    private const int LongTurnWords = 130;

    /// <param name="speakers">Use the diarizing model and lay the text out by speaker; otherwise plain text.</param>
    public async Task<(string Text, List<UsageRecord> Usage)> TranscribeAsync(
        Stream webm, string language, int durationMs, int? cropStartMs, int? cropEndMs, bool speakers, CancellationToken ct)
    {
        var (model, setting) = speakers
            ? (foundry.Value.DiarizeModel, "Foundry:DiarizeModel")
            : (foundry.Value.TranscriptionModel, "Foundry:TranscriptionModel");
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException($"{setting} is not set in appsettings.json.");
        }
        var diarize = speakers;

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
            await RunFfmpegAsync(args, ct);

            var lengthMs = cropStartMs is int s && cropEndMs is int e ? e - s : durationMs;
            List<UsageRecord> usage = [];
            string text;
            List<FoundryChat.SpeechSegment> segments;
            await using (var mp3 = File.OpenRead(output))
            {
                logger.LogInformation("Transcribing {Bytes} bytes ({Seconds:0} s) with {Model}", mp3.Length, lengthMs / 1000.0, model);
                UsageRecord transcriptionUsage;
                (text, segments, transcriptionUsage) = await chat.TranscribeAsync("transcription", model, mp3, "capture.mp3", language, diarize, ct);
                usage.Add(transcriptionUsage);
            }
            if (!diarize || segments.Count == 0) return (text, usage);

            var turns = Turns(segments);
            var voices = await VoicesAsync(output, turns, ct);
            var (labelled, paragraphUsage) = await LayOutAsync(turns, voices, content.Language(language), ct);
            usage.AddRange(paragraphUsage);
            return (labelled, usage);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private sealed record Turn(string Speaker, List<FoundryChat.SpeechSegment> Segments)
    {
        public string Text => string.Join(" ", Segments.Select(x => x.Text.Trim()).Where(t => t.Length > 0));
        public double Seconds => Segments.Sum(x => x.End - x.Start);
    }

    /// <summary>
    /// Joins segments into speaker turns. A very short turn between two turns of the same speaker
    /// (usually background speech the model split off) is folded into them, words kept.
    /// </summary>
    private List<Turn> Turns(List<FoundryChat.SpeechSegment> segments)
    {
        var turns = new List<Turn>();
        foreach (var seg in segments.Where(x => !string.IsNullOrWhiteSpace(x.Text)))
        {
            var speaker = seg.Speaker ?? "?";
            if (turns.Count > 0 && turns[^1].Speaker == speaker) turns[^1].Segments.Add(seg);
            else turns.Add(new Turn(speaker, [seg]));
        }

        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 1; i < turns.Count - 1; i++)
            {
                if (turns[i].Seconds < ShortTurnSeconds && turns[i - 1].Speaker == turns[i + 1].Speaker)
                {
                    logger.LogInformation("Folding a {Seconds:0.0} s turn of speaker {Speaker} into speaker {Around}: {Text}",
                        turns[i].Seconds, turns[i].Speaker, turns[i - 1].Speaker, turns[i].Text);
                    turns[i - 1].Segments.AddRange(turns[i].Segments);
                    turns[i - 1].Segments.AddRange(turns[i + 1].Segments);
                    turns.RemoveRange(i, 2);
                    changed = true;
                    break;
                }
            }
        }
        return turns;
    }

    /// <summary>
    /// Each speaker's voice: "ж" or "м" from the median pitch of their speech, else from Russian
    /// first-person past-tense endings (я сказала / я сказал), else null.
    /// </summary>
    private async Task<Dictionary<string, string?>> VoicesAsync(string mp3, List<Turn> turns, CancellationToken ct)
    {
        var pcm = Path.ChangeExtension(mp3, ".pcm");
        await RunFfmpegAsync(["-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-i", mp3,
            "-ac", "1", "-ar", VoicePitch.SampleRate.ToString(System.Globalization.CultureInfo.InvariantCulture), "-f", "s16le", pcm], ct);
        var bytes = await File.ReadAllBytesAsync(pcm, ct);
        var samples = new short[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 2);

        var voices = new Dictionary<string, string?>();
        foreach (var speaker in turns.GroupBy(t => t.Speaker))
        {
            var spans = speaker.SelectMany(t => t.Segments).Select(x => (x.Start, x.End)).ToList();
            var pitch = VoicePitch.MedianHz(samples, spans);
            var byPitch = pitch switch { <= 0 => null, < 150 => "м", > 170 => "ж", _ => null };
            var text = string.Join(" ", speaker.Select(t => t.Text));
            var byGrammar = Grammar(text);
            voices[speaker.Key] = byPitch ?? byGrammar;
            logger.LogInformation("Speaker {Speaker}: median pitch {Pitch:0} Hz → {ByPitch}; grammar → {ByGrammar}",
                speaker.Key, pitch, byPitch ?? "?", byGrammar ?? "?");
        }
        return voices;
    }

    private static string? Grammar(string text)
    {
        var female = FemaleFirstPerson().Matches(text).Count;
        var male = MaleFirstPerson().Matches(text).Count;
        return female > male ? "ж" : male > female ? "м" : null;
    }

    /// <summary>Numbers speakers by first appearance and labels each paragraph; long turns are split first.</summary>
    private async Task<(string Text, List<UsageRecord> Usage)> LayOutAsync(
        List<Turn> turns, Dictionary<string, string?> voices, LanguageProfile language, CancellationToken ct)
    {
        var numbers = turns.Select(t => t.Speaker).Distinct().Select((s, i) => (s, i + 1)).ToDictionary(x => x.s, x => x.Item2);
        var usage = new List<UsageRecord>();
        var paragraphs = new List<string>();
        foreach (var turn in turns)
        {
            var label = voices[turn.Speaker] is string voice ? $"[Спикер {numbers[turn.Speaker]}, {voice}]" : $"[Спикер {numbers[turn.Speaker]}]";
            var text = turn.Text;
            var parts = new List<string> { text };
            if (text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > LongTurnWords)
            {
                var (split, splitUsage) = await paragraphizer.ParagraphizeAsync(language, text, ct);
                usage.Add(splitUsage);
                parts = split.Split("\n\n").ToList();
            }
            paragraphs.AddRange(parts.Select(p => $"{label} {p}"));
        }
        return (string.Join("\n\n", paragraphs), usage);
    }

    private async Task RunFfmpegAsync(List<string> args, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(audio.Value.ConversionTimeout);
        var (exitCode, stderr) = await Mp3ConversionService.RunAsync(audio.Value.FfmpegPath, args, timeout.Token);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg exited with code {exitCode}: {stderr.Trim()}");
        }
    }

    // "я сказала", "я не была", "я сама решила": a feminine past-tense verb right after "я".
    [GeneratedRegex(@"\bя\s+(?:не\s+|сама\s+|уже\s+|тоже\s+)?[а-яё]+(?:ла|лась)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FemaleFirstPerson();

    [GeneratedRegex(@"\bя\s+(?:не\s+|сам\s+|уже\s+|тоже\s+)?[а-яё]+(?:[аеёиоуыяю]л|лся)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MaleFirstPerson();
}
