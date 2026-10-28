using System.Collections.Concurrent;
using System.Text.Json;

namespace LComp.Api.Services;

/// <summary>Language profile from Content/languages/{code}.json (PLAN.md "Language profiles").</summary>
public sealed record LanguageProfile(
    string Code,
    string Name,
    string Script,
    double CharsPerToken,
    string LanguageNotes,
    string DistractorNotes,
    string ExamplesFile);

/// <summary>Reads the prompt templates and language profiles kept under Content/.</summary>
public sealed class ContentFiles(IHostEnvironment env)
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly ConcurrentDictionary<string, string> _prompts = new();
    private readonly ConcurrentDictionary<string, LanguageProfile> _languages = new();

    private string Root => Path.Combine(env.ContentRootPath, "Content");

    /// <summary>
    /// Content/prompts/{name}.md with each {key} replaced. Only the given keys are replaced,
    /// so JSON examples in the prompt keep their braces.
    /// </summary>
    public string Prompt(string name, IReadOnlyDictionary<string, string> values)
    {
        var text = _prompts.GetOrAdd(name, n => File.ReadAllText(Path.Combine(Root, "prompts", n + ".md")));
        foreach (var (key, value) in values)
        {
            text = text.Replace("{" + key + "}", value);
        }
        return text;
    }

    public LanguageProfile Language(string code) => _languages.GetOrAdd(code, c =>
    {
        var path = Path.Combine(Root, "languages", c + ".json");
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"No language profile for '{c}'. Add Content/languages/{c}.json.");
        }
        return JsonSerializer.Deserialize<LanguageProfile>(File.ReadAllText(path), SnakeCase)
            ?? throw new InvalidOperationException($"Content/languages/{c}.json is empty.");
    });
}
