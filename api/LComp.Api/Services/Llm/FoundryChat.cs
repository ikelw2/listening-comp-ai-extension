using System.ClientModel;
using System.Text.Json;
using LComp.Api.Models;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Chat;

namespace LComp.Api.Services.Llm;

/// <summary>
/// One place for every Foundry call: sends a prompt, asks for JSON that matches a schema,
/// and logs token usage and cost (PLAN.md "Logging tokens in code").
/// </summary>
public sealed class FoundryChat(
    IOptions<FoundryOptions> options,
    IOptionsMonitor<Dictionary<string, ModelRate>> pricing,
    ILogger<FoundryChat> logger)
{
    // The JSON schemas use snake_case names, as in PLAN.md.
    private static readonly JsonSerializerOptions ResultJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private OpenAIClient? _client;

    public async Task<(T Result, UsageRecord Usage)> CompleteJsonAsync<T>(
        string step,
        string model,
        string? systemPrompt,
        string userContent,
        string schemaName,
        BinaryData jsonSchema,
        CancellationToken ct)
    {
        var chat = Client().GetChatClient(model);
        var chatOptions = new ChatCompletionOptions
        {
            ResponseFormat = ChatResponseFormat.CreateJsonSchemaFormat(schemaName, jsonSchema, jsonSchemaIsStrict: true),
#pragma warning disable OPENAI001 // Reasoning effort is marked experimental in the SDK, but the API supports it.
            ReasoningEffortLevel = new ChatReasoningEffortLevel(options.Value.ReasoningEffort),
#pragma warning restore OPENAI001
        };

        List<ChatMessage> messages = systemPrompt is null
            ? [new UserChatMessage(userContent)]
            : [new SystemChatMessage(systemPrompt), new UserChatMessage(userContent)];
        ChatCompletion completion = await chat.CompleteChatAsync(messages, chatOptions, ct);

        var usage = ToUsage(step, model, completion.Usage);
        logger.LogInformation(
            "{Step} on {Model}: {InputTokens} in, {OutputTokens} out ({ReasoningTokens} reasoning), ${CostUsd}",
            step, model, usage.InputTokens, usage.OutputTokens, usage.ReasoningTokens, usage.CostUsd?.ToString("0.#####") ?? "?");

        if (completion.FinishReason != ChatFinishReason.Stop)
        {
            throw new InvalidOperationException($"{step}: the model stopped early ({completion.FinishReason}).");
        }

        var json = completion.Content.Count > 0 ? completion.Content[0].Text : "";
        var result = JsonSerializer.Deserialize<T>(json, ResultJson)
            ?? throw new InvalidOperationException($"{step}: the model returned no JSON.");
        return (result, usage);
    }

    // Azure serves speech-to-text only on the per-deployment path, not /openai/v1/ (which returns
    // DeploymentNotFound), so this call skips the SDK. That path also reports token usage.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    private sealed record TranscriptionTokens(int InputTokens, int OutputTokens);
    private sealed record TranscriptionResult(string Text, List<SpeechSegment>? Segments, TranscriptionTokens? Usage);

    /// <summary>
    /// Speech to text of an audio file (mp3, webm, wav...), priced from the tokens it reports.
    /// With <paramref name="diarize"/> (a diarizing model such as gpt-4o-transcribe-diarize), the
    /// result also has the speaker segments; otherwise Segments is empty.
    /// </summary>
    public async Task<(string Text, List<SpeechSegment> Segments, UsageRecord Usage)> TranscribeAsync(
        string step, string model, Stream audio, string fileName, string language, bool diarize, CancellationToken ct)
    {
        var o = options.Value;
        var endpoint = string.IsNullOrWhiteSpace(o.TranscriptionEndpoint) ? o.Endpoint : o.TranscriptionEndpoint;
        var apiKey = string.IsNullOrWhiteSpace(o.TranscriptionApiKey) ? o.ApiKey : o.TranscriptionApiKey;
        var url = new Uri(new Uri(endpoint.TrimEnd('/') + "/"),
            $"openai/deployments/{Uri.EscapeDataString(model)}/audio/transcriptions?api-version={Uri.EscapeDataString(o.TranscriptionApiVersion)}");

        using var form = new MultipartFormDataContent
        {
            { new StreamContent(audio), "file", fileName },
            { new StringContent(language), "language" },
            { new StringContent(diarize ? "diarized_json" : "json"), "response_format" },
        };
        // Diarizing needs a chunking strategy for anything over 30 seconds.
        if (diarize) form.Add(new StringContent("auto"), "chunking_strategy");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.Add("api-key", apiKey);
        using var response = await Http.SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"{step}: HTTP {(int)response.StatusCode} from {url.Host}: {body}");
        }
        var result = JsonSerializer.Deserialize<TranscriptionResult>(body, ResultJson)
            ?? throw new InvalidOperationException($"{step}: the response had no text.");

        var usage = ToUsage(step, model, result.Usage?.InputTokens ?? 0, result.Usage?.OutputTokens ?? 0, 0);
        logger.LogInformation("{Step} on {Model}: {InputTokens} in, {OutputTokens} out, {Chars} chars, ${CostUsd}",
            step, model, usage.InputTokens, usage.OutputTokens, result.Text.Length, usage.CostUsd?.ToString("0.#####") ?? "?");
        return (result.Text.Trim(), result.Segments ?? [], usage);
    }

    /// <summary>One stretch of speech from a diarizing model; Speaker is its label (A, B...).</summary>
    public sealed record SpeechSegment(string? Speaker, double Start, double End, string Text);

    private OpenAIClient Client()
    {
        if (_client is not null) return _client;
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.Endpoint))
        {
            throw new InvalidOperationException("Foundry:Endpoint is not set in appsettings.json.");
        }
        if (string.IsNullOrWhiteSpace(o.ApiKey))
        {
            throw new InvalidOperationException(
                "Foundry:ApiKey is not set. From api/LComp.Api run: dotnet user-secrets set \"Foundry:ApiKey\" \"<your key>\", then restart the API.");
        }

        return _client = NewClient(o.Endpoint, o.ApiKey);
    }

    private static OpenAIClient NewClient(string endpoint, string apiKey)
    {
        var v1 = new Uri(new Uri(endpoint.TrimEnd('/') + "/"), "openai/v1/");
        return new OpenAIClient(new ApiKeyCredential(apiKey), new OpenAIClientOptions { Endpoint = v1 });
    }

    private UsageRecord ToUsage(string step, string model, ChatTokenUsage? usage) =>
        ToUsage(step, model, usage?.InputTokenCount ?? 0, usage?.OutputTokenCount ?? 0, // output includes reasoning tokens
            usage?.OutputTokenDetails?.ReasoningTokenCount ?? 0);

    private UsageRecord ToUsage(string step, string model, int input, int output, int reasoning)
    {
        decimal? cost = pricing.CurrentValue.TryGetValue(model, out var rate)
            ? Math.Round((input * rate.InputPerMillion + output * rate.OutputPerMillion) / 1_000_000m, 6)
            : null;
        if (cost is null)
        {
            logger.LogWarning("No Pricing entry for {Model}; cost not recorded.", model);
        }
        return new UsageRecord(step, model, input, output, reasoning, cost, DateTimeOffset.UtcNow);
    }
}
