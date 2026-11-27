using System.Net;
using System.Text;
using System.Text.Json;
using Factsheet.Web.Ai;
using Factsheet.Web.Companies;
using Factsheet.Web.Factsheets;
using Factsheet.Web.GraphQL;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Factsheet.Web.Tests;

public sealed class DesignerWorkflowTests
{
    [Fact]
    [Trait("Category", "Mock")]
    public async Task Chat_history_is_company_scoped_and_stores_only_reference_names()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        await companies.CreateAsync(new CompanyInput("BETA", "Beta", null), CancellationToken.None);
        var history = new DesignerChatHistoryService(storage, companies);
        var input = new DesignerChatHistoryInput([
            new DesignerChatEntry(Guid.NewGuid().ToString(), "user", "Use this design direction.", DateTimeOffset.UtcNow, ["annual-report.png"]),
            new DesignerChatEntry(Guid.NewGuid().ToString(), "assistant", "I will update the draft.", DateTimeOffset.UtcNow, [])
        ]);

        await history.SaveAsync("alpha", input, CancellationToken.None);

        var alpha = await history.GetAsync("ALPHA", CancellationToken.None);
        var beta = await history.GetAsync("BETA", CancellationToken.None);
        Assert.Equal(2, alpha.Messages.Count);
        Assert.Equal("annual-report.png", Assert.Single(alpha.Messages[0].ReferenceImages));
        Assert.Empty(beta.Messages);
        var persisted = await storage.ReadTextAsync("companies/ALPHA/designer/chat-history.json", CancellationToken.None);
        Assert.Contains("annual-report.png", persisted);
        Assert.DoesNotContain("base64", persisted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Checkpoint_restore_adds_a_new_revision_without_changing_financial_datasets()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha", null), CancellationToken.None);
        var runtime = Options.Create(new FactsheetRuntimeOptions());
        var designs = CreateDesignService(storage, companies, runtime);
        var datasets = new PublishedDatasetStore(storage, companies, runtime);
        await datasets.WriteVersionAsync("ALPHA", "annual", "v1", "{\"rows\":[{\"period\":\"FY\",\"revenue\":987654321}]}", CancellationToken.None);
        await datasets.PublishVersionAsync("ALPHA", "annual", "v1", CancellationToken.None);

        var original = await designs.GetDraftAsync("ALPHA", CancellationToken.None);
        await designs.SaveDraftAsync("ALPHA", original, CancellationToken.None);
        var originalCheckpoint = Assert.Single(await designs.GetCheckpointsAsync("ALPHA", CancellationToken.None));
        var edited = original with { Template = original.Template.Replace("Historical performance", "Updated investor overview", StringComparison.Ordinal) };
        await designs.SaveDraftAsync("ALPHA", edited, CancellationToken.None);
        await designs.RestoreCheckpointAsync("ALPHA", originalCheckpoint.Revision, CancellationToken.None);

        var current = await designs.GetDraftAsync("ALPHA", CancellationToken.None);
        var history = await designs.GetCheckpointsAsync("ALPHA", CancellationToken.None);
        var dataset = await datasets.GetAsync("ALPHA", "annual", CancellationToken.None);
        Assert.Equal(original.Template, current.Template);
        Assert.Equal("restore", history[0].Source);
        Assert.Equal(originalCheckpoint.Revision, history[0].RestoredFromRevision);
        Assert.Equal("987654321", dataset!.Data.GetProperty("rows")[0].GetProperty("revenue").GetRawText());
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Mocked_openrouter_run_generates_repairs_renders_and_saves_company_draft_with_screenshot_input()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        var company = await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha Company", "Fixture profile"), CancellationToken.None);
        var runtime = Options.Create(new FactsheetRuntimeOptions());
        var designs = CreateDesignService(storage, companies, runtime);
        var marketSettings = new CompanyMarketSettingsService(storage);
        var datasetStore = new PublishedDatasetStore(storage, companies, runtime);
        var pageService = CreatePageService(storage, companies, designs, runtime);
        var openRouterOptions = Options.Create(new OpenRouterOptions { ApiKey = "mock-only-key", Model = "mock/factsheet-vision-editor" });
        var handler = new AgentFixtureHandler();
        using var http = new HttpClient(handler);
        var openRouter = new OpenRouterClient(http, openRouterOptions);
        var agent = new AiDesignAgentService(openRouter, openRouterOptions, companies, marketSettings, designs,
            new DataSourceRegistry(), storage, datasetStore, pageService, NullLogger<AiDesignAgentService>.Instance);
        var events = new List<AiDesignEvent>();

        await agent.RunAsync("ALPHA", new AiDesignRequest("Update the performance heading based on this screenshot.", [],
            [new AiDesignImage("reference.png", "data:image/png;base64,iVBORw0KGgo=")]), item => { events.Add(item); return Task.CompletedTask; }, CancellationToken.None);
        await agent.RunAsync("ALPHA", new AiDesignRequest("Continue the prior edit and refine that heading again.",
            [new AiConversationTurn("user", "Update the performance heading based on this screenshot."), new AiConversationTurn("assistant", "I updated the investor overview heading.")], []),
            item => { events.Add(item); return Task.CompletedTask; }, CancellationToken.None);

        var draft = await designs.GetDraftAsync("ALPHA", CancellationToken.None);
        Assert.Contains("Second turn market detail", draft.Template);
        Assert.Equal(2, (await designs.GetCheckpointsAsync("ALPHA", CancellationToken.None)).Count);
        Assert.Equal(5, handler.RequestCount); // model catalog plus inspection/edit passes for two turns
        Assert.Contains(events, item => item.Type == "tool_start");
        Assert.Contains(events, item => item.Type == "complete" && JsonSerializer.Serialize(item.Data).Contains("\"savedDraft\":true", StringComparison.OrdinalIgnoreCase));
        Assert.True(handler.SawImageInput);
        Assert.DoesNotContain("OPENROUTER_API_KEY", handler.LastChatRequestBody, StringComparison.Ordinal);
        Assert.Null(await designs.GetPublicationStatusAsync("ALPHA", CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "Mock")]
    public async Task Chat_mode_sends_verified_context_without_tools_and_preserves_draft_and_datasets()
    {
        var storage = new MemoryFileStorage();
        var companies = new CompanyService(storage);
        await companies.CreateAsync(new CompanyInput("ALPHA", "Alpha Company", "Fixture profile"), CancellationToken.None);
        var runtime = Options.Create(new FactsheetRuntimeOptions());
        var designs = CreateDesignService(storage, companies, runtime);
        var before = await designs.GetDraftAsync("ALPHA", CancellationToken.None);
        var datasets = new PublishedDatasetStore(storage, companies, runtime);
        await datasets.WriteVersionAsync("ALPHA", "annual", "v1", "{\"revenue\":987654321}", CancellationToken.None);
        await datasets.PublishVersionAsync("ALPHA", "annual", "v1", CancellationToken.None);
        var openRouterOptions = Options.Create(new OpenRouterOptions { ApiKey = "mock-only-key", Model = "mock/factsheet-read-only" });
        var handler = new ChatFixtureHandler();
        using var http = new HttpClient(handler);
        var agent = new AiDesignAgentService(new OpenRouterClient(http, openRouterOptions), openRouterOptions, companies,
            new CompanyMarketSettingsService(storage), designs, new DataSourceRegistry(), storage, datasets,
            CreatePageService(storage, companies, designs, runtime), NullLogger<AiDesignAgentService>.Instance);
        var events = new List<AiDesignEvent>();

        await agent.RunAsync("ALPHA", new AiDesignRequest("Explain the current layout.", [], [], Mode: "chat"),
            item => { events.Add(item); return Task.CompletedTask; }, CancellationToken.None);

        Assert.Equal(before, await designs.GetDraftAsync("ALPHA", CancellationToken.None));
        Assert.Empty(await designs.GetCheckpointsAsync("ALPHA", CancellationToken.None));
        Assert.Equal("987654321", (await datasets.GetAsync("ALPHA", "annual", CancellationToken.None))!.Data.GetProperty("revenue").GetRawText());
        Assert.DoesNotContain("987654321", handler.LastChatRequestBody, StringComparison.Ordinal);
        using var request = JsonDocument.Parse(handler.LastChatRequestBody);
        Assert.Equal("none", request.RootElement.GetProperty("tool_choice").GetString());
        Assert.False(request.RootElement.TryGetProperty("tools", out _));
        Assert.Contains(events, item => item.Type == "plan");
        Assert.Contains(events, item => item.Type == "complete" && JsonSerializer.Serialize(item.Data).Contains("\"savedDraft\":false", StringComparison.OrdinalIgnoreCase));
    }

    private static DesignService CreateDesignService(IFileStorage storage, CompanyService companies, IOptions<FactsheetRuntimeOptions> options) =>
        new(storage, companies, new TemplateValidator(options), new CssValidator(options), new BindingsValidator(options), new ChartConfigValidator(options));

    private static FactsheetPageService CreatePageService(IFileStorage storage, CompanyService companies, DesignService designs, IOptions<FactsheetRuntimeOptions> options)
    {
        var graphQl = new EurolandGraphQlClient(new HttpClient(new NoNetworkHandler()), Options.Create(new EurolandGraphQlOptions()), new GraphQlDocumentCatalog());
        var market = new MarketDataService(new CompanyMarketSettingsService(storage), companies, graphQl, Options.Create(new EurolandGraphQlOptions()));
        var resolver = new DataResolver(new DataSourceRegistry(), companies, market, new PublishedDatasetStore(storage, companies, options), new CompanyContentService(storage, companies), options);
        return new FactsheetPageService(designs, new BindingsValidator(options), new ChartConfigValidator(options), resolver,
            new ScribanRenderer(options), new HtmlSanitizer(), options);
    }

    private static string ModelCatalog() => JsonSerializer.Serialize(new
    {
        data = new[] { new { id = "mock/factsheet-vision-editor", architecture = new { input_modalities = new[] { "text", "image" }, output_modalities = new[] { "text" } }, context_length = 32_768, supported_parameters = new[] { "tools", "max_tokens" } } }
    });

    private static string ToolCall(string id, string name, object arguments) => JsonSerializer.Serialize(new
    {
        id,
        type = "function",
        function = new { name, arguments = JsonSerializer.Serialize(arguments) }
    });

    private static HttpResponseMessage Stream(IReadOnlyList<string> calls)
    {
        var toolCalls = calls.Select((raw, index) => JsonSerializer.Deserialize<JsonElement>(raw) is var call
            ? new { index, id = call.GetProperty("id").GetString(), type = call.GetProperty("type").GetString(), function = new { name = call.GetProperty("function").GetProperty("name").GetString(), arguments = call.GetProperty("function").GetProperty("arguments").GetString() } }
            : throw new InvalidOperationException()).ToArray();
        var json = JsonSerializer.Serialize(new { choices = new[] { new { delta = new { tool_calls = toolCalls }, finish_reason = "tool_calls" } } });
        var sse = $"data: {json}\n\n" + "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5,\"total_tokens\":15}}\n\n" + "data: [DONE]\n\n";
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
    }

    private sealed class AgentFixtureHandler : HttpMessageHandler
    {
        private int completionCount;
        public int RequestCount { get; private set; }
        public string LastChatRequestBody { get; private set; } = string.Empty;
        public bool SawImageInput { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            if (request.Method == HttpMethod.Get) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ModelCatalog(), Encoding.UTF8, "application/json") };
            LastChatRequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            SawImageInput |= LastChatRequestBody.Contains("image_url", StringComparison.Ordinal);
            completionCount++;
            if (completionCount is 1 or 3)
            {
                var calls = new List<string> { ToolCall("inspect_context", "get_company_context", new { }), ToolCall("list_files", "list_design_files", new { }) };
                foreach (var file in new[] { "template.scriban", "style.css", "bindings.json", "charts.json" })
                    calls.Add(ToolCall($"read_{file}", "read_design_file", new { file }));
                calls.Add(ToolCall("sources", "get_data_sources", new { }));
                calls.Add(ToolCall("schemas", "get_dataset_schema", new { }));
                calls.Add(ToolCall("metrics", "get_available_metrics", new { }));
                return Stream(calls);
            }

            var search = completionCount == 2 ? "Historical performance" : "Updated investor overview";
            var replacement = completionCount == 2 ? "Updated investor overview" : "Second turn market detail";
            return Stream([
                ToolCall("patch_template", "patch_design_file", new { file = "template.scriban", search, replace = replacement }),
                ToolCall("validate", "validate_design", new { }),
                ToolCall("render", "render_preview", new { }),
                ToolCall("save", "save_checkpoint", new { })
            ]);
        }
    }

    private sealed class ChatFixtureHandler : HttpMessageHandler
    {
        public string LastChatRequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                var catalog = JsonSerializer.Serialize(new
                {
                    data = new[] { new { id = "mock/factsheet-read-only", architecture = new { input_modalities = new[] { "text", "image" }, output_modalities = new[] { "text" } }, context_length = 32_768, supported_parameters = new[] { "tools", "max_tokens" } } }
                });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(catalog, Encoding.UTF8, "application/json") };
            }

            LastChatRequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"The layout is a compact factsheet.\"}}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":20,\"completion_tokens\":8,\"total_tokens\":28}}\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream")
            };
        }
    }

    private sealed class NoNetworkHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This test must not make live market data requests.");
    }

    private sealed class MemoryFileStorage : IFileStorage
    {
        private readonly Dictionary<string, string> files = new(StringComparer.Ordinal);
        public Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); files.TryGetValue(relativePath, out var contents); return Task.FromResult(contents);
        }
        public Task WriteTextAsync(string relativePath, string contents, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); files[relativePath] = contents; return Task.CompletedTask;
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
            cancellationToken.ThrowIfCancellationRequested(); var prefix = relativePath.TrimEnd('/') + "/";
            IReadOnlyList<string> result = files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).Select(path => path[prefix.Length..].Split('/')[0]).Distinct(StringComparer.Ordinal).ToArray();
            return Task.FromResult(result);
        }
        public Task DeleteDirectoryAsync(string relativePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested(); var prefix = relativePath.TrimEnd('/') + "/";
            foreach (var path in files.Keys.Where(path => path.StartsWith(prefix, StringComparison.Ordinal)).ToArray()) files.Remove(path);
            return Task.CompletedTask;
        }
    }
}
