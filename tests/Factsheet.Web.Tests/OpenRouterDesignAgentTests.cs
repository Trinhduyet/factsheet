using System.Net;
using System.Text;
using System.Text.Json;
using Factsheet.Web.Ai;
using Factsheet.Web.Companies;
using Factsheet.Web.Factsheets;
using Factsheet.Web.GraphQL;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;
using Xunit;

namespace Factsheet.Web.Tests;

public sealed class OpenRouterDesignAgentTests
{
    [Fact]
    [Trait("Category", "Mock")]
    public async Task Model_capability_validation_requires_image_text_tools_and_programming_category()
    {
        var handler = new FixtureHandler((_, _) => Task.FromResult(JsonResponse(ModelList("mock/model-without-tools", ["image", "text"], ["max_tokens"]), HttpStatusCode.OK)));
        using var http = new HttpClient(handler);
        var client = new OpenRouterClient(http, Options.Create(OptionsFor("mock/model-without-tools")));

        var exception = await Assert.ThrowsAsync<AiDesignAgentException>(() => client.EnsureModelCapabilitiesAsync(CancellationToken.None));

        Assert.Equal("unsupported_model_capabilities", exception.Code);
        Assert.DoesNotContain("category=", handler.LastRequestUrl, StringComparison.Ordinal);
        Assert.Contains("input_modalities=image", handler.LastRequestUrl, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Streaming_client_assembles_text_tool_arguments_and_usage()
    {
        var handler = new FixtureHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? JsonResponse(ModelList("mock/vision-code", ["text", "image"], ["tools", "max_tokens"]), HttpStatusCode.OK)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "data: {\"choices\":[{\"delta\":{\"content\":\"Inspecting \"},\"finish_reason\":null}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"get_company_context\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"tool_calls\"}]}\n\n" +
                    "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
                    "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":4,\"total_tokens\":14}}\n\n" +
                    "data: [DONE]\n\n", Encoding.UTF8, "text/event-stream")
            }));
        using var http = new HttpClient(handler);
        var client = new OpenRouterClient(http, Options.Create(OptionsFor("mock/vision-code")));
        var capabilities = await client.EnsureModelCapabilitiesAsync(CancellationToken.None);
        var streamed = new StringBuilder();

        var completion = await client.StreamCompletionAsync([], [], capabilities, 1_024,
            text => { streamed.Append(text); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal("Inspecting ", streamed.ToString());
        Assert.Equal("Inspecting ", completion.Text);
        Assert.Single(completion.ToolCalls);
        Assert.Equal("get_company_context", completion.ToolCalls[0].Function.Name);
        Assert.Equal("{}", completion.ToolCalls[0].Function.Arguments);
        Assert.Equal(14, completion.Usage.TotalTokens);
        Assert.Equal("Bearer", handler.LastAuthorizationScheme);
        using var requestJson = JsonDocument.Parse(handler.LastRequestBody);
        Assert.Equal("mock/vision-code", requestJson.RootElement.GetProperty("model").GetString());
        Assert.Equal("auto", requestJson.RootElement.GetProperty("tool_choice").GetString());
        Assert.True(requestJson.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.False(requestJson.RootElement.TryGetProperty("streamOptions", out _));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "invalid_api_key")]
    [InlineData(HttpStatusCode.PaymentRequired, "insufficient_credits")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "provider_unavailable")]
    [Trait("Category", "Mock")]
    public async Task Provider_failures_are_mapped_to_clear_codes(HttpStatusCode status, string expectedCode)
    {
        var handler = new FixtureHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? JsonResponse(ModelList("mock/failure-map-" + (int)status, ["text", "image"], ["tools", "max_tokens"]), HttpStatusCode.OK)
            : JsonResponse("{\"error\":{\"message\":\"private provider detail\"}}", status)));
        using var http = new HttpClient(handler);
        var client = new OpenRouterClient(http, Options.Create(OptionsFor("mock/failure-map-" + (int)status)));
        var capabilities = await client.EnsureModelCapabilitiesAsync(CancellationToken.None);

        var exception = await Assert.ThrowsAsync<AiDesignAgentException>(() => client.StreamCompletionAsync([], [], capabilities, 1_024, _ => Task.CompletedTask, CancellationToken.None));

        Assert.Equal(expectedCode, exception.Code);
        Assert.DoesNotContain("private provider detail", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Missing_key_is_reported_without_making_an_http_request()
    {
        var handler = new FixtureHandler((_, _) => throw new InvalidOperationException("A request must not be sent."));
        using var http = new HttpClient(handler);
        var client = new OpenRouterClient(http, Options.Create(new OpenRouterOptions { Model = "mock/vision-code" }));

        var exception = await Assert.ThrowsAsync<AiDesignAgentException>(() => client.EnsureModelCapabilitiesAsync(CancellationToken.None));

        Assert.Equal("missing_credentials", exception.Code);
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Design_tools_are_company_scoped_save_only_presentation_files_and_do_not_send_dataset_values()
    {
        var storage = new MemoryStorage();
        var companyService = new CompanyService(storage);
        var company = await companyService.CreateAsync(new CompanyInput("ALPHA", "Alpha Company", "A fixture company"), CancellationToken.None);
        await companyService.CreateAsync(new CompanyInput("BETA", "Beta Company", null), CancellationToken.None);
        var options = Options.Create(new FactsheetRuntimeOptions());
        var designService = CreateDesignService(storage, companyService, options);
        var dataStore = new PublishedDatasetStore(storage, companyService, options);
        await dataStore.WriteVersionAsync("ALPHA", "annual", "v1", "{\"rows\":[{\"period\":\"FY\",\"revenue\":987654321}]}", CancellationToken.None);
        await dataStore.PublishVersionAsync("ALPHA", "annual", "v1", CancellationToken.None);
        var pageService = CreatePageService(storage, companyService, designService, options);
        var session = await DesignToolSession.CreateAsync("ALPHA", company, new CompanyMarketSettingsService(storage), designService,
            new DataSourceRegistry(), storage, dataStore, pageService, CancellationToken.None);

        var earlyWrite = await Execute(session, "write_design_file", "{\"file\":\"template.scriban\",\"content\":\"bad\"}");
        Assert.False(earlyWrite.GetProperty("ok").GetBoolean());
        var wrongCompanyContext = await Execute(session, "get_company_context", "{\"companyCode\":\"BETA\"}");
        Assert.False(wrongCompanyContext.GetProperty("ok").GetBoolean());
        var pathTraversal = await Execute(session, "read_design_file", "{\"file\":\"../datasets/annual\"}");
        Assert.False(pathTraversal.GetProperty("ok").GetBoolean());

        await Execute(session, "get_company_context", "{}");
        await Execute(session, "list_design_files", "{}");
        foreach (var file in new[] { "template.scriban", "style.css", "bindings.json", "charts.json" })
        {
            await Execute(session, "read_design_file", JsonSerializer.Serialize(new { file }));
        }
        await Execute(session, "get_data_sources", "{}");
        var schemas = await Execute(session, "get_dataset_schema", "{}");
        await Execute(session, "get_available_metrics", "{}");
        Assert.DoesNotContain("987654321", schemas.GetRawText(), StringComparison.Ordinal);

        var template = await Execute(session, "read_design_file", "{\"file\":\"template.scriban\"}");
        var templateText = template.GetProperty("content").GetString()!;
        var patched = templateText.Replace("Historical performance", "Historical returns", StringComparison.Ordinal);
        var unsafeDraft = patched.Replace("Historical returns", "<script>blocked()</script>", StringComparison.Ordinal);
        await Execute(session, "write_design_file", JsonSerializer.Serialize(new { file = "template.scriban", content = unsafeDraft }));
        var rejected = await Execute(session, "validate_design", "{}");
        Assert.False(rejected.GetProperty("ok").GetBoolean());
        Assert.True((await Execute(session, "get_render_errors", "{}")).GetProperty("errors").GetArrayLength() > 0);

        var edit = await Execute(session, "write_design_file", JsonSerializer.Serialize(new { file = "template.scriban", content = patched }));
        Assert.True(edit.GetProperty("ok").GetBoolean());

        var validation = await Execute(session, "validate_design", "{}");
        Assert.True(validation.GetProperty("ok").GetBoolean());
        var saveBeforePreview = await Execute(session, "save_checkpoint", "{}");
        Assert.False(saveBeforePreview.GetProperty("ok").GetBoolean());
        var preview = await Execute(session, "render_preview", "{}");
        Assert.True(preview.GetProperty("ok").GetBoolean(), preview.GetRawText());
        var saved = await Execute(session, "save_checkpoint", "{}");

        Assert.True(saved.GetProperty("ok").GetBoolean());
        Assert.True(session.Saved);
        Assert.Contains("Historical returns", await storage.ReadTextAsync("companies/ALPHA/template.scriban", CancellationToken.None));
        Assert.Equal("{\"version\":\"v1\"}", await storage.ReadTextAsync("companies/ALPHA/datasets/annual/published.json", CancellationToken.None));
        Assert.Null(await storage.ReadTextAsync("companies/ALPHA/designs/published.json", CancellationToken.None));
        Assert.Null(await storage.ReadTextAsync("companies/BETA/template.scriban", CancellationToken.None));
        Assert.Equal("987654321", (await dataStore.GetAsync("ALPHA", "annual", CancellationToken.None))!.Data.GetProperty("rows")[0].GetProperty("revenue").GetRawText());
    }

    private static async Task<JsonElement> Execute(DesignToolSession session, string name, string arguments)
    {
        var result = await session.ExecuteAsync(name, arguments, CancellationToken.None);
        return JsonSerializer.SerializeToElement(result, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    private static OpenRouterOptions OptionsFor(string model) => new() { ApiKey = "mock-only-key", Model = model };

    private static string ModelList(string id, string[] modalities, string[] parameters) => JsonSerializer.Serialize(new
    {
        data = new[] { new { id, architecture = new { input_modalities = modalities, output_modalities = new[] { "text" } }, context_length = 32_768, supported_parameters = parameters } }
    });

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static DesignService CreateDesignService(IFileStorage storage, CompanyService companies, IOptions<FactsheetRuntimeOptions> options) =>
        new(storage, companies, new TemplateValidator(options), new CssValidator(options), new BindingsValidator(options), new ChartConfigValidator(options));

    private static FactsheetPageService CreatePageService(IFileStorage storage, CompanyService companies, DesignService designs, IOptions<FactsheetRuntimeOptions> options)
    {
        var client = new EurolandGraphQlClient(new HttpClient(new NoNetworkHandler()), Options.Create(new EurolandGraphQlOptions()), new GraphQlDocumentCatalog());
        var market = new MarketDataService(new CompanyMarketSettingsService(storage), companies, client, Options.Create(new EurolandGraphQlOptions()));
        var resolver = new DataResolver(new DataSourceRegistry(), companies, market, new PublishedDatasetStore(storage, companies, options), new CompanyContentService(storage, companies), options);
        return new FactsheetPageService(designs, new BindingsValidator(options), new ChartConfigValidator(options), resolver, new ScribanRenderer(options), new HtmlSanitizer(), options);
    }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public string LastRequestUrl { get; private set; } = string.Empty;
        public string LastRequestBody { get; private set; } = string.Empty;
        public string? LastAuthorizationScheme { get; private set; }
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            LastRequestUrl = request.RequestUri!.ToString();
            LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
            LastRequestBody = request.Content?.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() ?? string.Empty;
            return respond(request, cancellationToken);
        }
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This test should not make market data requests without instrument settings.");
    }

    private sealed class MemoryStorage : IFileStorage
    {
        private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);

        public Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            files.TryGetValue(relativePath, out var text);
            return Task.FromResult(text);
        }

        public Task WriteTextAsync(string relativePath, string contents, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            files[relativePath] = contents;
            return Task.CompletedTask;
        }

        public Task<bool> TryCreateTextAsync(string relativePath, string contents, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(files.TryAdd(relativePath, contents));
        }

        public Task<IReadOnlyList<StoredFile>> ListFilesAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = relativePath.TrimEnd('/') + "/";
            IReadOnlyList<StoredFile> result = files.Keys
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
            IReadOnlyList<string> directories = files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal))
                .Select(path => path[prefix.Length..].Split('/')[0]).Distinct(StringComparer.Ordinal).ToArray();
            return Task.FromResult(directories);
        }

        public Task DeleteDirectoryAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prefix = relativePath.TrimEnd('/') + "/";
            foreach (var path in files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToArray()) files.Remove(path);
            return Task.CompletedTask;
        }
    }
}
