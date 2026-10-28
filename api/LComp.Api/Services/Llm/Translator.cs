using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using LComp.Api.Models;
using Microsoft.Extensions.Options;

namespace LComp.Api.Services.Llm;

/// <summary>PLAN.md Step 0.7: translates all paragraphs in one call, one translation per paragraph.</summary>
public sealed class Translator(FoundryChat chat, ContentFiles content, IOptions<FoundryOptions> options, ILogger<Translator> logger)
{
    private static readonly BinaryData Schema = BinaryData.FromString("""
        {
          "type": "object",
          "properties": { "translations": { "type": "array", "items": { "type": "string" } } },
          "required": ["translations"],
          "additionalProperties": false
        }
        """);

    private sealed record Output(List<string> Translations);

    public async Task<(List<string> Translations, List<UsageRecord> Usage)> TranslateAsync(
        LanguageProfile language, IReadOnlyList<string> paragraphs, CancellationToken ct)
    {
        var usage = new List<UsageRecord>();
        if (paragraphs.Count == 0) return ([], usage);

        var prompt = content.Prompt("translate", new Dictionary<string, string>
        {
            ["language_name"] = language.Name,
            ["paragraph_count"] = paragraphs.Count.ToString(CultureInfo.InvariantCulture),
        });
        // Unescaped, so the model reads Cyrillic as text rather than \uXXXX codes (which also cost far more tokens).
        var input = JsonSerializer.Serialize(new { paragraphs }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        // Strict JSON can't fix the array length, so check it, and retry once if it's off.
        for (var attempt = 1; ; attempt++)
        {
            var (result, record) = await chat.CompleteJsonAsync<Output>(
                "translate", options.Value.TranslationModel, prompt, input, "translations", Schema, ct);
            usage.Add(record);

            if (result.Translations.Count == paragraphs.Count) return (result.Translations, usage);

            logger.LogWarning(
                "Translation returned {Got} paragraphs for {Expected} (attempt {Attempt}).",
                result.Translations.Count, paragraphs.Count, attempt);
            if (attempt == 2)
            {
                throw new InvalidOperationException(
                    $"The translation came back with {result.Translations.Count} paragraphs instead of {paragraphs.Count}, twice.");
            }
        }
    }
}
