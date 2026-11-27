using Factsheet.Web.Companies;
using Factsheet.Web.Ai;
using Factsheet.Web.Factsheets;
using Factsheet.Web.GraphQL;
using Factsheet.Web.MarketData;
using Factsheet.Web.Security;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
});

var configuredDataPath = builder.Configuration["Storage:RootPath"]
    ?? Environment.GetEnvironmentVariable("FACTSHEET_DATA_PATH")
    ?? "data";
var dataPath = Path.IsPathRooted(configuredDataPath)
    ? configuredDataPath
    : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, configuredDataPath));

builder.Services.AddHealthChecks();
builder.AddManagementSecurity();
builder.Services.AddSingleton<IFileStorage>(_ => new LocalFileStorage(dataPath));
builder.Services.AddSingleton<CompanyService>();
builder.Services.AddSingleton<CompanyMarketSettingsService>();
builder.Services.AddSingleton<GraphQlDocumentCatalog>();
builder.Services.Configure<EurolandGraphQlOptions>(builder.Configuration.GetSection(EurolandGraphQlOptions.SectionName));
builder.Services.AddHttpClient<EurolandGraphQlClient>((serviceProvider, client) =>
{
    var options = serviceProvider.GetRequiredService<IOptions<EurolandGraphQlOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 1, 120));
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
builder.Services.AddScoped<MarketDataService>();
builder.Services.Configure<FactsheetRuntimeOptions>(builder.Configuration.GetSection(FactsheetRuntimeOptions.SectionName));
builder.Services.AddSingleton<TemplateValidator>();
builder.Services.AddSingleton<CssValidator>();
builder.Services.AddSingleton<BindingsValidator>();
builder.Services.AddSingleton<ChartConfigValidator>();
builder.Services.AddSingleton<DesignService>();
builder.Services.AddSingleton<DataSourceRegistry>();
builder.Services.AddSingleton<PublishedDatasetStore>();
builder.Services.AddSingleton<CompanyContentService>();
builder.Services.AddSingleton<HtmlSanitizer>();
builder.Services.AddSingleton<ScribanRenderer>();
builder.Services.AddSingleton<CompanyPublicationLock>();
builder.Services.AddSingleton<ReleaseBindingValidator>();
builder.Services.AddScoped<DataResolver>();
builder.Services.AddScoped<PublicationService>();
builder.Services.AddScoped<FactsheetPageService>();
builder.Services.AddScoped<VisualDesignService>();
builder.Services.Configure<OpenRouterOptions>(options =>
{
    options.ApiKey = Environment.GetEnvironmentVariable("OPENROUTER_API_KEY");
    options.Model = Environment.GetEnvironmentVariable("OPENROUTER_MODEL");
});
builder.Services.AddHttpClient<OpenRouterClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false });
builder.Services.AddScoped<AiDesignAgentService>();
builder.Services.AddSingleton<DesignerChatHistoryService>();

var app = builder.Build();

app.UseManagementSecurity();
app.UseStaticFiles();
app.MapHealthChecks("/health");
app.MapManagementSessions();
app.MapGet("/vendor/highcharts/highcharts.js", async (IFileStorage storage, HttpContext context, CancellationToken cancellationToken) =>
{
    var source = await storage.ReadTextAsync("assets/highcharts.js", cancellationToken);
    if (source is null || source.Length > 1_000_000) return Results.NotFound();
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Cache-Control"] = "no-store";
    return Results.Content(source, "application/javascript; charset=utf-8");
});

var companies = app.MapGroup("/api/companies");
companies.MapGet("/", async (CompanyService service, ManagementAccounts accounts, HttpContext context, CancellationToken cancellationToken) =>
{
    var account = accounts.Find(context.User)!;
    return Results.Ok(await service.ListAsync(cancellationToken, account.CanAccess));
}).WithMetadata(ManagementAccess.SignedIn);
companies.MapGet("/{companyCode}", async (string companyCode, CompanyService service, CancellationToken cancellationToken) =>
{
    if (!CompanyCode.TryNormalize(companyCode, out var normalized))
    {
        return Results.ValidationProblem(CompanyCode.ValidationErrors(companyCode));
    }

    var company = await service.GetAsync(normalized, cancellationToken);
    return company is null ? Results.NotFound() : Results.Ok(company);
});
companies.MapGet("/{companyCode}/content", async (string companyCode, CompanyContentService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Json(await service.GetAsync(companyCode, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (FactsheetDataException exception)
    {
        return Results.BadRequest(new { message = exception.Message });
    }
});
companies.MapPut("/{companyCode}/content", async (string companyCode, CompanyContentInput input, CompanyContentService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Json(await service.SaveAsync(companyCode, input.Content, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (FactsheetDataException exception)
    {
        return Results.BadRequest(new { message = exception.Message });
    }
});
companies.MapPost("/", async (CompanyInput input, CompanyService service, CancellationToken cancellationToken) =>
{
    try
    {
        var company = await service.CreateAsync(input, cancellationToken);
        return Results.Created($"/api/companies/{company.CompanyCode}", company);
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (CompanyConflictException exception)
    {
        return Results.Conflict(new { message = exception.Message });
    }
});
companies.MapPut("/{companyCode}", async (string companyCode, CompanyInput input, CompanyService service, CancellationToken cancellationToken) =>
{
    if (!CompanyCode.TryNormalize(companyCode, out var normalized))
    {
        return Results.ValidationProblem(CompanyCode.ValidationErrors(companyCode));
    }

    try
    {
        var company = await service.UpdateAsync(normalized, input, cancellationToken);
        return company is null ? Results.NotFound() : Results.Ok(company);
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (CompanyConflictException exception)
    {
        return Results.Conflict(new { message = exception.Message });
    }
});
companies.MapDelete("/{companyCode}", async (string companyCode, CompanyService service, CompanyPublicationLock publicationLock, CancellationToken cancellationToken) =>
{
    if (!CompanyCode.TryNormalize(companyCode, out var normalized))
    {
        return Results.ValidationProblem(CompanyCode.ValidationErrors(companyCode));
    }

    var gate = publicationLock.For(normalized);
    await gate.WaitAsync(cancellationToken);
    try
    {
        return await service.DeleteAsync(normalized, cancellationToken) ? Results.NoContent() : Results.NotFound();
    }
    finally
    {
        gate.Release();
    }
}).WithMetadata(ManagementAccess.AdminOnly);

var market = app.MapGroup("/api/market");
companies.MapPost("/onboard", async (CompanyOnboardingRequest request, MarketDataService service, CancellationToken cancellationToken) =>
{
    try
    {
        if (request.InstrumentId is null)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["instrumentId"] = ["InstrumentId is required."] });
        }

        var result = await service.CreateValidatedCompanyAsync(request.CompanyCode, request.InstrumentId.Value, request.Description, cancellationToken);
        return Results.Created($"/api/companies/{result.Company.CompanyCode}", result);
    }
    catch (CompanyConflictException exception)
    {
        return Results.Conflict(new { message = exception.Message });
    }
    catch (Exception exception) when (exception is MarketDataInputException or GraphQlException)
    {
        return ToMarketError(exception);
    }
});
market.MapPost("/validate", async (MarketValidationRequest request, MarketDataService service, CancellationToken cancellationToken) =>
{
    try
    {
        if (request.InstrumentId is null)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["instrumentId"] = ["InstrumentId is required."] });
        }

        return Results.Ok(await service.ValidateInstrumentAsync(request.CompanyCode ?? string.Empty, request.InstrumentId.Value, cancellationToken));
    }
    catch (Exception exception) when (exception is MarketDataInputException or GraphQlException)
    {
        return ToMarketError(exception);
    }
});
market.MapPost("/resolve", async (MarketInstrumentResolutionRequest request, MarketDataService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await service.ResolveInstrumentAsync(request.CompanyCode ?? string.Empty, cancellationToken));
    }
    catch (Exception exception) when (exception is MarketDataInputException or GraphQlException)
    {
        return ToMarketError(exception);
    }
});
market.MapGet("/{companyCode}/details", async (string companyCode, MarketDataService service, CancellationToken cancellationToken) =>
    await MarketEndpointAsync(() => service.GetDetailsAsync(companyCode, cancellationToken)));
market.MapGet("/{companyCode}/quote", async (string companyCode, MarketDataService service, CancellationToken cancellationToken) =>
    await MarketEndpointAsync(() => service.GetQuoteAsync(companyCode, cancellationToken)));
market.MapGet("/{companyCode}/history", async (string companyCode, DateTimeOffset? from, DateTimeOffset? to, MarketDataService service, CancellationToken cancellationToken) =>
    await MarketEndpointAsync(() => service.GetHistoryAsync(companyCode, from, to, cancellationToken)));
market.MapGet("/{companyCode}/settings", async (string companyCode, CompanyService companyService, CompanyMarketSettingsService settingsService, CancellationToken cancellationToken) =>
{
    if (!CompanyCode.TryNormalize(companyCode, out var normalized))
    {
        return Results.ValidationProblem(CompanyCode.ValidationErrors(companyCode));
    }

    if (await companyService.GetAsync(normalized, cancellationToken) is null)
    {
        return Results.NotFound();
    }

    return Results.Ok(await settingsService.GetAsync(normalized, cancellationToken));
});
market.MapPut("/{companyCode}/settings", async (string companyCode, MarketValidationRequest request, MarketDataService service, CancellationToken cancellationToken) =>
{
    try
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(companyCode, request.CompanyCode))
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["companyCode"] = ["The route CompanyCode and request CompanyCode must match."] });
        }

        if (request.InstrumentId is null)
        {
            throw new MarketDataInputException(new Dictionary<string, string[]> { ["instrumentId"] = ["InstrumentId is required."] });
        }

        return Results.Ok(await service.SaveValidatedSettingsAsync(companyCode, request.InstrumentId.Value, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (Exception exception) when (exception is MarketDataInputException or GraphQlException)
    {
        return ToMarketError(exception);
    }
});

var designs = app.MapGroup("/api/designs");
designs.MapGet("/{companyCode}/structure", async (string companyCode, VisualDesignService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await service.GetStructureAsync(companyCode, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (DesignValidationException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["design"] = exception.Errors.ToArray() });
    }
    catch (FactsheetDataException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
    catch (FactsheetRenderTimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout);
    }
    catch (Scriban.Syntax.ScriptRuntimeException)
    {
        return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Draft template could not render.");
    }
});
designs.MapPost("/{companyCode}/visual-edit", async (string companyCode, VisualEditRequest input, VisualDesignService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await service.ApplyEditAsync(companyCode, input, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (VisualRevisionConflictException exception)
    {
        return Results.Conflict(new { message = exception.Message, code = "stale_revision" });
    }
    catch (VisualEditException exception)
    {
        return Results.UnprocessableEntity(new { message = exception.Message, code = "visual_edit_not_supported" });
    }
    catch (DesignValidationException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["design"] = exception.Errors.ToArray() });
    }
    catch (FactsheetDataException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});
designs.MapGet("/{companyCode}", async (string companyCode, DesignService service, PublicationService releases, IOptions<FactsheetRuntimeOptions> runtime, CancellationToken cancellationToken) =>
{
    try
    {
        var draft = await service.GetDraftAsync(companyCode, cancellationToken);
        var release = await releases.GetAsync(companyCode, cancellationToken);
        var publication = release.DesignVersion is { } revision ? new { revision, release.PublishedAt } : null;
        return Results.Ok(new { design = draft, publication, previewEnabled = runtime.Value.PreviewEnabled });
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (DesignValidationException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["design"] = exception.Errors.ToArray() });
    }
    catch (FactsheetDataException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway);
    }
});
designs.MapPut("/{companyCode}", async (string companyCode, DesignDocument document, DesignService service, CancellationToken cancellationToken) =>
{
    try
    {
        await service.SaveDraftAsync(companyCode, document, cancellationToken);
        return Results.NoContent();
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (DesignValidationException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["design"] = exception.Errors.ToArray() });
    }
});
app.MapPublicationEndpoints(designs);
designs.MapGet("/{companyCode}/checkpoints", async (string companyCode, DesignService service, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await service.GetCheckpointsAsync(companyCode, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (FactsheetDataException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status500InternalServerError);
    }
});
designs.MapGet("/{companyCode}/checkpoints/{revision}", async (string companyCode, string revision, DesignService service, CancellationToken cancellationToken) =>
{
    try
    {
        var checkpoint = await service.GetCheckpointAsync(companyCode, revision, cancellationToken);
        return checkpoint is null ? Results.NotFound() : Results.Ok(checkpoint);
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (FactsheetDataException exception)
    {
        return Results.BadRequest(new { message = exception.Message });
    }
});
designs.MapPost("/{companyCode}/checkpoints/{revision}/restore", async (string companyCode, string revision, DesignService service, CancellationToken cancellationToken) =>
{
    try
    {
        var checkpoint = await service.RestoreCheckpointAsync(companyCode, revision, cancellationToken);
        return checkpoint is null ? Results.NotFound() : Results.Ok(checkpoint);
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (DesignValidationException exception)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["design"] = exception.Errors.ToArray() });
    }
    catch (FactsheetDataException exception)
    {
        return Results.BadRequest(new { message = exception.Message });
    }
});
designs.MapGet("/{companyCode}/chat-history", async (string companyCode, DesignerChatHistoryService history, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await history.GetAsync(companyCode, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (FactsheetDataException exception)
    {
        return Results.BadRequest(new { message = exception.Message });
    }
});
designs.MapPut("/{companyCode}/chat-history", async (string companyCode, DesignerChatHistoryInput input, DesignerChatHistoryService history, CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await history.SaveAsync(companyCode, input, cancellationToken));
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (CompanyInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
    catch (MarketDataInputException exception)
    {
        return Results.ValidationProblem(exception.Errors);
    }
});

var aiDesign = app.MapGroup("/api/ai/design");
aiDesign.MapPost("/{companyCode}/stream", async (string companyCode, AiDesignRequest request, AiDesignAgentService agent, HttpContext context, ILoggerFactory loggerFactory) =>
{
    context.Response.StatusCode = StatusCodes.Status200OK;
    context.Response.ContentType = "text/event-stream; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache, no-store";
    context.Response.Headers.Append("X-Accel-Buffering", "no");
    var logger = loggerFactory.CreateLogger("Factsheet.AiDesignSse");

    async Task SendEventAsync(AiDesignEvent item)
    {
        await context.Response.WriteAsync($"event: {item.Type}\ndata: {System.Text.Json.JsonSerializer.Serialize(item.Data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))}\n\n", context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
    }

    try
    {
        await agent.RunAsync(companyCode, request, SendEventAsync, context.RequestAborted);
    }
    catch (AiDesignAgentException exception)
    {
        await SendEventAsync(new AiDesignEvent("error", new { code = exception.Code, message = exception.Message, retryable = exception.Retryable }));
    }
    catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
    {
        // The browser disconnected; stop provider and tool work with the request token.
    }
    catch (Exception exception)
    {
        logger.LogError(exception, "The design agent failed for company {CompanyCode}.", companyCode);
        await SendEventAsync(new AiDesignEvent("error", new { code = "agent_failed", message = "The design agent could not complete this request.", retryable = false }));
    }
});

app.MapGet("/embed/{companyCode}/style.css", (string companyCode, string? rev, DesignService designs, PublicationService releases, HttpContext context, CancellationToken cancellationToken) =>
    ServeFactsheetCssAsync(companyCode, false, rev, designs, releases, context, cancellationToken));
app.MapGet("/preview/{companyCode}/style.css", async (string companyCode, DesignService designs, PublicationService releases, IOptions<FactsheetRuntimeOptions> runtime, HttpContext context, CancellationToken cancellationToken) =>
{
    if (!runtime.Value.PreviewEnabled) return Results.NotFound();
    return await ServeFactsheetCssAsync(companyCode, true, null, designs, releases, context, cancellationToken);
});
app.MapGet("/embed/{companyCode}/{language?}", async (string companyCode, string? language, FactsheetPageService pages, HttpContext context, CancellationToken cancellationToken) =>
{
    try
    {
        if (!CompanyCode.TryNormalize(companyCode, out _)) return Results.NotFound();
        var rendered = await pages.RenderPublishedAsync(companyCode, cancellationToken, language ?? "en");
        if (rendered is null) return Results.NotFound();
        ApplyFactsheetHeaders(context, false, pages.GetAllowedOrigins());
        return Results.Content(rendered.Html, "text/html; charset=utf-8");
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (DesignValidationException exception)
    {
        return Results.Problem(string.Join("; ", exception.Errors), statusCode: StatusCodes.Status422UnprocessableEntity, title: "Published factsheet design is invalid.");
    }
    catch (FactsheetDataException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway, title: "Factsheet data is unavailable.");
    }
    catch (FactsheetRenderTimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout, title: "Factsheet render timed out.");
    }
    catch (Scriban.Syntax.ScriptRuntimeException)
    {
        return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "The published template could not render.");
    }
});
app.MapGet("/preview/{companyCode}", async (string companyCode, string? editorSession, FactsheetPageService pages, IOptions<FactsheetRuntimeOptions> runtime, HttpContext context, CancellationToken cancellationToken) =>
{
    if (!runtime.Value.PreviewEnabled) return Results.NotFound();
    try
    {
        var rendered = await pages.RenderDraftAsync(companyCode, cancellationToken, editorSession);
        ApplyFactsheetHeaders(context, true, []);
        return Results.Content(rendered.Html, "text/html; charset=utf-8");
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (DesignValidationException exception)
    {
        return Results.Problem(string.Join("; ", exception.Errors), statusCode: StatusCodes.Status422UnprocessableEntity, title: "Draft factsheet design is invalid.");
    }
    catch (FactsheetDataException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status502BadGateway, title: "Factsheet data is unavailable.");
    }
    catch (FactsheetRenderTimeoutException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status504GatewayTimeout, title: "Factsheet render timed out.");
    }
    catch (Scriban.Syntax.ScriptRuntimeException exception)
    {
        return Results.Problem(exception.Message, statusCode: StatusCodes.Status422UnprocessableEntity, title: "The draft template could not render.");
    }
});

app.MapFallback("/api/{**path}", () => Results.NotFound());
app.MapFallback("/embed/{**path}", () => Results.NotFound());
app.MapFallback("/preview/{**path}", () => Results.NotFound());
app.MapFallbackToFile("/login", "index.html").WithMetadata(ManagementAccess.Page).AllowAnonymous();
app.MapFallbackToFile("/index.html", "index.html").WithMetadata(ManagementAccess.Page);
app.MapFallbackToFile("/designer/{companyCode:nonfile}", "index.html").WithMetadata(ManagementAccess.Page);
app.MapFallbackToFile("/data/{companyCode:nonfile}", "index.html").WithMetadata(ManagementAccess.Page);
app.MapFallbackToFile("/settings/{companyCode:nonfile}", "index.html").WithMetadata(ManagementAccess.Page);
app.MapFallbackToFile("index.html").WithMetadata(ManagementAccess.Page);
app.Run();

static async Task<IResult> MarketEndpointAsync<T>(Func<Task<T>> action)
{
    try
    {
        return Results.Ok(await action());
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound(new { message = "Company does not exist." });
    }
    catch (MarketSettingsMissingException exception)
    {
        return Results.Conflict(new { message = exception.Message, code = "instrument_not_configured" });
    }
    catch (InstrumentNotFoundException exception)
    {
        return Results.NotFound(new { message = exception.Message, code = "instrument_not_found" });
    }
    catch (Exception exception) when (exception is MarketDataInputException or GraphQlException)
    {
        return ToMarketError(exception);
    }
}

static IResult ToMarketError(Exception exception) => exception switch
{
    MarketDataInputException input => Results.ValidationProblem(input.Errors),
    GraphQlTimeoutException timeout => Results.Problem(timeout.Message, statusCode: StatusCodes.Status504GatewayTimeout, title: "Market data timeout"),
    GraphQlResponseException response => Results.Problem(
        $"GraphQL errors: {string.Join("; ", response.Errors)}",
        statusCode: StatusCodes.Status502BadGateway,
        title: "Market data query failed",
        extensions: new Dictionary<string, object?> { ["upstreamStatusCode"] = response.UpstreamStatusCode, ["errors"] = response.Errors }),
    GraphQlException graphQl => Results.Problem(graphQl.Message, statusCode: StatusCodes.Status502BadGateway, title: "Market data request failed"),
    _ => Results.Problem("Market data request failed.", statusCode: StatusCodes.Status502BadGateway)
};

static async Task<IResult> ServeFactsheetCssAsync(string companyCode, bool draft, string? revision, DesignService designs,
    PublicationService releases, HttpContext context, CancellationToken cancellationToken)
{
    try
    {
        if (!CompanyCode.TryNormalize(companyCode, out _)) return Results.NotFound();
        string? css;
        if (draft)
        {
            css = (await designs.GetDraftAsync(companyCode, cancellationToken)).Style;
        }
        else
        {
            var active = await releases.GetAsync(companyCode, cancellationToken);
            if (active.DesignVersion is null || revision != active.DesignVersion) return Results.NotFound();
            css = (await designs.GetVersionAsync(companyCode, revision, cancellationToken))?.Style;
        }
        if (css is null) return Results.NotFound();
        context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'self'";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Cache-Control"] = draft ? "no-store" : "public, max-age=31536000, immutable";
        return Results.Content(css, "text/css; charset=utf-8");
    }
    catch (CompanyNotFoundException)
    {
        return Results.NotFound();
    }
    catch (DesignValidationException exception)
    {
        return Results.Problem(string.Join("; ", exception.Errors), statusCode: StatusCodes.Status422UnprocessableEntity, title: "Factsheet style is invalid.");
    }
    catch (FactsheetDataException)
    {
        return Results.NotFound();
    }
}

static void ApplyFactsheetHeaders(HttpContext context, bool draft, IReadOnlyList<string> allowedOrigins)
{
    var frameAncestors = string.Join(' ', new[] { "'self'" }.Concat(allowedOrigins));
    context.Response.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self'; connect-src 'none'; font-src 'self'; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors {frameAncestors}";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Cache-Control"] = draft ? "no-store" : "public, no-cache";
}



public sealed record CompanyContentInput(System.Text.Json.JsonElement Content);
