using System.Globalization;
using System.Text.RegularExpressions;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>
/// Splits one block of transcript (speech-to-text output, YouTube subtitles) into paragraphs.
/// The model only names the first words of each new paragraph; the text itself is rebuilt here
/// from the input's own words, so no word can be changed, dropped or added.
/// </summary>
public sealed partial class Paragraphizer(FoundryChat chat, ContentFiles content, IOptions<FoundryOptions> options, ILogger<Paragraphizer> logger)
{
    private const int AnchorWords = 6;

    private static readonly BinaryData Schema = BinaryData.FromString("""
        {
          "type": "object",
          "properties": { "paragraph_starts": { "type": "array", "items": { "type": "string" } } },
          "required": ["paragraph_starts"],
          "additionalProperties": false
        }
        """);

    private sealed record Output(List<string> ParagraphStarts);

    private string Model => string.IsNullOrEmpty(options.Value.ParagraphModel) ? options.Value.TranslationModel : options.Value.ParagraphModel;

    /// <summary>Returns the text with paragraphs separated by blank lines, and inside them single spaces.</summary>
    public async Task<(string Text, UsageRecord Usage)> ParagraphizeAsync(LanguageProfile language, string text, CancellationToken ct)
    {
        var words = Whitespace().Split(text.Trim()).Where(w => w.Length > 0).ToArray();
        var prompt = content.Prompt("paragraphize", new Dictionary<string, string>
        {
            ["language_name"] = language.Name,
            ["anchor_words"] = AnchorWords.ToString(CultureInfo.InvariantCulture),
            ["word_count"] = words.Length.ToString(CultureInfo.InvariantCulture),
            ["target_paragraphs"] = Math.Max(1, (int)Math.Round(words.Length / 90.0)).ToString(CultureInfo.InvariantCulture),
        });
        var (output, usage) = await chat.CompleteJsonAsync<Output>(
            "paragraphize", Model, prompt, string.Join(' ', words), "paragraphs", Schema, ct);

        var starts = FindStarts(words, output.ParagraphStarts, out var missed);
        if (missed.Count > 0)
        {
            logger.LogWarning("Paragraphize: {Count} paragraph starts not found in the text: {Starts}", missed.Count, missed);
        }

        var bounds = starts.Append(words.Length).ToList();
        var paragraphs = new List<string>();
        for (var i = 0; i < bounds.Count - 1; i++)
        {
            paragraphs.Add(string.Join(' ', words[bounds[i]..bounds[i + 1]]));
        }
        return (string.Join("\n\n", paragraphs), usage);
    }

    /// <summary>
    /// Word indexes where paragraphs start (always including 0). Each anchor is looked for after
    /// the previous one, comparing words without case or punctuation; anchors not found are skipped.
    /// </summary>
    private static List<int> FindStarts(string[] words, List<string> anchors, out List<string> missed)
    {
        // Words that are only punctuation (a dash) have no key and are skipped while matching.
        var keyed = words.Select((w, i) => (Index: i, Key: Key(w))).Where(k => k.Key.Length > 0).ToArray();
        var starts = new List<int> { 0 };
        missed = [];
        foreach (var anchor in anchors)
        {
            var want = Whitespace().Split(anchor.Trim()).Select(Key).Where(k => k.Length > 0).Take(AnchorWords).ToArray();
            var found = -1;
            for (var i = 0; want.Length > 0 && i + want.Length <= keyed.Length; i++)
            {
                if (keyed[i].Index <= starts[^1]) continue;
                if (want.Select((k, j) => keyed[i + j].Key == k).All(match => match))
                {
                    found = keyed[i].Index;
                    break;
                }
            }
            if (found > 0) starts.Add(found);
            else missed.Add(anchor);
        }
        return starts;
    }

    private static string Key(string word) => NotLetterOrDigit().Replace(word, "").ToLowerInvariant().Replace('ё', 'е');

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[^\p{L}\p{N}]")]
    private static partial Regex NotLetterOrDigit();
}
