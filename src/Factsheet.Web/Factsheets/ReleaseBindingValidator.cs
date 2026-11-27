using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.Factsheets;

public sealed class ReleaseBindingValidator(
    PublishedDatasetStore datasets,
    BindingsValidator bindingsValidator,
    ChartConfigValidator chartValidator,
    IOptions<FactsheetRuntimeOptions> options)
{
    public async Task<DesignBindings> ValidateAsync(
        string companyCode, DesignDocument design, IReadOnlyDictionary<string, string> versions,
        string? changedDataset, string? previousDatasetVersion, CancellationToken cancellationToken)
    {
        var (bindings, bindingErrors) = bindingsValidator.Validate(design.Bindings);
        if (bindings is null) throw new DesignValidationException(bindingErrors);
        var (charts, chartErrors) = chartValidator.Validate(design.Charts, bindings);
        if (charts is null) throw new DesignValidationException(chartErrors);

        var boundData = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        long size = 0;
        foreach (var code in bindings.Sources!.SelectMany(source => source!.DatasetCodes ?? []))
        {
            if (!versions.TryGetValue(code!, out var version))
                throw new ReleaseCompatibilityException($"Publish dataset '{code}' before activating this design, or remove its binding.");

            var dataset = await datasets.GetVersionAsync(companyCode, code!, version, cancellationToken)
                ?? throw new ReleaseCompatibilityException($"Dataset '{code}' version '{version}' is missing.");
            size += Encoding.UTF8.GetByteCount(dataset.Data.GetRawText());
            if (size > options.Value.MaximumFinancialDatasetBytes)
                throw new ReleaseCompatibilityException("The bound financial datasets exceed the combined render size limit.");
            boundData.Add(code!, dataset.Data);
        }

        foreach (var chart in charts.Charts!.Where(chart => chart!.Source == "financial.datasets"))
            ValidateChart(chart!, boundData[chart!.DatasetCode!], cancellationToken);

        if (changedDataset is not null && previousDatasetVersion is not null && boundData.TryGetValue(changedDataset, out var changed))
        {
            var previous = await datasets.GetVersionAsync(companyCode, changedDataset, previousDatasetVersion, cancellationToken);
            if (previous is null)
                throw new ReleaseCompatibilityException($"The active version of dataset '{changedDataset}' is missing.");

            var required = Shape.Read(previous.Data, cancellationToken);
            var proposed = Shape.Read(changed, cancellationToken);
            var incompatiblePath = required.FindIncompatibility(proposed, "$");
            if (incompatiblePath is not null)
                throw new ReleaseCompatibilityException($"Dataset '{changedDataset}' changed or removed the active field {incompatiblePath}.");
        }

        return bindings;
    }

    private static void ValidateChart(ChartDefinition chart, JsonElement root, CancellationToken cancellationToken)
    {
        if (!TryPath(root, chart.DataPath, out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ReleaseCompatibilityException($"Chart '{chart.Id}' needs an array at '{chart.DataPath ?? "$"}' in dataset '{chart.DatasetCode}'.");

        var index = 0;
        foreach (var row in rows.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            index++;
            if (!TryPath(row, chart.CategoryField, out var category)
                || category.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                throw new ReleaseCompatibilityException($"Chart '{chart.Id}' needs a scalar category '{chart.CategoryField}' in row {index}.");

            foreach (var series in chart.Series!)
            {
                if (!TryPath(row, series!.ValueField, out var value) || !IsNumericOrNull(value))
                    throw new ReleaseCompatibilityException($"Chart '{chart.Id}' needs a numeric or null '{series.ValueField}' in row {index}.");
            }
        }
    }

    private static bool TryPath(JsonElement root, string? path, out JsonElement value)
    {
        value = root;
        if (string.IsNullOrWhiteSpace(path)) return true;
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(segment, out var child)) return false;
            value = child;
        }
        return true;
    }

    private static bool IsNumericOrNull(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Number) return true;
        return value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && double.IsFinite(number);
    }

    private sealed class Shape
    {
        private readonly HashSet<JsonValueKind> _kinds = [];
        private readonly Dictionary<string, Shape> _properties = new(StringComparer.Ordinal);
        private Shape? _items;

        public static Shape Read(JsonElement value, CancellationToken cancellationToken)
        {
            var shape = new Shape();
            shape.Add(value, cancellationToken);
            return shape;
        }

        private void Add(JsonElement value, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value.ValueKind is JsonValueKind.Null) return;
            _kinds.Add(value.ValueKind == JsonValueKind.False ? JsonValueKind.True : value.ValueKind);

            if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in value.EnumerateObject())
                {
                    if (!_properties.TryGetValue(property.Name, out var shape))
                        _properties.Add(property.Name, shape = new Shape());
                    shape.Add(property.Value, cancellationToken);
                }
            }
            else if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray())
                    (_items ??= new Shape()).Add(item, cancellationToken);
            }
        }

        public string? FindIncompatibility(Shape proposed, string path)
        {
            if (_kinds.Count > 0 && !proposed._kinds.IsSubsetOf(_kinds)) return path;
            foreach (var (property, required) in _properties)
            {
                var fieldPath = $"{path}.{property}";
                if (!proposed._properties.TryGetValue(property, out var candidate)) return fieldPath;
                var nested = required.FindIncompatibility(candidate, fieldPath);
                if (nested is not null) return nested;
            }
            return _items is null ? null : proposed._items is null ? $"{path}[]" : _items.FindIncompatibility(proposed._items, $"{path}[]");
        }
    }
}

public sealed class ReleaseCompatibilityException(string message) : Exception(message);
