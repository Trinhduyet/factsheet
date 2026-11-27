using Factsheet.Web.Companies;
using Factsheet.Web.Factsheets;
using Factsheet.Web.GraphQL;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace Factsheet.Web.Tests;

[Trait("Category", "Mock")]
public sealed class PublicationTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string Actor = "test-editor";
    private const string FixtureV1 = """{"rows":[{"period":"Fixture A1","revenue":12}]}""";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Factsheet-Publication-");
    private readonly HttpClient _noNetwork = new(new NoNetworkHandler());
    private readonly IFileStorage _storage;
    private readonly CompanyService _companies;
    private readonly PublishedDatasetStore _datasets;
    private readonly DesignService _designs;
    private readonly PublicationService _releases;
    private readonly FactsheetPageService _pages;

    public PublicationTests()
    {
        _storage = new LocalFileStorage(_root.FullName);
        _companies = new CompanyService(_storage);
        var options = Options.Create(new FactsheetRuntimeOptions());
        var bindings = new BindingsValidator(options);
        var charts = new ChartConfigValidator(options);
        var renderer = new ScribanRenderer(options);
        _datasets = new PublishedDatasetStore(_storage, _companies, options);
        _designs = new DesignService(_storage, _companies, new TemplateValidator(options), new CssValidator(options), bindings, charts);
        var graphOptions = Options.Create(new EurolandGraphQlOptions());
        var graphQl = new EurolandGraphQlClient(_noNetwork, graphOptions, new GraphQlDocumentCatalog());
        var market = new MarketDataService(new CompanyMarketSettingsService(_storage), _companies, graphQl, graphOptions);
        var resolver = new DataResolver(new DataSourceRegistry(), _companies, market, _datasets,
            new CompanyContentService(_storage, _companies), options);
        _releases = new PublicationService(_storage, _companies, _designs, _datasets,
            new ReleaseBindingValidator(_datasets, bindings, charts, options), resolver, renderer, new CompanyPublicationLock());
        _pages = new FactsheetPageService(_designs, bindings, charts, resolver, renderer, new HtmlSanitizer(), options, _releases);
    }

    [Fact]
    public async Task Independent_publish_and_rollback_render_the_selected_versions_at_the_same_company_url()
    {
        await CreateCompanyAsync("ALPHA");
        await CreateCompanyAsync("BETA");
        var draft = Design("Layout A");
        await _designs.SaveDraftAsync("ALPHA", draft, Ct);
        var designA = await _designs.CreateVersionAsync("ALPHA", draft, Ct);
        var designB = await _designs.CreateVersionAsync("ALPHA", Design("Layout B"), Ct);
        await Assert.ThrowsAsync<ReleaseCompatibilityException>(() => _releases.SelectDesignAsync("ALPHA", designA.Version, "0", Actor, false, Ct));
        Assert.Equal("0", (await _releases.GetAsync("ALPHA", Ct)).ReleaseVersion);

        var datasetA = await _datasets.CreateVersionAsync("ALPHA", "annual", FixtureV1, Ct);
        var initial = await _releases.SelectDatasetAsync("ALPHA", "annual", datasetA.Version, "0", Actor, false, Ct);
        Assert.Null(await _pages.RenderPublishedAsync("ALPHA", Ct));
        var first = await _releases.SelectDesignAsync("ALPHA", designA.Version, initial.ReleaseVersion, Actor, false, Ct);
        Assert.Contains("Layout A", (await _pages.RenderPublishedAsync("ALPHA", Ct, "vi"))!.Html);

        var datasetB = await _datasets.CreateVersionAsync("ALPHA", "annual",
            """{"rows":[{"period":"Fixture A2","revenue":null,"additionalField":42}]}""", Ct);
        var updated = await _releases.SelectDatasetAsync("ALPHA", "annual", datasetB.Version, first.ReleaseVersion, Actor, false, Ct);
        Assert.Equal(designA.Version, updated.DesignVersion);
        Assert.Equal(draft, await _designs.GetDraftAsync("ALPHA", Ct));
        Assert.Equal(datasetB.Version, (await _datasets.GetAsync("ALPHA", "annual", Ct))!.Version);
        var updatedPage = (await _pages.RenderPublishedAsync("ALPHA", Ct, "vi"))!.Html;
        Assert.Contains("lang=\"vi\"", updatedPage);
        Assert.Contains("Fixture A2", updatedPage);

        var datasetRollback = await _releases.SelectDatasetAsync("ALPHA", "annual", datasetA.Version, updated.ReleaseVersion, Actor, true, Ct);
        var redesigned = await _releases.SelectDesignAsync("ALPHA", designB.Version, datasetRollback.ReleaseVersion, Actor, false, Ct);
        Assert.Equal(datasetA.Version, redesigned.DatasetVersions["annual"]);
        Assert.Contains("Layout B", (await _pages.RenderPublishedAsync("ALPHA", Ct, "vi"))!.Html);
        var rolledBack = await _releases.SelectDesignAsync("ALPHA", designA.Version, redesigned.ReleaseVersion, Actor, true, Ct);
        var finalPage = (await _pages.RenderPublishedAsync("ALPHA", Ct, "vi"))!.Html;
        Assert.Contains("Layout A", finalPage);
        Assert.Contains("Fixture A1", finalPage);
        Assert.Equal("rollback-design", rolledBack.Operation);
        Assert.Equal(Actor, rolledBack.PublishedBy);
        Assert.Equal(redesigned.ReleaseVersion, rolledBack.PreviousReleaseVersion);

        await Assert.ThrowsAsync<DesignVersionNotFoundException>(() => _releases.SelectDesignAsync("BETA", designA.Version, "0", Actor, false, Ct));
        await Assert.ThrowsAsync<DatasetVersionNotFoundException>(() => _releases.SelectDatasetAsync("BETA", "annual", datasetA.Version, "0", Actor, false, Ct));
        Assert.Null(await _pages.RenderPublishedAsync("BETA", Ct, "vi"));
    }

    [Fact]
    public async Task Failed_and_stale_publications_keep_the_exact_active_manifest()
    {
        await CreateCompanyAsync("ALPHA");
        var data = await _datasets.CreateVersionAsync("ALPHA", "annual", FixtureV1, Ct);
        var release = await _releases.SelectDatasetAsync("ALPHA", "annual", data.Version, "0", Actor, false, Ct);
        var design = await _designs.CreateVersionAsync("ALPHA", Design("Approved"), Ct);
        release = await _releases.SelectDesignAsync("ALPHA", design.Version, release.ReleaseVersion, Actor, false, Ct);
        var file = "companies/ALPHA/published.json";
        var manifestBefore = await _storage.ReadTextAsync(file, Ct);

        var incompatible = await _datasets.CreateVersionAsync("ALPHA", "annual", """{"rows":[{"period":"Broken"}]}""", Ct);
        await Assert.ThrowsAsync<ReleaseCompatibilityException>(() =>
            _releases.SelectDatasetAsync("ALPHA", "annual", incompatible.Version, release.ReleaseVersion, Actor, false, Ct));
        var malformedRender = await _designs.CreateVersionAsync("ALPHA", Design("Broken") with { Template = "{{ include 'missing' }}" }, Ct);
        await Assert.ThrowsAsync<DesignValidationException>(() =>
            _releases.SelectDesignAsync("ALPHA", malformedRender.Version, release.ReleaseVersion, Actor, false, Ct));
        Assert.Equal(manifestBefore, await _storage.ReadTextAsync(file, Ct));

        var next = await _datasets.CreateVersionAsync("ALPHA", "annual", """{"rows":[{"period":"Fixture A2","revenue":3}]}""", Ct);
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            try
            {
                return await _releases.SelectDatasetAsync("alpha", "annual", next.Version, release.ReleaseVersion, Actor, false, Ct);
            }
            catch (ReleaseConflictException)
            {
                return null;
            }
        }));
        var successful = Assert.Single(outcomes.OfType<PublishedManifest>());
        Assert.Equal(successful.ReleaseVersion, (await _releases.GetAsync("ALPHA", Ct)).ReleaseVersion);
    }

    [Fact]
    public async Task Legacy_release_is_adopted_and_invalid_manifest_cannot_fall_back_to_legacy()
    {
        await CreateCompanyAsync("ALPHA");
        await _designs.SaveDraftAsync("ALPHA", Design("Legacy"), Ct);
        var legacy = await _designs.PublishAsync("ALPHA", Ct);
        await _datasets.WriteVersionAsync("ALPHA", "annual", "old", FixtureV1, Ct);
        await _datasets.PublishVersionAsync("ALPHA", "annual", "old", Ct);
        Assert.Contains("Legacy", (await _pages.RenderPublishedAsync("ALPHA", Ct))!.Html);
        var release = await _releases.SelectDesignAsync("ALPHA", legacy.Revision, "0", Actor, false, Ct);
        Assert.Equal("old", release.DatasetVersions["annual"]);
        var file = "companies/ALPHA/published.json";
        var manifest = await _storage.ReadTextAsync(file, Ct);
        await _storage.WriteTextAsync(file, manifest!.Replace("\"companyCode\":\"ALPHA\"", "\"companyCode\":\"BETA\"", StringComparison.Ordinal), Ct);
        await Assert.ThrowsAsync<FactsheetDataException>(() => _pages.RenderPublishedAsync("ALPHA", Ct));
        await Assert.ThrowsAsync<FactsheetDataException>(() => _datasets.GetAsync("ALPHA", "annual", Ct));
    }

    private Task<CompanyRecord> CreateCompanyAsync(string code) => _companies.CreateAsync(new CompanyInput(code, code, null), Ct);

    private static DesignDocument Design(string heading) => new(
        "<main><h1>" + heading + "</h1><div data-chart=\"revenue\"></div>{{ for item in fin.datasets.annual.data.rows }}<p>{{ item.period }}</p>{{ end }}</main>",
        "main { color: #146b46; }",
        """{"sources":[{"name":"financial.datasets","alias":"fin","datasetCodes":["annual"]}]}""",
        """{"charts":[{"id":"revenue","type":"line","title":"Revenue","source":"financial.datasets","datasetCode":"annual","dataPath":"rows","categoryField":"period","series":[{"name":"Revenue","valueField":"revenue"}]}]}""");

    public void Dispose()
    {
        _noNetwork.Dispose();
        _root.Delete(recursive: true);
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This fixture does not allow network traffic.");
    }
}
