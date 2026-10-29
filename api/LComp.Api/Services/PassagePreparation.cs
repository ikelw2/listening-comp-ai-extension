using System.Text.RegularExpressions;
using LComp.Api.Models;
using LComp.Api.Services.Llm;

namespace LComp.Api.Services;

public sealed class PassagePreparationQueue : PassageQueue;

/// <summary>
/// PLAN.md Steps 0.6 and 0.7: splits the uploaded text into paragraphs on blank lines,
/// translates them, and writes the passage working copy {id}.json. One passage at a time.
/// </summary>
public sealed partial class PassagePreparationService(
    PassagePreparationQueue queue,
    IPassageStorage storage,
    ContentFiles content,
    Translator translator,
    ILogger<PassagePreparationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // As with the MP3s, a restart retries anything not prepared yet, including failures.
        foreach (var id in storage.ListMissing(PassageFiles.Passage))
        {
            queue.Enqueue(id);
        }

        await foreach (var id in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                await PrepareAsync(id, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Preparing passage {PassageId} failed", id);
                await File.WriteAllTextAsync(storage.FilePath(id, PassageFiles.PassageError), ex.Message, CancellationToken.None);
            }
        }
    }

    private async Task PrepareAsync(Guid id, CancellationToken ct)
    {
        if (File.Exists(storage.FilePath(id, PassageFiles.Passage))) return;
        var upload = await storage.ReadUploadAsync(id, ct)
            ?? throw new InvalidOperationException($"{id:D}{PassageFiles.Upload} is missing.");
        File.Delete(storage.FilePath(id, PassageFiles.PassageError));

        var language = content.Language(upload.Language);
        var paragraphs = SplitParagraphs(upload.Text);
        var (translations, usage) = await translator.TranslateAsync(language, paragraphs, ct);

        var passage = new PassageDocument
        {
            PassageId = id,
            Language = upload.Language,
            TargetModality = upload.TargetModality,
            SourceUrl = upload.SourceUrl,
            TextSource = upload.TextSource,
            AudioFile = $"{id:D}{PassageFiles.Mp3}",
            Paragraphs = paragraphs.Select((p, i) => new ParagraphPair(p, translations[i])).ToList(),
            // Side-panel calls made before upload (transcription, paragraphize) come first.
            Usage = [.. upload.Usage ?? [], .. usage],
            Created = upload.Created,
        };
        await storage.SavePassageAsync(passage, ct);

        logger.LogInformation(
            "Prepared passage {PassageId}: {Paragraphs} paragraphs, ${CostUsd} so far",
            id, paragraphs.Count, passage.Usage.Sum(u => u.CostUsd ?? 0).ToString("0.#####"));
    }

    /// <summary>Step 0.6: paragraphs are separated by blank lines, as the side panel shows them.</summary>
    public static List<string> SplitParagraphs(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : BlankLine().Split(text.Replace("\r\n", "\n"))
                .Select(p => Whitespace().Replace(p, " ").Trim())
                .Where(p => p.Length > 0)
                .ToList();

    [GeneratedRegex(@"\n[ \t]*\n\s*")]
    private static partial Regex BlankLine();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
