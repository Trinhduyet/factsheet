using Factsheet.Web.Companies;
using Factsheet.Web.GraphQL;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.MarketData;

public sealed class MarketDataService(
    CompanyMarketSettingsService settingsService,
    CompanyService companyService,
    EurolandGraphQlClient graphQlClient,
    IOptions<EurolandGraphQlOptions> options)
{
    private readonly int _maximumHistoryDays = Math.Clamp(options.Value.MaxHistoryDays, 1, 366);

    public async Task<MarketValidationResult> ValidateInstrumentAsync(
        string companyCode,
        int instrumentId,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeCompanyCode(companyCode);
        if (instrumentId <= 0)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["instrumentId"] = ["InstrumentId must be a positive integer."] });
        }

        var resolution = await TryResolveInstrumentAsync(normalized, cancellationToken);
        if (resolution?.InstrumentId is { } resolvedId && resolvedId != instrumentId)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]>
            {
                ["instrumentId"] = [$"Share Graph configuration resolves {normalized} to InstrumentId {resolvedId}; the supplied ID does not match."]
            });
        }

        if (resolution is { InstrumentId: null, AvailableInstrumentIds.Count: > 0 }
            && !resolution.AvailableInstrumentIds.Contains(instrumentId))
        {
            throw new MarketDataInputException(new Dictionary<string, string[]>
            {
                ["instrumentId"] = [$"InstrumentId must be one of the configured IDs: {string.Join(", ", resolution.AvailableInstrumentIds)}."]
            });
        }

        var data = await graphQlClient.GetTickerUpdateAsync(normalized, instrumentId, cancellationToken);
        var instrument = FindInstrument(data, instrumentId);
        var identity = BuildIdentity(normalized, instrumentId, instrument);
        if (!string.IsNullOrWhiteSpace(resolution?.CompanyName))
        {
            identity = identity with { CompanyName = resolution.CompanyName };
        }

        return new MarketValidationResult(
            identity,
            BuildQuote(normalized, instrumentId, instrument),
            resolution,
            ConfigurationResolverUnavailable: resolution is null);
    }

    public async Task<MarketInstrumentResolution> ResolveInstrumentAsync(string companyCode, CancellationToken cancellationToken)
    {
        var normalized = NormalizeCompanyCode(companyCode);
        var response = await graphQlClient.GetCompanyConfigurationAsync(normalized, cancellationToken);
        var setting = response.Configuration?.Setting;
        var instruments = setting?.Instruments ?? Array.Empty<ConfiguredInstrumentDto>();
        var ids = instruments.Where(instrument => instrument.Id is > 0).Select(instrument => instrument.Id!.Value).Distinct().ToArray();
        var defaults = instruments.Where(instrument => instrument.Id is > 0 && instrument.Default == true)
            .Select(instrument => instrument.Id!.Value).Distinct().ToArray();
        int? resolvedId = ids.Length == 1 ? ids[0] : defaults.Length == 1 ? defaults[0] : null;
        var companyName = setting?.CompanyName?.FirstOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.CultureCode, "en-GB"))?.Value
            ?? setting?.CompanyName?.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Value))?.Value;

        return new MarketInstrumentResolution(normalized, companyName, resolvedId, ids, resolvedId is null);
    }

    public async Task<CompanyMarketSettings> SaveValidatedSettingsAsync(
        string companyCode,
        int instrumentId,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeCompanyCode(companyCode);
        var company = await companyService.GetAsync(normalized, cancellationToken)
            ?? throw new CompanyNotFoundException(normalized);
        var validation = await ValidateInstrumentAsync(normalized, instrumentId, cancellationToken);
        var settings = new CompanyMarketSettings(
            normalized,
            instrumentId,
            DateTimeOffset.UtcNow,
            validation.Details.CompanyName,
            validation.Details.Symbol,
            validation.Details.Isin,
            validation.Details.Market,
            validation.Details.Currency);
        await settingsService.SaveAsync(settings, cancellationToken);
        return settings;
    }

    public async Task<CompanyOnboardingResult> CreateValidatedCompanyAsync(
        string? companyCode,
        int instrumentId,
        string? description,
        CancellationToken cancellationToken)
    {
        var normalized = NormalizeCompanyCode(companyCode);
        var validation = await ValidateInstrumentAsync(normalized, instrumentId, cancellationToken);
        if (string.IsNullOrWhiteSpace(validation.Details.CompanyName))
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["companyName"] = ["GraphQL did not return a company name, so the workspace cannot be created."] });
        }

        var company = await companyService.CreateAsync(new CompanyInput(normalized, validation.Details.CompanyName, description), cancellationToken);
        var settings = new CompanyMarketSettings(
            normalized,
            instrumentId,
            DateTimeOffset.UtcNow,
            validation.Details.CompanyName,
            validation.Details.Symbol,
            validation.Details.Isin,
            validation.Details.Market,
            validation.Details.Currency);
        await settingsService.SaveAsync(settings, cancellationToken);
        return new CompanyOnboardingResult(company, settings, validation);
    }

    public async Task<MarketIdentity> GetDetailsAsync(string companyCode, CancellationToken cancellationToken) =>
        (await GetTickerAsync(companyCode, cancellationToken)).Details;

    public async Task<MarketQuote> GetQuoteAsync(string companyCode, CancellationToken cancellationToken) =>
        (await GetTickerAsync(companyCode, cancellationToken)).Quote;

    internal async Task<(MarketIdentity Details, MarketQuote Quote)> GetTickerAsync(string companyCode, CancellationToken cancellationToken)
    {
        var (normalized, settings) = await GetSettingsAsync(companyCode, cancellationToken);
        var instrument = FindInstrument(await graphQlClient.GetTickerUpdateAsync(normalized, settings.InstrumentId, cancellationToken), settings.InstrumentId);
        var identity = BuildIdentity(normalized, settings.InstrumentId, instrument);
        if (!string.IsNullOrWhiteSpace(settings.CompanyName))
            identity = identity with { CompanyName = settings.CompanyName };
        return (identity, BuildQuote(normalized, settings.InstrumentId, instrument));
    }

    public async Task<MarketHistory> GetHistoryAsync(
        string companyCode,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var (normalized, settings) = await GetSettingsAsync(companyCode, cancellationToken);
        var end = to?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var start = from?.ToUniversalTime() ?? end.AddDays(-90);
        if (start > end)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["from"] = ["The from date must be earlier than or equal to the to date."] });
        }

        if (end > DateTimeOffset.UtcNow.AddMinutes(1))
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["to"] = ["Future dates are not supported."] });
        }

        if ((end - start).TotalDays > _maximumHistoryDays)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["from"] = [$"History range cannot exceed {_maximumHistoryDays} days."] });
        }

        var variables = new ChartHistoryVariables(
            settings.InstrumentId,
            ToCurrency: null,
            FromDate: null,
            ToDate: null,
            FromDateHistory: start,
            ToDateHistory: end,
            TimeIntervalGrouping: null,
            AdjClose: false,
            IsIntraday: false);
        var response = await graphQlClient.GetChartHistoryAsync(normalized, variables, cancellationToken);
        var instrument = response.InstrumentById ?? throw new InstrumentNotFoundException(settings.InstrumentId);
        var points = instrument.Historicals?.Nodes ?? Array.Empty<HistoricalPointDto>();
        if (points.Any(point => point.InstrumentId.HasValue && point.InstrumentId.Value != settings.InstrumentId))
        {
            throw new InstrumentDataMismatchException("ChartHistory returned a point for a different InstrumentId.");
        }

        return new MarketHistory(normalized, settings.InstrumentId, start, end,
            points.Select(point => new HistoricalOhlcv(point.DateTime, point.Open, point.High, point.Low, point.Close, point.Volume)).ToArray());
    }

    private async Task<(string Code, CompanyMarketSettings Settings)> GetSettingsAsync(string companyCode, CancellationToken cancellationToken)
    {
        var normalized = NormalizeCompanyCode(companyCode);
        if (await companyService.GetAsync(normalized, cancellationToken) is null)
        {
            throw new CompanyNotFoundException(normalized);
        }

        var settings = await settingsService.GetAsync(normalized, cancellationToken)
            ?? throw new MarketSettingsMissingException(normalized);
        return (normalized, settings);
    }

    private async Task<MarketInstrumentResolution?> TryResolveInstrumentAsync(string normalizedCode, CancellationToken cancellationToken)
    {
        try
        {
            return await ResolveInstrumentAsync(normalizedCode, cancellationToken);
        }
        catch (GraphQlException)
        {
            // Manual InstrumentId validation remains available if the optional configuration resolver is unreachable.
            return null;
        }
    }

    private static string NormalizeCompanyCode(string? companyCode)
    {
        if (!CompanyCode.TryNormalize(companyCode, out var normalized))
        {
            throw new MarketDataInputException(CompanyCode.ValidationErrors(companyCode));
        }

        return normalized;
    }

    private static TickerInstrumentDto FindInstrument(TickerUpdateData data, int expectedId)
    {
        var instrument = data.InstrumentByIds?.SingleOrDefault(item => item.Id == expectedId)
            ?? throw new InstrumentNotFoundException(expectedId);
        if (instrument.Id != expectedId)
        {
            throw new InstrumentDataMismatchException($"TickerUpdate returned InstrumentId {instrument.Id}, expected {expectedId}.");
        }

        return instrument;
    }

    private static MarketIdentity BuildIdentity(string companyCode, int instrumentId, TickerInstrumentDto instrument) =>
        new(companyCode, instrument.ShareName, instrument.ShareName, instrumentId, instrument.Symbol, instrument.Isin,
            MarketName(instrument),
            instrument.Currency?.Code, NumberOfShares: null, instrument.CurrentPrice?.Date);

    private static MarketQuote BuildQuote(string companyCode, int instrumentId, TickerInstrumentDto instrument)
    {
        var price = instrument.CurrentPrice;
        var ticker = price?.TickerData;
        return new MarketQuote(companyCode, instrumentId, instrument.Symbol, instrument.Isin,
            MarketName(instrument),
            instrument.Currency?.Code, ticker?.Last, ticker?.PrevClose, ticker?.Change,
            ticker?.ChangePercentage, price?.Volume, price?.Open, price?.High, price?.Low, price?.OfficialClose,
            price?.Date, price?.OfficialCloseDate);
    }

    private static string? MarketName(TickerInstrumentDto instrument)
    {
        var value = instrument.Market?.Translation?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

public sealed class CompanyNotFoundException(string companyCode)
    : Exception($"Company '{companyCode}' does not exist.");
