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

        var v1 = new Uri(new Uri(o.Endpoint.TrimEnd('/') + "/"), "openai/v1/");
        return _client = new OpenAIClient(new ApiKeyCredential(o.ApiKey), new OpenAIClientOptions { Endpoint = v1 });
    }

    private UsageRecord ToUsage(string step, string model, ChatTokenUsage? usage)
    {
        var input = usage?.InputTokenCount ?? 0;
        var output = usage?.OutputTokenCount ?? 0; // includes reasoning tokens
        decimal? cost = pricing.CurrentValue.TryGetValue(model, out var rate)
            ? Math.Round((input * rate.InputPerMillion + output * rate.OutputPerMillion) / 1_000_000m, 6)
            : null;
        if (cost is null)
        {
            logger.LogWarning("No Pricing entry for {Model}; cost not recorded.", model);
        }
        return new UsageRecord(step, model, input, output, usage?.OutputTokenDetails?.ReasoningTokenCount ?? 0, cost, DateTimeOffset.UtcNow);
    }
}
