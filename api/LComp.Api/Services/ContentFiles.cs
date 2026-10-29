using System.Collections.Concurrent;
using System.Text.Json;

namespace LComp.Api.Services;

/// <summary>Language profile from Content/languages/{code}.json (PLAN.md "Language profiles").</summary>
/// <param name="LanguageNotes">Where meaning hides in the language; given to every analysis pass and the writer.</param>
/// <param name="ListeningNotes">What makes it hard to hear; added to the language notes when the learner will listen.</param>
/// <param name="DistractorNotes">Language-specific near misses; given to the passes that build them and to the writer.</param>
public sealed record LanguageProfile(
    string Code,
    string Name,
    string Script,
    double CharsPerToken,
    List<string> LanguageNotes,
    List<string> DistractorNotes,
    string ExamplesFile,
    List<string>? ListeningNotes = null)
{
    /// <summary>The language notes as a bulleted list, with the listening notes appended for listening.</summary>
    public string LanguageNotesFor(string targetModality) =>
        Bullets(LanguageNotes) + (targetModality == "listening" && ListeningNotes is { Count: > 0 }
            ? "\nWhen listening:\n" + Bullets(ListeningNotes)
            : "");

    public string DistractorNotesText => Bullets(DistractorNotes);

    private static string Bullets(IEnumerable<string> notes) => string.Join("\n", notes.Select(n => "- " + n));
}

public sealed record LevelGuide(string Scale, string Version, List<LevelGuideRow> Rows);

public sealed record LevelGuideRow(List<string> Levels, string Tests, string QuestionTypes);

public sealed record DistractorTypeList(string Version, List<DistractorType> Types);

/// <param name="Proximity">close (preferred) or far (opposites, negations, invented: at most one per item).</param>
public sealed record DistractorType(string Type, string Description, string SuitsLevels, string? Proximity = null);

public sealed record IssueCodeRegistry(string RegistryVersion, List<IssueCode> Codes);

public sealed record IssueCode(
    string Code,
    string Tier,
    string Source,
    string DescriptionForAi,
    string UserText,
    string CheckboxLabel,
    string RegenHint,
    bool Active,
    List<string>? SoftForQuestionTypes = null,
    List<string>? SoftAtLevels = null)
{
    /// <summary>
    /// Whether this issue blocks the item. A hard code can be soft for some question types,
    /// e.g. ANSWERABLE_WITHOUT_PASSAGE for idioms, which a validator that knows the language
    /// can always answer without the passage, or at some item levels, e.g. OPPOSITE_DISTRACTOR
    /// at ILR 1.
    /// </summary>
    public bool IsHardFor(IEnumerable<string> questionTypes, string? itemLevel = null) =>
        Tier == "hard"
        && !(SoftForQuestionTypes ?? []).Intersect(questionTypes).Any()
        && !(itemLevel is not null && (SoftAtLevels ?? []).Contains(itemLevel));
}

public sealed record ExampleList(string Version, List<ExampleItem> Examples);

/// <param name="Track">general, sequence, or specific; the writer gets its own track's examples first.</param>
/// <param name="Why">What makes the item good, in a sentence.</param>
public sealed record ExampleItem(string SourceId, string Context, string Stem, string Correct, List<string> Distractors, string? Track = null, string? Why = null);

/// <summary>Reads the prompt templates, language profiles, and registries kept under Content/.</summary>
public sealed class ContentFiles(IHostEnvironment env)
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly ConcurrentDictionary<string, string> _prompts = new();
    private readonly ConcurrentDictionary<string, LanguageProfile> _languages = new();
    private readonly ConcurrentDictionary<string, object> _files = new();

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

    /// <summary>Content/level_guide.json (PLAN.md "Level guide").</summary>
    public LevelGuide LevelGuide() => Json<LevelGuide>("level_guide.json");

    /// <summary>Content/issue_codes.json (PLAN.md "Issue code registry"), read by the validator and the review screen.</summary>
    public IssueCodeRegistry IssueCodes() => Json<IssueCodeRegistry>("issue_codes.json");

    /// <summary>Content/distractor_types.json (PLAN.md "Distractor guide").</summary>
    public DistractorTypeList DistractorTypes() => Json<DistractorTypeList>("distractor_types.json");

    /// <summary>The language's approved example items, from its profile's examples_file; empty if there is none.</summary>
    public List<ExampleItem> Examples(LanguageProfile language) =>
        File.Exists(Path.Combine(Root, language.ExamplesFile))
            ? Json<ExampleList>(language.ExamplesFile).Examples
            : [];

    private T Json<T>(string relativePath) where T : class => (T)_files.GetOrAdd(relativePath, p =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Root, p)), SnakeCase)
            ?? throw new InvalidOperationException($"Content/{p} is empty."));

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
