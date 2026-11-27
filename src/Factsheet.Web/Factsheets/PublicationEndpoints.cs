using Factsheet.Web.Companies;
using Factsheet.Web.MarketData;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.Factsheets;

internal static class PublicationEndpoints
{
    public static void MapPublicationEndpoints(this WebApplication app, RouteGroupBuilder designs)
    {
        app.MapGet("/api/releases/{companyCode}", (string companyCode, PublicationService service, CancellationToken ct) =>
            ExecuteAsync(async () => Results.Ok(await service.GetAsync(companyCode, ct))));

        designs.MapPost("/{companyCode}/validate", async (string companyCode, DesignDocument document,
            DesignService service, CompanyService companies, CancellationToken ct) =>
        {
            if (!CompanyCode.TryNormalize(companyCode, out var code) || await companies.GetAsync(code, ct) is null)
                return Results.NotFound();
            return ValidationResult(service.ValidateDocument(document));
        });
        designs.MapGet("/{companyCode}/versions", (string companyCode, DesignService service, CancellationToken ct) =>
            ExecuteAsync(async () => Results.Ok(await service.ListVersionsAsync(companyCode, ct))));
        designs.MapGet("/{companyCode}/versions/{version}", (string companyCode, string version, DesignService service, CancellationToken ct) =>
            ExecuteAsync(async () => await service.GetVersionAsync(companyCode, version, ct) is { } document
                ? Results.Ok(document) : Results.NotFound()));
        designs.MapPost("/{companyCode}/versions", (string companyCode, DesignVersionInput input, DesignService service, CancellationToken ct) =>
            ExecuteAsync(async () =>
            {
                if (input.Document is null) return ValidationResult(["A design document is required."]);
                var version = await service.CreateVersionAsync(companyCode, input.Document, ct);
                return Results.Created($"/api/designs/{Uri.EscapeDataString(companyCode)}/versions/{version.Version}", version);
            }));

        var datasets = app.MapGroup("/api/datasets/{companyCode}/{datasetCode}");
        datasets.MapGet("/", (string companyCode, string datasetCode, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () => await store.GetAsync(companyCode, datasetCode, ct) is { } dataset
                ? Results.Ok(dataset) : Results.NotFound()));
        datasets.MapGet("/draft", (string companyCode, string datasetCode, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () => await store.GetDraftAsync(companyCode, datasetCode, ct) is { } json
                ? Results.Ok(new { json }) : Results.NotFound()));
        datasets.MapPut("/draft", (string companyCode, string datasetCode, DatasetInput input, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () =>
            {
                var json = input.Json ?? string.Empty;
                await store.SaveDraftAsync(companyCode, datasetCode, json, ct);
                return Results.Ok(new { json });
            }));
        datasets.MapPost("/import", (string companyCode, string datasetCode, HttpContext context, CompanyService companies,
            IOptions<FactsheetRuntimeOptions> runtime, CancellationToken ct) =>
            ExecuteAsync(() => ImportWorkbookAsync(companyCode, datasetCode, context, companies, runtime.Value, ct)));
        datasets.MapPost("/validate", (string companyCode, string datasetCode, DatasetInput input,
            PublishedDatasetStore store, CompanyService companies, CancellationToken ct) =>
            ExecuteAsync(async () =>
            {
                if (!CompanyCode.TryNormalize(companyCode, out var code) || await companies.GetAsync(code, ct) is null)
                    return Results.NotFound();
                try
                {
                    store.ValidateDraft(datasetCode, input.Json ?? string.Empty);
                    return ValidationResult([]);
                }
                catch (FactsheetDataException exception)
                {
                    return ValidationResult([exception.Message]);
                }
            }));
        datasets.MapGet("/versions", (string companyCode, string datasetCode, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () => Results.Ok(await store.ListVersionsAsync(companyCode, datasetCode, ct))));
        datasets.MapGet("/versions/{version}", (string companyCode, string datasetCode, string version, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () => await store.GetVersionAsync(companyCode, datasetCode, version, ct) is { } dataset
                ? Results.Ok(dataset) : Results.NotFound()));
        datasets.MapPost("/versions", (string companyCode, string datasetCode, DatasetInput input, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () =>
            {
                var version = await store.CreateVersionAsync(companyCode, datasetCode, input.Json ?? string.Empty, ct);
                return Results.Created(DatasetVersionUrl(companyCode, datasetCode, version.Version), version);
            }));
        datasets.MapPut("/versions/{version}", (string companyCode, string datasetCode, string version, DatasetInput input, PublishedDatasetStore store, CancellationToken ct) =>
            ExecuteAsync(async () => Results.Created(DatasetVersionUrl(companyCode, datasetCode, version),
                await store.WriteVersionAsync(companyCode, datasetCode, version, input.Json ?? string.Empty, ct))));

        foreach (var operation in new[] { "publish", "rollback" })
        {
            var rollback = operation == "rollback";
            designs.MapPost($"/{{companyCode}}/{operation}", (string companyCode, SelectVersionInput input,
                PublicationService service, HttpContext context, CancellationToken ct) =>
                ExecuteAsync(async () => Results.Ok(await service.SelectDesignAsync(companyCode, input.Version ?? string.Empty,
                    input.ExpectedReleaseVersion, context.User.Identity?.Name ?? string.Empty, rollback, ct))));
            datasets.MapPost($"/{operation}", (string companyCode, string datasetCode, SelectVersionInput input,
                PublicationService service, HttpContext context, CancellationToken ct) =>
                ExecuteAsync(async () => Results.Ok(await service.SelectDatasetAsync(companyCode, datasetCode, input.Version ?? string.Empty,
                    input.ExpectedReleaseVersion, context.User.Identity?.Name ?? string.Empty, rollback, ct))));
        }
    }

    private static string DatasetVersionUrl(string companyCode, string datasetCode, string version) =>
        $"/api/datasets/{Uri.EscapeDataString(companyCode)}/{Uri.EscapeDataString(datasetCode)}/versions/{Uri.EscapeDataString(version)}";

    private static async Task<IResult> ImportWorkbookAsync(string companyCode, string datasetCode, HttpContext context,
        CompanyService companies, FactsheetRuntimeOptions runtime, CancellationToken ct)
    {
        if (!CompanyCode.TryNormalize(companyCode, out var code) || await companies.GetAsync(code, ct) is null)
            return Results.NotFound();
        if (!BindingsValidator.IsDatasetCode(datasetCode))
            return Results.BadRequest(new { message = "The dataset code is invalid." });

        var request = context.Request;
        if (!request.HasFormContentType || request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
            return Results.BadRequest(new { message = "Upload an Excel workbook using multipart form data." });

        const int maximumRequestBytes = ExcelDatasetImporter.MaximumUploadBytes + 16_384;
        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false } && (limit.MaxRequestBodySize is null || limit.MaxRequestBodySize > maximumRequestBytes))
            limit.MaxRequestBodySize = maximumRequestBytes;
        if (request.ContentLength > maximumRequestBytes)
            return WorkbookTooLarge();

        IFormCollection form;
        try
        {
            form = await request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = ExcelDatasetImporter.MaximumUploadBytes,
                ValueLengthLimit = 128,
                ValueCountLimit = 2,
                MemoryBufferThreshold = 64_000,
                MultipartHeadersLengthLimit = 4_096
            }, ct);
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return WorkbookTooLarge();
        }
        catch (InvalidDataException)
        {
            return Results.BadRequest(new { message = "Upload one valid workbook of up to 5 MB." });
        }

        if (form.Files.Count != 1 || form.Files.GetFile("file") is not { Length: > 0 } file
            || !string.Equals(Path.GetExtension(file.FileName), ".xlsx", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest(new { message = "Choose one Excel workbook with the .xlsx extension." });
        if (file.Length > ExcelDatasetImporter.MaximumUploadBytes) return WorkbookTooLarge();

        var worksheet = form["worksheet"];
        if (worksheet.Count > 1 || worksheet.ToString().Length > 31 || form.Keys.Any(key => key != "worksheet"))
            return Results.BadRequest(new { message = "Enter one valid worksheet name, up to 31 characters." });

        // ZipArchive seeks near the end of the upload. Give it a bounded, seekable stream
        // whose seek semantics are independent of the multipart section wrapper.
        using var stream = new MemoryStream((int)file.Length);
        await file.CopyToAsync(stream, ct);
        stream.Position = 0;
        var result = await ExcelDatasetImporter.ImportAsync(stream, worksheet.ToString(), runtime.MaximumFinancialDatasetBytes, ct);
        return Results.Ok(result);
    }

    private static IResult WorkbookTooLarge() =>
        Results.Json(new { message = "Upload an Excel workbook of up to 5 MB." }, statusCode: StatusCodes.Status413PayloadTooLarge);

    private static IResult ValidationResult(IReadOnlyList<string> errors)
    {
        var validation = new DesignSaveResult(errors.Count == 0, errors);
        return validation.Valid ? Results.Ok(validation) : Results.BadRequest(validation);
    }

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try
        {
            return await action();
        }
        catch (ReleaseConflictException exception)
        {
            return Results.Conflict(new { message = exception.Message, currentReleaseVersion = exception.CurrentReleaseVersion });
        }
        catch (ReleaseCompatibilityException exception)
        {
            return Results.UnprocessableEntity(new { message = exception.Message });
        }
        catch (DesignValidationException exception)
        {
            return ValidationResult(exception.Errors);
        }
        catch (CompanyInputException exception)
        {
            return Results.ValidationProblem(exception.Errors);
        }
        catch (Exception exception) when (exception is CompanyNotFoundException or DesignVersionNotFoundException or DatasetVersionNotFoundException)
        {
            return Results.NotFound(new { message = exception.Message });
        }
        catch (DatasetVersionConflictException exception)
        {
            return Results.Conflict(new { message = exception.Message });
        }
        catch (FactsheetDataException exception)
        {
            return Results.BadRequest(new { message = exception.Message });
        }
    }

    internal sealed record DatasetInput(string? Json);
    internal sealed record DesignVersionInput(DesignDocument? Document);
    internal sealed record SelectVersionInput(string? Version, string? ExpectedReleaseVersion);
}
