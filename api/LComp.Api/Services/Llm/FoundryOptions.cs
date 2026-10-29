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

    /// <summary>Deployment for C1, the blind check; PLAN.md suggests the cheapest model. Empty means TranslationModel.</summary>
    public string BlindCheckModel { get; set; } = "";

    /// <summary>Deployment for C2, the passage check and critique. Empty means TranslationModel.</summary>
    public string ValidationModel { get; set; } = "";

    /// <summary>Speech-to-text deployment for the side panel's Transcribe audio, e.g. gpt-4o-transcribe.</summary>
    public string TranscriptionModel { get; set; } = "";

    /// <summary>
    /// Speech-to-text deployment that also tells speakers apart (e.g. gpt-4o-transcribe-diarize), used
    /// when the side panel asks for speaker labels. Lives on the same resource as TranscriptionModel.
    /// </summary>
    public string DiarizeModel { get; set; } = "";

    /// <summary>
    /// The Foundry resource holding <see cref="TranscriptionModel"/>, when it isn't <see cref="Endpoint"/>
    /// (speech-to-text models are offered in fewer regions). Empty means Endpoint.
    /// </summary>
    public string TranscriptionEndpoint { get; set; } = "";

    /// <summary>Key for <see cref="TranscriptionEndpoint"/>, in user secrets. Empty means ApiKey.</summary>
    public string TranscriptionApiKey { get; set; } = "";

    /// <summary>api-version for the per-deployment transcription path.</summary>
    public string TranscriptionApiVersion { get; set; } = "2025-03-01-preview";

    /// <summary>Deployment that splits a transcript into paragraphs. Empty means TranslationModel.</summary>
    public string ParagraphModel { get; set; } = "";

    /// <summary>
    /// Run C1 on each item in its own call (in parallel) instead of one batched call. Batched, the
    /// blind validator can read the other items' stems and options, which leak the passage's content.
    /// </summary>
    public bool BlindCheckSeparately { get; set; } = true;

    /// <summary>C1 fails an item it answers correctly at or above this confidence (ANSWERABLE_WITHOUT_PASSAGE).</summary>
    public double BlindFailConfidence { get; set; } = 0.8;

    /// <summary>low, medium, or high. Reasoning tokens are billed as output, so PLAN.md says keep it low.</summary>
    public string ReasoningEffort { get; set; } = "low";
}

/// <summary>Price of one deployment, in US dollars per million tokens. Configured under "Pricing:{deployment}".</summary>
public sealed class ModelRate
{
    public decimal InputPerMillion { get; set; }
    public decimal OutputPerMillion { get; set; }
}
