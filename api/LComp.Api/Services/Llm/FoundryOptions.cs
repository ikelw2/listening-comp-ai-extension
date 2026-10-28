namespace LComp.Api.Services.Llm;

public sealed class FoundryOptions
{
    public const string SectionName = "Foundry";

    /// <summary>The Foundry resource, e.g. https://name.cognitiveservices.azure.com/. Calls go to its /openai/v1/ API.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>Kept in user secrets locally (dotnet user-secrets set "Foundry:ApiKey" ...), never in appsettings.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>Deployment used to translate paragraphs (PLAN.md Step 0.7).</summary>
    public string TranslationModel { get; set; } = "";

    /// <summary>Deployment used for Step A, passage analysis. Empty means TranslationModel.</summary>
    public string AnalysisModel { get; set; } = "";

    /// <summary>Deployment used for Step B, question generation. Empty means TranslationModel.</summary>
    public string GenerationModel { get; set; } = "";

    /// <summary>low, medium, or high. Reasoning tokens are billed as output, so PLAN.md says keep it low.</summary>
    public string ReasoningEffort { get; set; } = "low";
}

/// <summary>Price of one deployment, in US dollars per million tokens. Configured under "Pricing:{deployment}".</summary>
public sealed class ModelRate
{
    public decimal InputPerMillion { get; set; }
    public decimal OutputPerMillion { get; set; }
}
