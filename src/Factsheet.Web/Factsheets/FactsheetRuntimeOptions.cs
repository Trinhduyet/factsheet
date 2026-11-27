namespace Factsheet.Web.Factsheets;

public sealed class FactsheetRuntimeOptions
{
    public const string SectionName = "FactsheetRuntime";

    public int RenderTimeoutSeconds { get; init; } = 2;
    public int MaximumTemplateCharacters { get; init; } = 256_000;
    public int MaximumOutputCharacters { get; init; } = 1_000_000;
    public int MaximumCssCharacters { get; init; } = 150_000;
    public int MaximumBindingsCharacters { get; init; } = 64_000;
    public int MaximumChartsCharacters { get; init; } = 128_000;
    public int MaximumFinancialDatasetBytes { get; init; } = 5_000_000;
    public string HighchartsScriptPath { get; init; } = "/vendor/highcharts/highcharts.js";
    public IReadOnlyList<string> AllowedParentOrigins { get; init; } = Array.Empty<string>();
    public bool PreviewEnabled { get; init; } = true;
}

public sealed record DesignDocument(string Template, string Style, string Bindings, string Charts);

public sealed record DesignCheckpoint(string Revision, DateTimeOffset CreatedAt, string Source, string? RestoredFromRevision);

public sealed record DesignCheckpointSnapshot(DesignCheckpoint Checkpoint, DesignDocument Design);

public sealed record PublishedDesign(string Revision, DateTimeOffset PublishedAt);

public sealed record DesignSaveResult(bool Valid, IReadOnlyList<string> Errors);

public sealed class DesignValidationException(IReadOnlyList<string> errors)
    : Exception("The factsheet design is invalid.")
{
    public IReadOnlyList<string> Errors { get; } = errors;
}

public sealed class DesignNotFoundException(string companyCode)
    : Exception($"No published factsheet exists for '{companyCode}'.");

public sealed class FactsheetDataException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed record DataSourceBinding(string? Name, string? Alias, int? HistoryDays, IReadOnlyList<string?>? DatasetCodes);

public sealed record DesignBindings(IReadOnlyList<DataSourceBinding?>? Sources);

public sealed record ChartConfigDocument(IReadOnlyList<ChartDefinition?>? Charts);

public sealed record ChartDefinition(
    string? Id,
    string? Type,
    string? Title,
    string? Source,
    string? DatasetCode,
    string? DataPath,
    string? CategoryField,
    IReadOnlyList<ChartSeriesDefinition?>? Series);

public sealed record ChartSeriesDefinition(string? Name, string? ValueField, string? Metric, string? Color);

public sealed record PublishedDataset(string Code, string Version, System.Text.Json.JsonElement Data);

public sealed record ResolvedFactsheetData(
    Scriban.Runtime.ScriptObject Globals,
    IReadOnlyDictionary<string, System.Text.Json.JsonElement> Sources);
