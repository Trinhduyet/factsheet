using System.Net;
using System.Text;
using System.Text.Json;
using Factsheet.Web.Companies;
using Factsheet.Web.GraphQL;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace Factsheet.Web.Tests;

public sealed class MarketDataTests
{
    [Fact]
    [Trait("Category", "Mock")]
    public async Task TickerUpdate_posts_source_document_and_typed_variables_without_s()
    {
        var handler = new RecordingHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent(RecordedTickerResponse(32864, "CARL A", 1120m))
        });
        using var http = new HttpClient(handler);
        var client = new EurolandGraphQlClient(
            http,
            Options.Create(new EurolandGraphQlOptions { Endpoint = "https://dev.vn.euroland.com/tools/apigateway/graphql?s=discard-me" }),
            new GraphQlDocumentCatalog());

        var result = await client.GetTickerUpdateAsync("DK-CBG", 32864, CancellationToken.None);

        Assert.Equal(32864, result.InstrumentByIds?.Single().Id);
        Assert.Equal("CARL A", result.InstrumentByIds?.Single().Symbol);
        Assert.Equal("1120", result.InstrumentByIds?.Single().CurrentPrice?.TickerData?.Last?.ToString());
        Assert.Null(result.InstrumentByIds?.Single().CurrentPrice?.Open);
        Assert.Equal(0m, result.InstrumentByIds?.Single().CurrentPrice?.Volume);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Contains("name=TickerUpdate", handler.RequestUri!.Query);
        Assert.DoesNotContain("s=", handler.RequestUri.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cookie", handler.RequestText!, StringComparison.OrdinalIgnoreCase);
        using var body = JsonDocument.Parse(handler.RequestText!);
        Assert.Equal("TickerUpdate", body.RootElement.GetProperty("operationName").GetString());
        Assert.Equal(32864, body.RootElement.GetProperty("variables").GetProperty("ids")[0].GetInt32());
        Assert.Contains("query TickerUpdate", body.RootElement.GetProperty("query").GetString());
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task ShareGraph_configuration_resolves_company_code_to_its_configured_instrument()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent(RecordedConfigurationResponse(32864, "CARLSBERG GROUP", isDefault: false))
        });
        using var http = new HttpClient(handler);
        var service = new MarketDataService(
            new CompanyMarketSettingsService(new MemoryFileStorage()),
            new CompanyService(new MemoryFileStorage()),
            CreateClient(http),
            Options.Create(new EurolandGraphQlOptions()));

        var result = await service.ResolveInstrumentAsync("dk-cbg", CancellationToken.None);

        Assert.Equal("DK-CBG", result.CompanyCode);
        Assert.Equal("CARLSBERG GROUP", result.CompanyName);
        Assert.Equal(32864, result.InstrumentId);
        Assert.False(result.RequiresManualSelection);
        Assert.Contains("companyCode=DK-CBG", handler.RequestUri!.Query);
        Assert.DoesNotContain("s=", handler.RequestUri.Query, StringComparison.OrdinalIgnoreCase);
        using var body = JsonDocument.Parse(handler.RequestText!);
        Assert.False(body.RootElement.TryGetProperty("operationName", out _));
        Assert.Contains("configuration", body.RootElement.GetProperty("query").GetString());
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Ticker_validation_rejects_an_id_that_conflicts_with_unique_company_configuration()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent(RecordedConfigurationResponse(32864, "CARLSBERG GROUP", isDefault: false))
        });
        using var http = new HttpClient(handler);
        var service = new MarketDataService(
            new CompanyMarketSettingsService(new MemoryFileStorage()),
            new CompanyService(new MemoryFileStorage()),
            CreateClient(http),
            Options.Create(new EurolandGraphQlOptions()));

        var exception = await Assert.ThrowsAsync<MarketDataInputException>(() => service.ValidateInstrumentAsync("DK-CBG", 991, CancellationToken.None));

        Assert.Contains("32864", exception.Errors["instrumentId"][0]);
        Assert.Single(handler.Requests);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Quote_uses_the_instrument_mapping_from_each_company_workspace()
    {
        var handler = new RecordingHandler(request =>
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var id = body.RootElement.GetProperty("variables").GetProperty("ids")[0].GetInt32();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent(RecordedTickerResponse(id, $"SYM{id}", id / 10m))
            };
        });
        using var http = new HttpClient(handler);
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        var settings = new CompanyMarketSettingsService(storage);
        var options = Options.Create(new EurolandGraphQlOptions());
        var service = new MarketDataService(settings, companies, CreateClient(http), options);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        await companies.CreateAsync(new CompanyInput("BETA", "Beta", null), CancellationToken.None);
        await settings.SaveAsync(new CompanyMarketSettings("ALPHA", 32864, DateTimeOffset.UtcNow, null, null, null, null, null), CancellationToken.None);
        await settings.SaveAsync(new CompanyMarketSettings("BETA", 991, DateTimeOffset.UtcNow, null, null, null, null, null), CancellationToken.None);

        var alpha = await service.GetQuoteAsync("alpha", CancellationToken.None);
        var beta = await service.GetQuoteAsync("BETA", CancellationToken.None);

        Assert.Equal(32864, alpha.InstrumentId);
        Assert.Equal(3286.4m, alpha.SharePrice);
        Assert.Equal(991, beta.InstrumentId);
        Assert.Equal(99.1m, beta.SharePrice);
        Assert.Collection(handler.Requests, _ => { }, _ => { });
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Graphql_errors_are_not_returned_as_empty_success_data()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent("""{"errors":[{"message":"Instrument is unavailable"}],"data":null}""")
        });
        using var http = new HttpClient(handler);
        var client = CreateClient(http);

        var exception = await Assert.ThrowsAsync<GraphQlResponseException>(() => client.GetTickerUpdateAsync("ALPHA", 32864, CancellationToken.None));

        Assert.Contains("Instrument is unavailable", exception.Errors);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task ChartHistory_preserves_null_ohlcv_and_uses_bounded_dates()
    {
        var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent("""{"data":{"instrumentById":{"historicals":{"nodes":[{"close":12.5,"dateTime":"2025-11-26T00:00:00Z","high":null,"low":11.5,"open":11.75,"volume":0,"instrumentId":32864}]},"intraday":null}}}""")
        });
        using var http = new HttpClient(handler);
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        var settings = new CompanyMarketSettingsService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        await settings.SaveAsync(new CompanyMarketSettings("ALPHA", 32864, DateTimeOffset.UtcNow, null, null, null, null, null), CancellationToken.None);
        var service = new MarketDataService(settings, companies, CreateClient(http), Options.Create(new EurolandGraphQlOptions()));

        var from = DateTimeOffset.Parse("2025-11-25T00:00:00Z");
        var to = DateTimeOffset.Parse("2025-11-27T00:00:00Z");
        var history = await service.GetHistoryAsync("ALPHA", from, to, CancellationToken.None);

        Assert.Single(history.Points);
        Assert.Null(history.Points[0].High);
        Assert.Equal(0m, history.Points[0].Volume);
        using var body = JsonDocument.Parse(handler.RequestText!);
        Assert.Equal("ChartHistory", body.RootElement.GetProperty("operationName").GetString());
        Assert.Equal(32864, body.RootElement.GetProperty("variables").GetProperty("id").GetInt32());
        Assert.Contains("query ChartHistory", body.RootElement.GetProperty("query").GetString());
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Onboarding_persists_the_graphql_validated_mapping_for_that_company()
    {
        var handler = new RecordingHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = request.RequestUri!.AbsolutePath.Contains("sharegraph3", StringComparison.OrdinalIgnoreCase)
                ? JsonContent(RecordedConfigurationResponse(32864, "CARLSBERG GROUP", isDefault: false))
                : JsonContent(RecordedTickerResponse(32864, "CARL A", 1120m))
        });
        using var http = new HttpClient(handler);
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        var settings = new CompanyMarketSettingsService(storage);
        var service = new MarketDataService(settings, companies, CreateClient(http), Options.Create(new EurolandGraphQlOptions()));

        var provisioned = await service.CreateValidatedCompanyAsync("dk-cbg", 32864, null, CancellationToken.None);
        var stored = await settings.GetAsync("DK-CBG", CancellationToken.None);

        Assert.Equal("DK-CBG", provisioned.Company.CompanyCode);
        Assert.Equal("CARLSBERG GROUP", provisioned.Company.Name);
        Assert.Equal("Company 32864 A", provisioned.Validation.Details.ShareName);
        Assert.Equal("CARLSBERG GROUP", provisioned.Validation.Details.CompanyName);
        Assert.Null(provisioned.Validation.Details.NumberOfShares);
        Assert.Equal(32864, stored?.InstrumentId);
        Assert.Equal("CARL A", stored?.Symbol);
        Assert.Collection(handler.Requests, _ => { }, _ => { });
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task History_rejects_ranges_over_the_configured_bound_before_sending()
    {
        var handler = new RecordingHandler(_ => throw new Xunit.Sdk.XunitException("No HTTP request should be sent."));
        using var http = new HttpClient(handler);
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        var settings = new CompanyMarketSettingsService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        await settings.SaveAsync(new CompanyMarketSettings("ALPHA", 32864, DateTimeOffset.UtcNow, null, null, null, null, null), CancellationToken.None);
        var service = new MarketDataService(settings, companies, CreateClient(http), Options.Create(new EurolandGraphQlOptions()));

        await Assert.ThrowsAsync<MarketDataInputException>(() => service.GetHistoryAsync("ALPHA", DateTimeOffset.UtcNow.AddDays(-367), DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    private static EurolandGraphQlClient CreateClient(HttpClient http) =>
        new(http, Options.Create(new EurolandGraphQlOptions()), new GraphQlDocumentCatalog());

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    private static string RecordedTickerResponse(int id, string symbol, decimal price) => JsonSerializer.Serialize(new
    {
        data = new
        {
            instrumentByIds = new[]
            {
                new
                {
                    shareName = $"Company {id} A",
                    id,
                    symbol,
                    isin = "DK0000000000",
                    market = new { translation = new { cultureName = "en-GB", value = "Copenhagen" } },
                    currency = new { code = "DKK", name = "Danish Krone", symbol = "kr" },
                    currentPrice = new
                    {
                        open = (decimal?)null,
                        date = DateTimeOffset.Parse("2025-07-18T14:13:42.55Z"),
                        bid = (decimal?)null,
                        ask = (decimal?)null,
                        high = (decimal?)null,
                        low = (decimal?)null,
                        volume = 0m,
                        officialClose = (decimal?)null,
                        officialCloseDate = (DateTimeOffset?)null,
                        tickerData = new { last = price, change = (decimal?)null, changePercentage = (decimal?)null, prevClose = (decimal?)null }
                    }
                }
            }
        }
    });

    private static string RecordedConfigurationResponse(int id, string companyName, bool isDefault) => JsonSerializer.Serialize(new
    {
        data = new
        {
            configuration = new
            {
                setting = new
                {
                    companyName = new[] { new { cultureCode = "en-GB", value = companyName } },
                    instruments = new[] { new { id, @default = isDefault } }
                }
            }
        }
    });

    private sealed class RecordingHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? RequestUri { get; private set; }
        public string? RequestText { get; private set; }
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            RequestUri = request.RequestUri;
            RequestText = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(RequestText ?? string.Empty);
            return responseFactory(request);
        }
    }

    private sealed class MemoryFileStorage : IFileStorage
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

        public Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _files.TryGetValue(relativePath, out var contents);
            return Task.FromResult(contents);
        }

        public Task WriteTextAsync(string relativePath, string contents, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _files[relativePath] = contents;
            return Task.CompletedTask;
        }

        public Task<bool> TryCreateTextAsync(string relativePath, string contents, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_files.TryAdd(relativePath, contents));
        }

        public Task<IReadOnlyList<StoredFile>> ListFilesAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = relativePath.TrimEnd('/') + "/";
            IReadOnlyList<StoredFile> result = _files.Keys
                .Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(path => path[prefix.Length..])
                .Where(name => !name.Contains('/'))
                .Select(name => new StoredFile(name, DateTimeOffset.UnixEpoch))
                .ToArray();
            return Task.FromResult(result);
        }

        public Task<IReadOnlyList<string>> ListDirectoriesAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = relativePath.TrimEnd('/') + "/";
            IReadOnlyList<string> names = _files.Keys
                .Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(path => path[prefix.Length..].Split('/')[0])
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return Task.FromResult(names);
        }

        public Task DeleteDirectoryAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = relativePath.TrimEnd('/') + "/";
            foreach (var path in _files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                _files.Remove(path);
            }

            return Task.CompletedTask;
        }
    }
}

public sealed class LiveGraphQlTests
{
    [LiveFact]
    [Trait("Category", "Live")]
    public async Task DkCbg_resolves_and_returns_ticker_and_bounded_daily_history_for_the_supplied_instrument()
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        var client = new EurolandGraphQlClient(http, Options.Create(new EurolandGraphQlOptions()), new GraphQlDocumentCatalog());
        var configuration = await client.GetCompanyConfigurationAsync("DK-CBG", CancellationToken.None);
        Assert.Equal(32864, configuration.Configuration?.Setting?.Instruments?.Single().Id);
        var result = await client.GetTickerUpdateAsync("DK-CBG", 32864, CancellationToken.None);
        var ticker = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<TickerInstrumentDto>>(result.InstrumentByIds));
        Assert.Equal(32864, ticker.Id);
        Assert.NotNull(ticker.CurrentPrice?.TickerData?.Last);
        Assert.NotNull(ticker.CurrentPrice.Date);

        var tradingDates = Assert.IsAssignableFrom<IReadOnlyList<HistoricalDateDto>>(ticker.RecentTradingDates?.Nodes);
        var latestTradingDate = tradingDates.Max(point => point.DateTime);
        Assert.NotNull(latestTradingDate);
        var now = DateTimeOffset.UtcNow;
        Assert.True(latestTradingDate <= now, "TickerUpdate returned a future trading date.");
        var from = latestTradingDate.Value.AddDays(-14);
        var dayAfter = latestTradingDate.Value.AddDays(1);
        var to = dayAfter <= now ? dayAfter : now;
        var variables = new ChartHistoryVariables(32864, ToCurrency: null, FromDate: null, ToDate: null,
            FromDateHistory: from, ToDateHistory: to, TimeIntervalGrouping: null, AdjClose: false, IsIntraday: false);
        var history = await client.GetChartHistoryAsync("DK-CBG", variables, CancellationToken.None);
        var points = Assert.IsAssignableFrom<IReadOnlyList<HistoricalPointDto>>(history.InstrumentById?.Historicals?.Nodes);
        Assert.NotEmpty(points);
        Assert.All(points, point =>
        {
            Assert.Equal(32864, point.InstrumentId);
            Assert.NotNull(point.DateTime);
            Assert.InRange(point.DateTime.Value, from, to);
        });
        Assert.Contains(points, point => point.Close.HasValue);
    }
}

public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(Environment.GetEnvironmentVariable("FACTSHEET_RUN_LIVE_GRAPHQL_TESTS"), "true"))
        {
            Skip = "Set FACTSHEET_RUN_LIVE_GRAPHQL_TESTS=true to call the live Euroland endpoint.";
        }
    }
}
