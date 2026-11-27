using System.Text.Json;

namespace Factsheet.Web.GraphQL;

public sealed record GraphQlRequest<TVariables>(string OperationName, string Query, TVariables Variables);
public sealed record GraphQlQueryRequest(string Query);

public sealed record GraphQlEnvelope<TData>(TData? Data, IReadOnlyList<GraphQlError>? Errors);

public sealed record GraphQlError(string Message, JsonElement? Path, JsonElement? Extensions);

public sealed record TickerUpdateVariables(
    IReadOnlyList<int> Ids,
    bool? AdjClose,
    string? ToCurrency,
    IReadOnlyList<int> AdditionalRealtimeIds);

public sealed record ChartHistoryVariables(
    int Id,
    string? ToCurrency,
    DateTimeOffset? FromDate,
    DateTimeOffset? ToDate,
    DateTimeOffset? FromDateHistory,
    DateTimeOffset? ToDateHistory,
    int? TimeIntervalGrouping,
    bool? AdjClose,
    bool IsIntraday);

public sealed record TickerUpdateData(
    IReadOnlyList<TickerInstrumentDto>? InstrumentByIds,
    IReadOnlyList<AdditionalRealtimeDto>? AdditionalRealtime);

public sealed record AdditionalRealtimeDto(int? Id, CurrentPriceDto? CurrentPrice);

public sealed record TickerInstrumentDto(
    string? ShareName,
    int? Id,
    string? Symbol,
    string? Isin,
    MarketDto? Market,
    CurrencyDto? Currency,
    CurrentPriceDto? CurrentPrice,
    PerformanceDto? FiftyTwoWeeks,
    HistoricalDatesDto? Historicals,
    HistoricalDatesDto? RecentTradingDates);

public sealed record MarketDto(
    MarketTranslationDto? Translation,
    string? TimezoneName,
    MarketStatusDto? Status,
    string? CloseTimeLocal,
    string? OpenTimeLocal,
    MarketTimezoneDto? Timezone,
    string? Abbreviation);

public sealed record MarketTranslationDto(string? CultureName, string? Value);

public sealed record MarketStatusDto(bool? IsOpened, int? RemainingTime);

public sealed record MarketTimezoneDto(string? NameIana);

public sealed record CurrencyDto(string? Code, string? Name, string? Symbol);

public sealed record CurrentPriceDto(
    decimal? Open,
    DateTimeOffset? Date,
    decimal? Bid,
    decimal? Ask,
    decimal? High,
    decimal? Low,
    decimal? Volume,
    decimal? OfficialClose,
    DateTimeOffset? OfficialCloseDate,
    TickerValuesDto? TickerData);

public sealed record TickerValuesDto(decimal? Last, decimal? Change, decimal? ChangePercentage, decimal? PrevClose);

public sealed record PerformanceDto(decimal? Highest);

public sealed record HistoricalDatesDto(IReadOnlyList<HistoricalDateDto>? Nodes);

public sealed record HistoricalDateDto(DateTimeOffset? DateTime);

public sealed record ChartHistoryData(InstrumentHistoryDto? InstrumentById);

public sealed record InstrumentHistoryDto(HistoricalResponseDto? Historicals, HistoricalResponseDto? Intraday);

public sealed record HistoricalResponseDto(IReadOnlyList<HistoricalPointDto>? Nodes);

public sealed record HistoricalPointDto(
    decimal? Close,
    DateTimeOffset? DateTime,
    decimal? High,
    decimal? Low,
    decimal? Open,
    decimal? Volume,
    int? InstrumentId);

public sealed record CompanyConfigurationData(CompanyConfigurationDto? Configuration);

public sealed record CompanyConfigurationDto(CompanySettingDto? Setting);

public sealed record CompanySettingDto(
    IReadOnlyList<CompanyNameTranslationDto>? CompanyName,
    IReadOnlyList<ConfiguredInstrumentDto>? Instruments);

public sealed record CompanyNameTranslationDto(string? CultureCode, string? Value);

public sealed record ConfiguredInstrumentDto(int? Id, bool? Default);
