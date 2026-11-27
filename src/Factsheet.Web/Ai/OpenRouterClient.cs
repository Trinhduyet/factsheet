using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.Ai;

public sealed class OpenRouterClient(HttpClient httpClient, IOptions<OpenRouterOptions> configuredOptions)
{
    private const string BaseUrl = "https://openrouter.ai/api/v1/";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAt, OpenRouterModelCapabilities Capabilities)> CapabilityCache = new(StringComparer.Ordinal);
    private readonly OpenRouterOptions options = configuredOptions.Value;

    public async Task<OpenRouterModelCapabilities> EnsureModelCapabilitiesAsync(CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var modelId = options.Model!.Trim();
        if (CapabilityCache.TryGetValue(modelId, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Capabilities;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 300)));
        using var request = CreateRequest(HttpMethod.Get, "models?input_modalities=image&output_modalities=text&supported_parameters=tools");
        HttpResponseMessage response;
        try
        {
            response = await SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiDesignAgentException("provider_timeout", "OpenRouter model capability validation timed out.", retryable: true);
        }

        using (response)
        {
            string payload;
            try
            {
                payload = await response.Content.ReadAsStringAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new AiDesignAgentException("provider_timeout", "OpenRouter model capability validation timed out.", retryable: true);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw MapFailure(response.StatusCode, payload);
            }

            OpenRouterModelsResponse? modelList;
            try
            {
                modelList = JsonSerializer.Deserialize<OpenRouterModelsResponse>(payload, JsonOptions);
            }
            catch (JsonException exception)
            {
                throw new AiDesignAgentException("unsupported_model_capabilities", "OpenRouter returned model metadata that Factsheet could not validate.", innerException: exception);
            }

            var model = modelList?.Data?.FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Id, modelId));
            if (model is null)
            {
                throw new AiDesignAgentException("unsupported_model_capabilities", "The configured OpenRouter model is not listed as supporting image input, text output, and tool calling.");
            }

            var input = model.Architecture?.InputModalities ?? Array.Empty<string>();
            var output = model.Architecture?.OutputModalities ?? Array.Empty<string>();
            var parameters = model.SupportedParameters ?? Array.Empty<string>();
            var outputLimitParameter = parameters.Contains("max_tokens", StringComparer.Ordinal)
                ? "max_tokens"
                : parameters.Contains("max_completion_tokens", StringComparer.Ordinal) ? "max_completion_tokens" : null;

            if (!input.Contains("text", StringComparer.OrdinalIgnoreCase)
                || !input.Contains("image", StringComparer.OrdinalIgnoreCase)
                || !output.Contains("text", StringComparer.OrdinalIgnoreCase)
                || !parameters.Contains("tools", StringComparer.Ordinal)
                || outputLimitParameter is null
                || model.ContextLength < 8_192)
            {
                throw new AiDesignAgentException("unsupported_model_capabilities", "The configured OpenRouter model must support text and image input, text output, tool calling, at least 8K context, and a bounded output-token parameter.");
            }

            var capabilities = new OpenRouterModelCapabilities(model.Id, input, output, parameters, model.ContextLength, outputLimitParameter);
            CapabilityCache[modelId] = (DateTimeOffset.UtcNow.AddMinutes(10), capabilities);
            return capabilities;
        }
    }

    public async Task<OpenRouterCompletion> StreamCompletionAsync(
        IReadOnlyList<OpenRouterMessage> messages,
        IReadOnlyList<OpenRouterToolDefinition> tools,
        OpenRouterModelCapabilities capabilities,
        int maximumOutputTokens,
        Func<string, Task> onText,
        CancellationToken cancellationToken,
        bool allowTools = true)
    {
        EnsureConfigured();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 300)));

        var requestBody = new OpenRouterChatRequest(
            options.Model!.Trim(), messages, allowTools ? tools : null, allowTools ? "auto" : "none", true,
            new OpenRouterStreamOptions(true),
            capabilities.OutputLimitParameter == "max_tokens" ? Math.Clamp(maximumOutputTokens, 256, 8_192) : null,
            capabilities.OutputLimitParameter == "max_completion_tokens" ? Math.Clamp(maximumOutputTokens, 256, 8_192) : null);
        using var request = CreateRequest(HttpMethod.Post, "chat/completions");
        request.Content = new StringContent(JsonSerializer.Serialize(requestBody, JsonOptions), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiDesignAgentException("provider_timeout", "OpenRouter did not respond before the configured timeout.", retryable: true);
        }
        catch (HttpRequestException exception)
        {
            throw new AiDesignAgentException("provider_unavailable", "OpenRouter is unavailable. Check provider connectivity and try again.", retryable: true, innerException: exception);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(timeout.Token);
                throw MapFailure(response.StatusCode, errorBody);
            }

            return await ReadStreamAsync(response, onText, timeout.Token);
        }
    }

    private async Task<OpenRouterCompletion> ReadStreamAsync(HttpResponseMessage response, Func<string, Task> onText, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var text = new StringBuilder();
        var toolCalls = new SortedDictionary<int, MutableToolCall>();
        var promptTokens = 0;
        var completionTokens = 0;
        var totalTokens = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(cancellationToken);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            var data = line[5..].Trim();
            if (data == "[DONE]") break;
            if (data.Length == 0) continue;

            try
            {
                using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 32 });
                var root = document.RootElement;
                if (root.TryGetProperty("error", out _))
                {
                    throw new AiDesignAgentException("provider_stream_error", "OpenRouter ended the generation with an error. Check the configured model, account credits and rate limits.", retryable: true);
                }

                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    promptTokens = ReadInt(usage, "prompt_tokens", promptTokens);
                    completionTokens = ReadInt(usage, "completion_tokens", completionTokens);
                    totalTokens = ReadInt(usage, "total_tokens", totalTokens);
                }

                if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                {
                    continue;
                }

                var choice = choices[0];
                if (!choice.TryGetProperty("delta", out var delta)) continue;
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    var fragment = content.GetString() ?? string.Empty;
                    if (fragment.Length > 0)
                    {
                        if (text.Length + fragment.Length > 48_000)
                        {
                            throw new AiDesignAgentException("response_limit_exceeded", "The model response exceeded the configured text limit.");
                        }

                        text.Append(fragment);
                        await onText(fragment);
                    }
                }

                if (delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in calls.EnumerateArray())
                    {
                        var index = item.TryGetProperty("index", out var indexElement) && indexElement.TryGetInt32(out var parsedIndex) ? parsedIndex : 0;
                        if (!toolCalls.TryGetValue(index, out var builder))
                        {
                            builder = new MutableToolCall();
                            toolCalls.Add(index, builder);
                        }

                        if (item.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String) builder.Id += idElement.GetString();
                        if (item.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String) builder.Type = typeElement.GetString() ?? "function";
                        if (item.TryGetProperty("function", out var function))
                        {
                            if (function.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String) builder.Name += nameElement.GetString();
                            if (function.TryGetProperty("arguments", out var argumentsElement) && argumentsElement.ValueKind == JsonValueKind.String) builder.Arguments.Append(argumentsElement.GetString());
                        }

                        if (builder.Arguments.Length > 32_000)
                        {
                            throw new AiDesignAgentException("response_limit_exceeded", "The model returned a tool call larger than the permitted limit.");
                        }
                    }
                }
            }
            catch (JsonException exception)
            {
                throw new AiDesignAgentException("invalid_provider_response", "OpenRouter returned an invalid streaming response.", retryable: true, innerException: exception);
            }
        }

        var completedCalls = toolCalls.Values.Select(builder => builder.ToCall()).ToArray();
        return new OpenRouterCompletion(text.ToString(), completedCalls, new OpenRouterUsage(promptTokens, completionTokens, totalTokens));
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(new Uri(BaseUrl), path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(method == HttpMethod.Get ? "application/json" : "text/event-stream"));
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            throw new AiDesignAgentException("provider_unavailable", "OpenRouter is unavailable. Check provider connectivity and try again.", retryable: true, innerException: exception);
        }
    }

    private void EnsureConfigured()
    {
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new AiDesignAgentException("missing_credentials", "OpenRouter is not configured. Set OPENROUTER_API_KEY and OPENROUTER_MODEL on the server.");
        }

        if (string.IsNullOrWhiteSpace(options.Model))
        {
            throw new AiDesignAgentException("missing_model", "No OpenRouter model is configured. Set OPENROUTER_MODEL on the server.");
        }
    }

    private static AiDesignAgentException MapFailure(HttpStatusCode statusCode, string body)
    {
        var safeMessage = statusCode switch
        {
            HttpStatusCode.Unauthorized => ("invalid_api_key", "OpenRouter rejected the configured API key. Check OPENROUTER_API_KEY."),
            HttpStatusCode.PaymentRequired => ("insufficient_credits", "The OpenRouter account has insufficient credits for this request."),
            HttpStatusCode.TooManyRequests => ("rate_limited", "OpenRouter rate limited this request. Wait briefly and retry."),
            HttpStatusCode.NotFound => ("unsupported_model_capabilities", "The configured OpenRouter model or operation is unavailable."),
            _ when (int)statusCode >= 500 => ("provider_unavailable", "OpenRouter is temporarily unavailable."),
            _ => ("provider_request_failed", "OpenRouter rejected the request. Verify the selected model and its capabilities.")
        };
        _ = body; // Provider response bodies may contain account or request metadata; do not return or log them.
        return new AiDesignAgentException(safeMessage.Item1, safeMessage.Item2, retryable: statusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout);
    }

    private static int ReadInt(JsonElement element, string property, int fallback) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt32(out var parsed) ? parsed : fallback;

    private sealed class MutableToolCall
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = "function";
        public string Name { get; set; } = string.Empty;
        public StringBuilder Arguments { get; } = new();

        public OpenRouterToolCall ToCall() => new(Id, Type, new OpenRouterFunctionCall(Name, Arguments.ToString()));
    }
}

public sealed record OpenRouterModelCapabilities(string ModelId, IReadOnlyList<string> InputModalities, IReadOnlyList<string> OutputModalities, IReadOnlyList<string> SupportedParameters, int ContextLength, string OutputLimitParameter);
public sealed record OpenRouterCompletion(string Text, IReadOnlyList<OpenRouterToolCall> ToolCalls, OpenRouterUsage Usage);
public sealed record OpenRouterUsage(int PromptTokens, int CompletionTokens, int TotalTokens);
public sealed record OpenRouterFunctionCall(string Name, string Arguments);
public sealed record OpenRouterToolCall(string Id, string Type, OpenRouterFunctionCall Function);
public sealed record OpenRouterToolDefinition(string Type, OpenRouterToolFunction Function);
public sealed record OpenRouterToolFunction(string Name, string Description, JsonElement Parameters);
public sealed record OpenRouterMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] JsonElement? Content,
    [property: JsonPropertyName("tool_calls"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OpenRouterToolCall>? ToolCalls = null,
    [property: JsonPropertyName("tool_call_id"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ToolCallId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null);
public sealed record OpenRouterStreamOptions([property: JsonPropertyName("include_usage")] bool IncludeUsage);
public sealed record OpenRouterChatRequest(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("messages")] IReadOnlyList<OpenRouterMessage> Messages,
    [property: JsonPropertyName("tools"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<OpenRouterToolDefinition>? Tools,
    [property: JsonPropertyName("tool_choice")] string ToolChoice,
    [property: JsonPropertyName("stream")] bool Stream,
    [property: JsonPropertyName("stream_options")] OpenRouterStreamOptions StreamOptions,
    [property: JsonPropertyName("max_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxTokens,
    [property: JsonPropertyName("max_completion_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxCompletionTokens);
public sealed record OpenRouterModelsResponse([property: JsonPropertyName("data")] IReadOnlyList<OpenRouterModelInfo>? Data);
public sealed record OpenRouterModelInfo(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("architecture")] OpenRouterModelArchitecture? Architecture,
    [property: JsonPropertyName("context_length")] int ContextLength,
    [property: JsonPropertyName("supported_parameters")] IReadOnlyList<string>? SupportedParameters);
public sealed record OpenRouterModelArchitecture(
    [property: JsonPropertyName("input_modalities")] IReadOnlyList<string>? InputModalities,
    [property: JsonPropertyName("output_modalities")] IReadOnlyList<string>? OutputModalities);
