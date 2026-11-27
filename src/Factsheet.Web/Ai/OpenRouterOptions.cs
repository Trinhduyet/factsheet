namespace Factsheet.Web.Ai;

public sealed class OpenRouterOptions
{
    public const string SectionName = "OpenRouter";

    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    public int TimeoutSeconds { get; set; } = 120;
    public int MaximumOutputTokens { get; set; } = 3_072;
    public int MaximumTotalTokens { get; set; } = 12_000;
    public int MaximumIterations { get; set; } = 6;
    public int MaximumToolCalls { get; set; } = 20;
    public int MaximumDurationSeconds { get; set; } = 180;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ApiKey) && !string.IsNullOrWhiteSpace(Model);
}

public sealed class AiDesignAgentException(string code, string message, bool retryable = false, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
}
