using Factsheet.Web.Companies;

namespace Factsheet.Web.MarketData;

public sealed record CompanyMarketSettings(
    string CompanyCode,
    int InstrumentId,
    DateTimeOffset ValidatedAt,
    string? CompanyName,
    string? Symbol,
    string? Isin,
    string? Market,
    string? Currency);

public sealed record MarketValidationRequest(string? CompanyCode, int? InstrumentId);
public sealed record MarketInstrumentResolutionRequest(string? CompanyCode);
public sealed record CompanyOnboardingRequest(string? CompanyCode, int? InstrumentId, string? Description);

public sealed record MarketIdentity(
    string CompanyCode,
    string? CompanyName,
    string? ShareName,
    int InstrumentId,
    string? Symbol,
    string? Isin,
    string? Market,
    string? Currency,
    decimal? NumberOfShares,
    DateTimeOffset? DataTimestamp);

public sealed record MarketQuote(
    string CompanyCode,
    int InstrumentId,
    string? Symbol,
    string? Isin,
    string? Market,
    string? Currency,
    decimal? SharePrice,
    decimal? PreviousClose,
    decimal? Change,
    decimal? ChangePercentage,
    decimal? Volume,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? OfficialClose,
    DateTimeOffset? DataTimestamp,
    DateTimeOffset? OfficialCloseTimestamp);

public sealed record HistoricalOhlcv(
    DateTimeOffset? Timestamp,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? Close,
    decimal? Volume);

public sealed record MarketHistory(
    string CompanyCode,
    int InstrumentId,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<HistoricalOhlcv> Points);

public sealed record MarketValidationResult(
    MarketIdentity Details,
    MarketQuote Quote,
    MarketInstrumentResolution? Resolution,
    bool ConfigurationResolverUnavailable);
public sealed record MarketInstrumentResolution(
    string CompanyCode,
    string? CompanyName,
    int? InstrumentId,
    IReadOnlyList<int> AvailableInstrumentIds,
    bool RequiresManualSelection);
public sealed record CompanyOnboardingResult(CompanyRecord Company, CompanyMarketSettings MarketSettings, MarketValidationResult Validation);

public sealed class MarketDataInputException(Dictionary<string, string[]> errors)
    : Exception("Market data input is invalid.")
{
    public Dictionary<string, string[]> Errors { get; } = errors;
}

public sealed class MarketSettingsMissingException(string companyCode)
    : Exception($"Company '{companyCode}' has no validated InstrumentId. Add one in company settings.");
