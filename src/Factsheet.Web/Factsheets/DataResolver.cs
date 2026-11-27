using System.Text.Json;
using System.Text;
using Factsheet.Web.Companies;
using Factsheet.Web.MarketData;
using Scriban.Runtime;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.Factsheets;

public sealed class DataResolver(
    DataSourceRegistry registry,
    CompanyService companies,
    MarketDataService marketData,
    PublishedDatasetStore datasets,
    CompanyContentService companyContent,
    IOptions<FactsheetRuntimeOptions> options)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly int _maximumFinancialPayloadBytes = options.Value.MaximumFinancialDatasetBytes;

    public async Task<ResolvedFactsheetData> ResolveAsync(string companyCode, DesignBindings bindings,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? datasetVersions = null, bool fetchMarket = true)
    {
        if (!CompanyCode.TryNormalize(companyCode, out var normalized))
        {
            throw new CompanyInputException(CompanyCode.ValidationErrors(companyCode));
        }

        var profile = await companies.GetAsync(normalized, cancellationToken)
            ?? throw new CompanyNotFoundException(normalized);
        var globals = new ScriptObject();
        var sources = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var binding in bindings.Sources ?? Array.Empty<DataSourceBinding>())
        {
            if (binding is null)
            {
                throw new FactsheetDataException("The data source binding is invalid.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            JsonElement safeValue;
            var sourceName = binding.Name ?? string.Empty;
            if (!registry.TryResolve(sourceName, out var sourceKind))
            {
                throw new FactsheetDataException($"Data source '{sourceName}' is not registered.");
            }

            switch (sourceKind)
            {
                case FactsheetDataSourceKind.CompanyProfile:
                    safeValue = ToJson(new
                    {
                        available = true,
                        profile.CompanyCode, profile.Name, profile.Description,
                        data = new { profile.CompanyCode, profile.Name, profile.Description, profile.CreatedAt, profile.UpdatedAt },
                        error = (string?)null
                    });
                    break;
                case FactsheetDataSourceKind.CompanyContent:
                    safeValue = ToJson(new { available = true, data = await companyContent.GetAsync(normalized, cancellationToken), error = (string?)null });
                    break;
                case FactsheetDataSourceKind.MarketQuote:
                    safeValue = fetchMarket ? await ResolveQuoteAsync(normalized, cancellationToken)
                        : ToJson(new { available = false, data = FactsheetQuote.Empty, error = "Market data is unavailable during publication validation." });
                    break;
                case FactsheetDataSourceKind.MarketHistory:
                    safeValue = fetchMarket ? await ResolveHistoryAsync(normalized, binding.HistoryDays ?? 90, cancellationToken)
                        : EmptyHistory(normalized, "Market data is unavailable during publication validation.");
                    break;
                case FactsheetDataSourceKind.FinancialDatasets:
                    safeValue = await ResolveDatasetsAsync(normalized, (binding.DatasetCodes ?? Array.Empty<string?>()).Where(code => code is not null).Cast<string>().ToArray(), datasetVersions, cancellationToken);
                    break;
                default:
                    throw new FactsheetDataException($"Data source '{sourceName}' is not supported.");
            }

            sources[sourceName] = safeValue;
            globals[binding.Alias ?? string.Empty] = ToScriptValue(safeValue);
        }

        return new ResolvedFactsheetData(globals, sources);
    }

    private async Task<JsonElement> ResolveQuoteAsync(string companyCode, CancellationToken cancellationToken)
    {
        try
        {
            var (details, quote) = await marketData.GetTickerAsync(companyCode, cancellationToken);
            var data = new FactsheetQuote(
                details.CompanyName,
                details.InstrumentId,
                details.Symbol,
                details.Isin,
                details.Market,
                quote.Currency ?? details.Currency,
                details.NumberOfShares,
                quote.SharePrice,
                quote.PreviousClose,
                quote.Change,
                quote.ChangePercentage,
                quote.Volume,
                quote.Open,
                quote.High,
                quote.Low,
                quote.OfficialClose,
                details.DataTimestamp,
                quote.DataTimestamp,
                quote.OfficialCloseTimestamp);
            return ToJson(new { available = true, data, error = (string?)null });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is GraphQlException or MarketDataInputException or MarketSettingsMissingException or CompanyNotFoundException)
        {
            return ToJson(new { available = false, data = FactsheetQuote.Empty, error = SafeMarketError(exception) });
        }
    }

    private async Task<JsonElement> ResolveHistoryAsync(string companyCode, int days, CancellationToken cancellationToken)
    {
        var to = DateTimeOffset.UtcNow;
        try
        {
            var history = await marketData.GetHistoryAsync(companyCode, to.AddDays(-days), to, cancellationToken);
            return ToJson(new { available = true, data = history, error = (string?)null });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is GraphQlException or MarketDataInputException or MarketSettingsMissingException or CompanyNotFoundException)
        {
            return EmptyHistory(companyCode, SafeMarketError(exception));
        }
    }

    private static JsonElement EmptyHistory(string companyCode, string error) => ToJson(new
    {
        available = false,
        data = new { CompanyCode = companyCode, InstrumentId = (int?)null, From = (DateTimeOffset?)null, To = (DateTimeOffset?)null, Points = Array.Empty<HistoricalOhlcv>() },
        error
    });

    private async Task<JsonElement> ResolveDatasetsAsync(string companyCode, IReadOnlyList<string> datasetCodes,
        IReadOnlyDictionary<string, string>? datasetVersions, CancellationToken cancellationToken)
    {
        var output = new Dictionary<string, object?>(StringComparer.Ordinal);
        var totalBytes = 0;
        foreach (var code in datasetCodes)
        {
            PublishedDataset? dataset = null;
            if (datasetVersions is null)
                dataset = await datasets.GetAsync(companyCode, code, cancellationToken);
            else if (datasetVersions.TryGetValue(code, out var version))
                dataset = await datasets.GetVersionAsync(companyCode, code, version, cancellationToken)
                    ?? throw new FactsheetDataException($"Published dataset '{code}' version '{version}' is missing.");
            if (dataset is not null)
            {
                totalBytes += Encoding.UTF8.GetByteCount(dataset.Data.GetRawText());
                if (totalBytes > _maximumFinancialPayloadBytes)
                {
                    throw new FactsheetDataException("The published financial datasets exceed the combined render size limit.");
                }
            }

            output[code] = dataset is null
                ? new { available = false, version = (string?)null, data = (object?)null }
                : new { available = true, version = dataset.Version, data = dataset.Data };
        }

        return ToJson(new { available = true, datasets = output, error = (string?)null });
    }

    private static string SafeMarketError(Exception exception) => exception switch
    {
        MarketSettingsMissingException => "Market data is not configured for this company.",
        InstrumentNotFoundException => "The configured instrument was not returned by the market data provider.",
        GraphQlTimeoutException => "The market data provider timed out.",
        GraphQlResponseException => "The market data provider returned a GraphQL error.",
        _ => "Market data is currently unavailable."
    };

    private static JsonElement ToJson<T>(T value) => JsonSerializer.SerializeToElement(value, JsonOptions);

    private static object? ToScriptValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ToScriptObject(element),
        JsonValueKind.Array => ToScriptArray(element),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number when element.TryGetInt64(out var integer) => integer,
        JsonValueKind.Number when element.TryGetDecimal(out var amount) => amount,
        JsonValueKind.Number => throw new FactsheetDataException("A data value exceeds the supported numeric range."),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => null
    };

    private static ScriptObject ToScriptObject(JsonElement element)
    {
        var result = new ScriptObject();
        foreach (var property in element.EnumerateObject())
        {
            result[property.Name] = ToScriptValue(property.Value);
        }

        return result;
    }

    private static ScriptArray ToScriptArray(JsonElement element)
    {
        var result = new ScriptArray();
        foreach (var item in element.EnumerateArray())
        {
            result.Add(ToScriptValue(item));
        }

        return result;
    }

    private sealed record FactsheetQuote(
        string? CompanyName,
        int? InstrumentId,
        string? Symbol,
        string? Isin,
        string? Market,
        string? Currency,
        decimal? NumberOfShares,
        decimal? SharePrice,
        decimal? PreviousClose,
        decimal? Change,
        decimal? ChangePercentage,
        decimal? Volume,
        decimal? Open,
        decimal? High,
        decimal? Low,
        decimal? OfficialClose,
        DateTimeOffset? CompanyDataTimestamp,
        DateTimeOffset? QuoteDataTimestamp,
        DateTimeOffset? OfficialCloseTimestamp)
    {
        public static FactsheetQuote Empty { get; } = new(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
    }
}
