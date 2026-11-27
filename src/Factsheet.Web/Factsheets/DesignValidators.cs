using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;
using Scriban;

namespace Factsheet.Web.Factsheets;

public sealed class TemplateValidator(IOptions<FactsheetRuntimeOptions> options)
{
    private readonly FactsheetRuntimeOptions _options = options.Value;
    private static readonly Regex ScriptTag = new("<\\s*script\\b|\\bon[a-z]+\\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TemplateTag = new("\\{\\{", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public IReadOnlyList<string> Validate(string? templateText)
    {
        var errors = new List<string>();
        if (templateText is null)
        {
            return ["template.scriban is required."];
        }

        if (templateText.Length > _options.MaximumTemplateCharacters)
        {
            errors.Add($"template.scriban exceeds {_options.MaximumTemplateCharacters} characters.");
        }

        if (TemplateTag.Matches(templateText).Count > 10_000)
        {
            errors.Add("template.scriban exceeds the 10,000 tag complexity limit.");
        }

        if (ScriptTag.IsMatch(templateText))
        {
            errors.Add("Templates cannot contain JavaScript, script elements, or inline event handlers.");
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        var parsed = Template.Parse(templateText, "template.scriban");
        if (parsed.HasErrors)
        {
            errors.AddRange(parsed.Messages.Select(message => message.ToString()));
        }

        return errors;
    }
}

public sealed class CssValidator(IOptions<FactsheetRuntimeOptions> options)
{
    private readonly int _maximumLength = options.Value.MaximumCssCharacters;
    private static readonly Regex Comments = new("/\\*[\\s\\S]*?\\*/", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Dangerous = new(
        "@\\s*(import|namespace|font-face|charset)\\b|url\\s*\\(|expression\\s*\\(|javascript\\s*:|vbscript\\s*:|behavior\\s*:|-moz-binding|\\\\",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public IReadOnlyList<string> Validate(string? css)
    {
        if (css is null)
        {
            return ["style.css is required."];
        }

        if (css.Length > _maximumLength)
        {
            return [$"style.css exceeds {_maximumLength} characters."];
        }

        var commentStart = css.IndexOf("/*", StringComparison.Ordinal);
        var commentEnd = css.IndexOf("*/", StringComparison.Ordinal);
        if (commentStart >= 0 && (commentEnd < commentStart || css.IndexOf("/*", commentStart + 2, StringComparison.Ordinal) >= 0 && css.LastIndexOf("*/", StringComparison.Ordinal) < css.LastIndexOf("/*", StringComparison.Ordinal)))
        {
            return ["style.css contains an unterminated comment."];
        }

        var normalized = Comments.Replace(css, string.Empty);
        if (Dangerous.IsMatch(normalized) || css.Contains("</style", StringComparison.OrdinalIgnoreCase) || normalized.Contains('\0'))
        {
            return ["style.css contains a blocked resource, executable construct, or HTML terminator."];
        }

        var braces = 0;
        var parentheses = 0;
        char quote = '\0';
        foreach (var character in normalized)
        {
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (character is '\'' or '"')
            {
                quote = character;
                continue;
            }

            switch (character)
            {
                case '{': braces++; break;
                case '}': braces--; break;
                case '(': parentheses++; break;
                case ')': parentheses--; break;
            }

            if (braces < 0 || parentheses < 0)
            {
                return ["style.css has unbalanced braces or parentheses."];
            }
        }

        return quote == '\0' && braces == 0 && parentheses == 0
            ? Array.Empty<string>()
            : ["style.css has an unterminated string or unbalanced braces/parentheses."];
    }
}

public sealed class BindingsValidator(IOptions<FactsheetRuntimeOptions> options)
{
    private static readonly Regex AliasPattern = new("^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex DatasetCodePattern = new(@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly int _maximumLength = options.Value.MaximumBindingsCharacters;

    public (DesignBindings? Bindings, IReadOnlyList<string> Errors) Validate(string? json)
    {
        var errors = new List<string>();
        if (json is null || json.Length > _maximumLength)
        {
            return (null, [json is null ? "bindings.json is required." : $"bindings.json exceeds {_maximumLength} characters."]);
        }

        DesignBindings? bindings;
        try
        {
            bindings = JsonSerializer.Deserialize<DesignBindings>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            return (null, [$"bindings.json is invalid JSON: {exception.Message}"]);
        }

        var sources = bindings?.Sources;
        if (sources is null || sources.Count == 0 || sources.Count > 10)
        {
            return (null, ["bindings.json must declare between 1 and 10 data sources."]);
        }

        var aliases = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            if (source is null)
            {
                errors.Add("bindings.json cannot contain null source entries.");
                continue;
            }

            if (source.Name is null || !DataSourceRegistry.IsRegistered(source.Name))
            {
                errors.Add($"Data source '{source.Name}' is not in the controlled registry.");
            }

            if (source.Alias is null || !AliasPattern.IsMatch(source.Alias) || !aliases.Add(source.Alias))
            {
                errors.Add($"Data source alias '{source.Alias}' is invalid or duplicated.");
            }

            if (source.Name is not null && !names.Add(source.Name))
            {
                errors.Add($"Data source '{source.Name}' can only be declared once.");
            }

            if (source.Name == "market.history" && source.HistoryDays is { } days && days is < 1 or > 366)
            {
                errors.Add("market.history days must be between 1 and 366.");
            }

            if (source.Name != "market.history" && source.HistoryDays.HasValue)
            {
                errors.Add($"Data source '{source.Name}' does not accept historyDays.");
            }

            if (source.Name == "financial.datasets")
            {
                if (source.DatasetCodes is null || source.DatasetCodes.Count is < 1 or > 50)
                {
                    errors.Add("financial.datasets must list between 1 and 50 published dataset codes.");
                }
                else if (source.DatasetCodes.Any(code => !IsDatasetCode(code))
                    || source.DatasetCodes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != source.DatasetCodes.Count)
                {
                    errors.Add("financial.datasets codes must be unique path-safe identifiers.");
                }
            }
            else if (source.DatasetCodes is not null)
            {
                errors.Add($"Data source '{source.Name}' does not accept datasetCodes.");
            }
        }

        return (errors.Count == 0 ? bindings : null, errors);
    }

    public static bool IsDatasetCode(string? code) => code is not null && DatasetCodePattern.IsMatch(code) && StoragePath.IsSafeSegment(code);
}

public sealed class ChartConfigValidator(IOptions<FactsheetRuntimeOptions> options)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private static readonly Regex Identifier = new("^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex FieldPath = new("^[A-Za-z][A-Za-z0-9_.-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Color = new("^#[0-9A-Fa-f]{3,8}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly HashSet<string> ChartTypes = new(StringComparer.Ordinal) { "line", "area", "column", "bar", "donut" };
    private static readonly HashSet<string> Metrics = new(StringComparer.Ordinal)
    {
        "marketPrice", "marketVolume", "revenue", "profit", "eps", "assets", "shareholders", "custom"
    };
    private readonly int _maximumLength = options.Value.MaximumChartsCharacters;

    public (ChartConfigDocument? Charts, IReadOnlyList<string> Errors) Validate(string? json, DesignBindings bindings)
    {
        var errors = new List<string>();
        if (json is null || json.Length > _maximumLength)
        {
            return (null, [json is null ? "charts.json is required." : $"charts.json exceeds {_maximumLength} characters."]);
        }

        ChartConfigDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ChartConfigDocument>(json, JsonOptions);
        }
        catch (JsonException exception)
        {
            return (null, [$"charts.json is invalid JSON: {exception.Message}"]);
        }

        var charts = document?.Charts;
        if (charts is null || charts.Count > 32)
        {
            return (null, ["charts.json must contain at most 32 charts."]);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chart in charts)
        {
            if (chart is null)
            {
                errors.Add("charts.json cannot contain null chart entries.");
                continue;
            }

            if (chart.Id is null || !Identifier.IsMatch(chart.Id) || !ids.Add(chart.Id))
            {
                errors.Add($"Chart ID '{chart.Id}' is invalid or duplicated.");
            }

            if (chart.Type is null || !ChartTypes.Contains(chart.Type))
            {
                errors.Add($"Chart '{chart.Id}' must use line, area, column, bar, or donut.");
            }

            if (string.IsNullOrWhiteSpace(chart.Title) || chart.Title.Length > 120)
            {
                errors.Add($"Chart '{chart.Id}' title is required and limited to 120 characters.");
            }

            if (chart.Source is not ("market.history" or "financial.datasets"))
            {
                errors.Add($"Chart '{chart.Id}' source must be market.history or financial.datasets.");
            }
            else if (!bindings.Sources!.Any(source => source?.Name == chart.Source))
            {
                errors.Add($"Chart '{chart.Id}' references a data source that is not enabled in bindings.json.");
            }

            if (chart.Source == "financial.datasets")
            {
                var financial = bindings.Sources!.FirstOrDefault(source => source?.Name == "financial.datasets");
                if (string.IsNullOrWhiteSpace(chart.DatasetCode) || financial?.DatasetCodes?.Contains(chart.DatasetCode, StringComparer.Ordinal) != true)
                {
                    errors.Add($"Chart '{chart.Id}' must reference a dataset code enabled in bindings.json.");
                }
            }
            else if (chart.DatasetCode is not null)
            {
                errors.Add($"Chart '{chart.Id}' cannot set datasetCode for market.history.");
            }

            if (!string.IsNullOrWhiteSpace(chart.DataPath) && !FieldPath.IsMatch(chart.DataPath))
            {
                errors.Add($"Chart '{chart.Id}' dataPath is invalid.");
            }

            if (string.IsNullOrWhiteSpace(chart.CategoryField) || !FieldPath.IsMatch(chart.CategoryField))
            {
                errors.Add($"Chart '{chart.Id}' categoryField is invalid.");
            }

            if (chart.Series is null || chart.Series.Count is < 1 or > 12)
            {
                errors.Add($"Chart '{chart.Id}' must define between 1 and 12 series.");
                continue;
            }

            foreach (var series in chart.Series)
            {
                if (series is null)
                {
                    errors.Add($"Chart '{chart.Id}' cannot contain null series entries.");
                    continue;
                }
                if (string.IsNullOrWhiteSpace(series.Name) || series.Name.Length > 80 || string.IsNullOrWhiteSpace(series.ValueField) || !FieldPath.IsMatch(series.ValueField))
                {
                    errors.Add($"Chart '{chart.Id}' contains an invalid series name or valueField.");
                }

                if (series.Metric is not null && !Metrics.Contains(series.Metric))
                {
                    errors.Add($"Chart '{chart.Id}' uses an unsupported metric '{series.Metric}'.");
                }

                if (series.Color is not null && !Color.IsMatch(series.Color))
                {
                    errors.Add($"Chart '{chart.Id}' series colors must use hexadecimal notation.");
                }

                if (series.Metric is "marketPrice" or "marketVolume" && chart.Source != "market.history")
                {
                    errors.Add($"Chart '{chart.Id}' market metrics require market.history.");
                }

                if (series.Metric is "revenue" or "profit" or "eps" or "assets" or "shareholders" && chart.Source != "financial.datasets")
                {
                    errors.Add($"Chart '{chart.Id}' financial metrics require financial.datasets.");
                }
            }
        }

        return (errors.Count == 0 ? document : null, errors);
    }

    public static bool IsIdentifier(string value) => Identifier.IsMatch(value);
}
