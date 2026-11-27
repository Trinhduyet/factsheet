using System.Net;
using System.Text.Json;
using Factsheet.Web.Companies;
using Factsheet.Web.Factsheets;
using Factsheet.Web.GraphQL;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace Factsheet.Web.Tests;

public sealed class FactsheetRuntimeTests
{
    [Fact]
    [Trait("Category", "Mock")]
    public async Task Two_company_workspaces_render_different_safe_html_layouts()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("DK-CBG", "Carlsberg Group", "Brewery group"), CancellationToken.None);
        await companies.CreateAsync(new CompanyInput("OTHER", "Other Company", "Different company"), CancellationToken.None);
        var options = Options.Create(new FactsheetRuntimeOptions());
        var designService = CreateDesignService(storage, companies, options);
        var pages = CreatePageService(storage, companies, designService, options);

        await designService.PublishAsync("DK-CBG", CancellationToken.None);
        await designService.PublishAsync("OTHER", CancellationToken.None);
        var first = await pages.RenderPublishedAsync("DK-CBG", CancellationToken.None);
        var second = await pages.RenderPublishedAsync("OTHER", CancellationToken.None);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Contains("qomel-layout", first.Html);
        Assert.Contains("ada-layout", second.Html);
        Assert.Contains("Carlsberg Group", first.Html);
        Assert.Contains("Other Company", second.Html);
        Assert.NotEqual(first.Html, second.Html);
        Assert.DoesNotContain("<script>alert", first.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("factsheet-runtime.js", first.Html);
        Assert.Contains("data-chart=\"share-price\"", first.Html);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Published_factsheet_uses_one_ticker_and_one_history_request_for_its_company_instrument()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Fixture Company", "Fixture profile"), CancellationToken.None);
        var settings = new CompanyMarketSettingsService(storage);
        await settings.SaveAsync(new CompanyMarketSettings("ALPHA", 42, DateTimeOffset.UtcNow, "Fixture Company", "FICT", "XX0000000042", "Fixture Market", "EUR"), CancellationToken.None);
        var options = Options.Create(new FactsheetRuntimeOptions());
        var designService = CreateDesignService(storage, companies, options);
        await designService.PublishAsync("ALPHA", CancellationToken.None);
        var fixture = new FactsheetMarketFixtureHandler();
        using var fixtureHttp = new HttpClient(fixture);
        var graphQl = new EurolandGraphQlClient(fixtureHttp, Options.Create(new EurolandGraphQlOptions()), new GraphQlDocumentCatalog());
        var market = new MarketDataService(settings, companies, graphQl, Options.Create(new EurolandGraphQlOptions()));
        var dataResolver = new DataResolver(new DataSourceRegistry(), companies, market,
            new PublishedDatasetStore(storage, companies, options), new CompanyContentService(storage, companies), options);
        var pages = new FactsheetPageService(designService, new BindingsValidator(options), new ChartConfigValidator(options), dataResolver,
            new ScribanRenderer(options), new HtmlSanitizer(), options);

        var rendered = await pages.RenderPublishedAsync("ALPHA", CancellationToken.None);

        Assert.NotNull(rendered);
        Assert.Contains("12.34", rendered.Html);
        Assert.Contains("FICT", rendered.Html);
        Assert.Contains("10.5", rendered.Html);
        Assert.Contains("Instrument 42", rendered.Html);
        Assert.Equal(new[] { "TickerUpdate", "ChartHistory" }, fixture.Operations);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public void Html_sanitizer_removes_executable_markup_and_dangerous_attributes()
    {
        var sanitizer = new HtmlSanitizer();

        var html = sanitizer.Sanitize("<main><script>alert(1)</script><img src=\"javascript:alert(1)\" onerror=\"alert(1)\"><a href=\"javascript:alert(1)\" onclick=\"alert(1)\">Open</a></main>");

        Assert.DoesNotContain("script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("javascript:", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onerror", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Open", html);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public void Html_sanitizer_allows_local_raster_assets_and_keeps_runtime_data_reserved()
    {
        var sanitizer = new HtmlSanitizer();
        var html = sanitizer.Sanitize("""
            <main>
              <div id="factsheet-runtime-data">untrusted chart configuration</div>
              <img src="https://unapproved.invalid/collect.png">
              <img src="//unapproved.invalid/collect.png">
              <img src="/\unapproved.invalid/collect.png">
              <img src="/assets/../other.png">
              <img src="/assets/illustration.svg">
              <img src="/assets/logo.webp" alt="Logo">
              <a href="https://company.example/investors" target="_blank">Investors</a>
              <a href="/\unapproved.invalid" target="_top">Unsafe target</a>
            </main>
            """);

        Assert.DoesNotContain("factsheet-runtime-data", html);
        Assert.DoesNotContain("unapproved.invalid", html);
        Assert.DoesNotContain("other.png", html);
        Assert.DoesNotContain("illustration.svg", html);
        Assert.DoesNotContain("_top", html);
        Assert.Contains("src=\"/assets/logo.webp\"", html);
        Assert.Contains("href=\"https://company.example/investors\"", html);
        Assert.Contains("rel=\"noopener noreferrer\"", html);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public void Chart_validator_rejects_unknown_executable_configuration_properties()
    {
        var options = Options.Create(new FactsheetRuntimeOptions());
        var bindingValidator = new BindingsValidator(options);
        var chartValidator = new ChartConfigValidator(options);
        var (bindings, bindingErrors) = bindingValidator.Validate("""{"sources":[{"name":"market.history","alias":"history"}]}""");
        Assert.Empty(bindingErrors);

        var (_, chartErrors) = chartValidator.Validate("""{"charts":[{"id":"price","type":"line","title":"Price","source":"market.history","categoryField":"timestamp","script":"alert(1)","series":[{"name":"Close","valueField":"close"}]}]}""", bindings!);

        Assert.NotEmpty(chartErrors);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Published_dataset_versions_can_change_without_changing_design_files()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        await companies.CreateAsync(new CompanyInput("BETA", "Beta", null), CancellationToken.None);
        var options = Options.Create(new FactsheetRuntimeOptions());
        var designService = CreateDesignService(storage, companies, options);
        var pages = CreatePageService(storage, companies, designService, options);
        var store = new PublishedDatasetStore(storage, companies, options);
        var draft = await designService.GetDraftAsync("ALPHA", CancellationToken.None);
        await designService.SaveDraftAsync("ALPHA", draft, CancellationToken.None);
        var publicationBefore = await designService.PublishAsync("ALPHA", CancellationToken.None);
        var templatePath = "companies/ALPHA/template.scriban";
        var savedTemplate = await storage.ReadTextAsync(templatePath, CancellationToken.None);

        await store.WriteVersionAsync("ALPHA", "annual", "v1", """{"rows":[{"period":"Fixture v1","revenue":null}]}""", CancellationToken.None);
        await store.PublishVersionAsync("ALPHA", "annual", "v1", CancellationToken.None);
        var firstRender = await pages.RenderPublishedAsync("ALPHA", CancellationToken.None);
        await store.WriteVersionAsync("ALPHA", "annual", "v2", """{"rows":[{"period":"Fixture v2","revenue":null}]}""", CancellationToken.None);
        var updated = await store.PublishVersionAsync("ALPHA", "annual", "v2", CancellationToken.None);
        var reloaded = await store.GetAsync("ALPHA", "annual", CancellationToken.None);
        var secondRender = await pages.RenderPublishedAsync("ALPHA", CancellationToken.None);
        var publicationAfter = await designService.GetPublicationStatusAsync("ALPHA", CancellationToken.None);

        Assert.Equal("v2", updated.Version);
        Assert.Equal("Fixture v2", reloaded!.Data.GetProperty("rows")[0].GetProperty("period").GetString());
        Assert.Contains("Fixture v1", firstRender!.Html);
        Assert.Contains("Fixture v2", secondRender!.Html);
        Assert.Equal(publicationBefore.Revision, publicationAfter!.Revision);
        Assert.Equal(savedTemplate, await storage.ReadTextAsync(templatePath, CancellationToken.None));
        await Assert.ThrowsAsync<DatasetVersionConflictException>(() => store.WriteVersionAsync("ALPHA", "annual", "v2", "{}", CancellationToken.None));
        Assert.Null(await store.GetAsync("BETA", "annual", CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Design_versions_are_immutable_and_company_scoped_and_legacy_versions_remain_readable()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        await companies.CreateAsync(new CompanyInput("BETA", "Beta", null), CancellationToken.None);
        var designs = CreateDesignService(storage, companies, Options.Create(new FactsheetRuntimeOptions()));
        var draft = await designs.GetDraftAsync("ALPHA", CancellationToken.None);
        var legacy = await designs.PublishAsync("ALPHA", CancellationToken.None);
        var version = await designs.CreateVersionAsync("ALPHA", draft, CancellationToken.None);

        var edited = draft with { Template = "<main>{{ company.name }}</main>" };
        await designs.SaveDraftAsync("ALPHA", edited, CancellationToken.None);

        Assert.Equal(edited, await designs.GetDraftAsync("ALPHA", CancellationToken.None));
        Assert.Equal(draft, await designs.GetVersionAsync("alpha", version.Version, CancellationToken.None));
        Assert.Equal(draft, await designs.GetVersionAsync("ALPHA", legacy.Revision, CancellationToken.None));
        Assert.Null(await designs.GetVersionAsync("BETA", version.Version, CancellationToken.None));
        Assert.Equal(
            new[] { legacy.Revision, version.Version }.Order(),
            (await designs.ListVersionsAsync("ALPHA", CancellationToken.None)).Select(item => item.Version).Order());
        Assert.Empty(await designs.ListVersionsAsync("BETA", CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Local_dataset_version_creation_does_not_overwrite_concurrent_writes()
    {
        var root = Directory.CreateTempSubdirectory("Factsheet-Versions-");
        try
        {
            var storage = new LocalFileStorage(root.FullName);
            var companies = new CompanyService(storage);
            await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
            await companies.CreateAsync(new CompanyInput("BETA", "Beta", null), CancellationToken.None);
            var store = new PublishedDatasetStore(storage, companies, Options.Create(new FactsheetRuntimeOptions()));
            await store.SaveDraftAsync("ALPHA", "annual", """{"rows":[]}""", CancellationToken.None);

            var writes = await Task.WhenAll(Enumerable.Range(0, 4).Select(async value =>
            {
                try
                {
                    var dataset = await store.WriteVersionAsync("ALPHA", "annual", "version-1",
                        JsonSerializer.Serialize(new { value }), CancellationToken.None);
                    return (int?)dataset.Data.GetProperty("value").GetInt32();
                }
                catch (DatasetVersionConflictException)
                {
                    return null;
                }
            }));

            var winner = Assert.Single(writes.OfType<int>());
            var persisted = await store.GetVersionAsync("ALPHA", "annual", "version-1", CancellationToken.None);
            Assert.Equal(winner, persisted!.Data.GetProperty("value").GetInt32());
            Assert.Equal("version-1", Assert.Single(await store.ListVersionsAsync("ALPHA", "annual", CancellationToken.None)).Version);
            Assert.Equal("""{"rows":[]}""", await store.GetDraftAsync("ALPHA", "annual", CancellationToken.None));
            Assert.Null(await store.GetAsync("ALPHA", "annual", CancellationToken.None));
            Assert.Null(await store.GetDraftAsync("BETA", "annual", CancellationToken.None));
            Assert.Null(await store.GetVersionAsync("BETA", "annual", "version-1", CancellationToken.None));
            Assert.Throws<FactsheetDataException>(() => store.ValidateDraft("annual", """{"year":2023,"year":2024}"""));
            await Assert.ThrowsAsync<FactsheetDataException>(() => store.GetVersionAsync("ALPHA", "annual", "../version-1", CancellationToken.None));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Scriban_output_is_bounded_and_safe_when_market_data_is_unavailable()
    {
        var renderer = new ScribanRenderer(Options.Create(new FactsheetRuntimeOptions { MaximumOutputCharacters = 64 }));
        var globals = new Scriban.Runtime.ScriptObject();

        await Assert.ThrowsAsync<Scriban.Syntax.ScriptRuntimeException>(() => renderer.RenderAsync("{{ for i in (1..100) }}1234567890{{ end }}", globals, CancellationToken.None));
    }

    private static DesignService CreateDesignService(IFileStorage storage, CompanyService companies, IOptions<FactsheetRuntimeOptions> options) =>
        new(storage, companies, new TemplateValidator(options), new CssValidator(options), new BindingsValidator(options), new ChartConfigValidator(options));

    private static FactsheetPageService CreatePageService(IFileStorage storage, CompanyService companies, DesignService designs, IOptions<FactsheetRuntimeOptions> options)
    {
        var noNetwork = new HttpClient(new NoNetworkHandler());
        var client = new EurolandGraphQlClient(noNetwork, Options.Create(new EurolandGraphQlOptions()), new GraphQlDocumentCatalog());
        var market = new MarketDataService(new CompanyMarketSettingsService(storage), companies, client, Options.Create(new EurolandGraphQlOptions()));
        var resolver = new DataResolver(new DataSourceRegistry(), companies, market, new PublishedDatasetStore(storage, companies, options), new CompanyContentService(storage, companies), options);
        return new FactsheetPageService(designs, new BindingsValidator(options), new ChartConfigValidator(options), resolver,
            new ScribanRenderer(options), new HtmlSanitizer(), options);
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This fixture must not make network requests.");
    }

    private sealed class FactsheetMarketFixtureHandler : HttpMessageHandler
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string?> _operations = new();
        public string?[] Operations => _operations.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var operation = body.RootElement.GetProperty("operationName").GetString();
            _operations.Enqueue(operation);
            var json = operation switch
            {
                "TickerUpdate" => """{"data":{"instrumentByIds":[{"shareName":"Fixture Company","id":42,"symbol":"FICT","isin":"XX0000000042","market":{"translation":{"cultureName":"en-GB","value":"Fixture Market"}},"currency":{"code":"EUR","name":"Euro","symbol":"€"},"currentPrice":{"open":null,"date":"2026-11-26T00:00:00Z","high":null,"low":null,"volume":null,"tickerData":{"last":12.34,"change":null,"changePercentage":null,"prevClose":null}}}]}}""",
                "ChartHistory" => """{"data":{"instrumentById":{"historicals":{"nodes":[{"close":10.5,"dateTime":"2026-11-25T00:00:00Z","high":null,"low":null,"open":null,"volume":null,"instrumentId":42}]},"intraday":null}}}""",
                _ => throw new InvalidOperationException($"Unexpected GraphQL operation '{operation}'.")
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private sealed class MemoryFileStorage : IFileStorage
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

        public Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _files.TryGetValue(relativePath, out var text);
            return Task.FromResult(text);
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
            IReadOnlyList<string> directories = _files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(path => path[prefix.Length..].Split('/')[0]).Distinct(StringComparer.Ordinal).ToArray();
            return Task.FromResult(directories);
        }

        public Task DeleteDirectoryAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = relativePath.TrimEnd('/') + "/";
            foreach (var path in _files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToArray()) _files.Remove(path);
            return Task.CompletedTask;
        }
    }
}
