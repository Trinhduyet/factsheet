using System.Text.Json;
using System.Text.Encodings.Web;
using Factsheet.Web.Companies;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.Factsheets;

public sealed record RenderedFactsheet(string CompanyCode, string Html, string Css, string Revision, IReadOnlyList<VisualNode>? Tree = null);

public sealed class FactsheetPageService(
    DesignService designs,
    BindingsValidator bindingsValidator,
    ChartConfigValidator chartValidator,
    DataResolver dataResolver,
    ScribanRenderer scriban,
    HtmlSanitizer sanitizer,
    IOptions<FactsheetRuntimeOptions> options,
    PublicationService? publication = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Default
    };

    public async Task<RenderedFactsheet?> RenderPublishedAsync(string companyCode, CancellationToken cancellationToken, string language = "en")
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(language, @"\A[a-zA-Z]{2,3}(?:-[a-zA-Z0-9]{2,8}){0,3}\z"))
            return null;
        language = language.ToLowerInvariant();

        if (publication is not null)
        {
            var manifest = await publication.GetAsync(companyCode, cancellationToken);
            if (manifest.DesignVersion is null) return null;
            var document = await designs.GetVersionAsync(manifest.CompanyCode, manifest.DesignVersion, cancellationToken)
                ?? throw new FactsheetDataException("The published design version is missing.");
            return await RenderAsync(manifest.CompanyCode, document, manifest.DesignVersion, false, cancellationToken, language, manifest.DatasetVersions);
        }

        var result = await designs.GetPublishedAsync(companyCode, cancellationToken);
        return result is null ? null : await RenderAsync(companyCode, result.Value.Document, result.Value.Publication.Revision, false, cancellationToken, language);
    }

    public async Task<RenderedFactsheet> RenderDraftAsync(string companyCode, CancellationToken cancellationToken, string? editorSession = null)
    {
        var draft = await designs.GetDraftAsync(companyCode, cancellationToken);
        return await RenderDocumentAsync(companyCode, draft, cancellationToken, editorSession);
    }

    public Task<RenderedFactsheet> RenderDocumentAsync(string companyCode, DesignDocument document, CancellationToken cancellationToken, string? editorSession = null) =>
        RenderAsync(companyCode, document, VisualDesignService.RevisionFor(document), true, cancellationToken, editorSession: editorSession);

    private async Task<RenderedFactsheet> RenderAsync(string companyCode, DesignDocument document, string revision, bool draft,
        CancellationToken cancellationToken, string language = "en", IReadOnlyDictionary<string, string>? datasetVersions = null, string? editorSession = null)
    {
        if (!CompanyCode.TryNormalize(companyCode, out var normalized))
        {
            throw new CompanyInputException(CompanyCode.ValidationErrors(companyCode));
        }

        var (bindings, bindingErrors) = bindingsValidator.Validate(document.Bindings);
        if (bindings is null) throw new DesignValidationException(bindingErrors);
        var (charts, chartErrors) = chartValidator.Validate(document.Charts, bindings);
        if (charts is null) throw new DesignValidationException(chartErrors);
        var cssErrors = new CssValidator(options).Validate(document.Style);
        if (cssErrors.Count != 0) throw new DesignValidationException(cssErrors);

        var resolved = await dataResolver.ResolveAsync(normalized, bindings, cancellationToken, datasetVersions);
        if (!resolved.Globals.ContainsKey("language"))
            resolved.Globals["language"] = language;
        var body = await scriban.RenderAsync(document.Template, resolved.Globals, cancellationToken);
        body = sanitizer.Sanitize(body);
        IReadOnlyList<VisualNode>? tree = null;
        if (draft && editorSession is not null)
        {
            if (!Guid.TryParseExact(editorSession, "D", out var session))
                throw new DesignValidationException(["The editor session is invalid."]);
            editorSession = session.ToString("D");
            (body, tree) = VisualMetadata.Annotate(body, bindings, charts);
        }
        var dataJson = JsonSerializer.Serialize(new
        {
            charts = charts.Charts,
            sources = resolved.Sources,
            allowedParentOrigins = draft ? [] : GetAllowedOrigins()
        }, JsonOptions).Replace("<", "\\u003c", StringComparison.Ordinal)
            .Replace(">", "\\u003e", StringComparison.Ordinal)
            .Replace("&", "\\u0026", StringComparison.Ordinal);

        var optionsValue = options.Value;
        var highchartsPath = NormalizeHighchartsPath(optionsValue.HighchartsScriptPath);
        var stylesheet = draft ? $"<link rel=\"stylesheet\" href=\"/preview/{normalized}/style.css\">"
            : $"<style>{document.Style}</style>";
        var editorAssets = tree is null ? string.Empty : "<link rel=\"stylesheet\" href=\"/factsheet-inspector.css\"><script src=\"/factsheet-inspector.js\" defer></script>";
        var editorData = tree is null ? string.Empty : $"<script type=\"application/json\" id=\"factsheet-editor-data\">{JsonSerializer.Serialize(new { sessionId = editorSession, revision, tree }, JsonOptions)}</script>";
        var escapedCode = HtmlEncode(normalized);
        var html = $"<!doctype html><html lang=\"{language}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"referrer\" content=\"strict-origin-when-cross-origin\">{stylesheet}{editorAssets}<script src=\"{HtmlEncode(highchartsPath)}\" defer></script><script src=\"/factsheet-runtime.js\" defer></script><title>{escapedCode} Factsheet</title></head><body>{body}<script type=\"application/json\" id=\"factsheet-runtime-data\">{dataJson}</script>{editorData}</body></html>";
        return new RenderedFactsheet(normalized, html, document.Style, revision, tree);
    }

    public IReadOnlyList<string> GetAllowedOrigins() => options.Value.AllowedParentOrigins
        .Select(origin => Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && (uri.Scheme is "http" or "https")
            && uri.AbsolutePath == "/" && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo)
            ? uri.GetLeftPart(UriPartial.Authority)
            : null)
        .Where(origin => origin is not null)
        .Cast<string>()
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private static string NormalizeHighchartsPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("/", StringComparison.Ordinal)
            || path.StartsWith("//", StringComparison.Ordinal) || path.Contains("..", StringComparison.Ordinal)
            || path.Contains('\\') || path.Contains('?') || path.Contains('#'))
        {
            return "/vendor/highcharts/highcharts.js";
        }

        return path;
    }

    private static string HtmlEncode(string value) => System.Net.WebUtility.HtmlEncode(value);
}
