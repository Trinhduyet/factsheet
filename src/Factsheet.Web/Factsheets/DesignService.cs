using System.Text.Json;
using System.Text.RegularExpressions;
using Factsheet.Web.Companies;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;

namespace Factsheet.Web.Factsheets;

public sealed class DesignService(
    IFileStorage storage,
    CompanyService companies,
    TemplateValidator templates,
    CssValidator styles,
    BindingsValidator bindings,
    ChartConfigValidator charts)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex RevisionPattern = new(@"\A[a-f0-9]{32}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private const string CompanyRoot = "companies";
    private const int MaximumCheckpointsPerCompany = 50;
    private readonly SemaphoreSlim draftGate = new(1, 1);

    public static bool IsVersion(string? version) => version is not null && RevisionPattern.IsMatch(version);

    public async Task<DesignDocument> GetDraftAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        await draftGate.WaitAsync(cancellationToken);
        try
        {
            return await ReadDraftCoreAsync(code, cancellationToken);
        }
        finally
        {
            draftGate.Release();
        }
    }

    public async Task<DesignDocument> MutateDraftAsync(string companyCode, string expectedRevision,
        Func<DesignDocument, DesignDocument> mutation, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        await draftGate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadDraftCoreAsync(code, cancellationToken);
            if (!StringComparer.Ordinal.Equals(VisualDesignService.RevisionFor(current), expectedRevision))
                throw new VisualRevisionConflictException();
            var updated = mutation(current);
            Validate(updated);
            await WriteDraftCoreAsync(code, updated, "manual", null, cancellationToken);
            return updated;
        }
        finally
        {
            draftGate.Release();
        }
    }

    public async Task SaveDraftAsync(string companyCode, DesignDocument document, CancellationToken cancellationToken, string source = "manual", string? restoredFromRevision = null)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        Validate(document);
        await draftGate.WaitAsync(cancellationToken);
        try
        {
            await WriteDraftCoreAsync(code, document, NormalizeCheckpointSource(source), restoredFromRevision, cancellationToken);
        }
        finally
        {
            draftGate.Release();
        }
    }

    private async Task<DesignDocument> ReadDraftCoreAsync(string code, CancellationToken cancellationToken)
    {
        var values = await ReadDesignFilesAsync($"{CompanyRoot}/{code}", cancellationToken);
        var defaults = DefaultDocument(code);
        return new DesignDocument(values[0] ?? defaults.Template, values[1] ?? defaults.Style,
            values[2] ?? defaults.Bindings, values[3] ?? defaults.Charts);
    }

    private async Task WriteDraftCoreAsync(string code, DesignDocument document, string source, string? restoredFromRevision, CancellationToken cancellationToken)
    {
        await storage.WriteTextAsync(FilePath(code, "template.scriban"), document.Template, cancellationToken);
        await storage.WriteTextAsync(FilePath(code, "style.css"), document.Style, cancellationToken);
        await storage.WriteTextAsync(FilePath(code, "bindings.json"), document.Bindings, cancellationToken);
        await storage.WriteTextAsync(FilePath(code, "charts.json"), document.Charts, cancellationToken);
        await SaveCheckpointSnapshotAsync(code, document, source, restoredFromRevision, cancellationToken);
    }

    public async Task<IReadOnlyList<DesignCheckpoint>> GetCheckpointsAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        return await ReadCheckpointsAsync(code, cancellationToken);
    }

    public async Task<DesignCheckpointSnapshot?> GetCheckpointAsync(string companyCode, string revision, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        if (revision is null || !RevisionPattern.IsMatch(revision))
        {
            throw new FactsheetDataException("The requested checkpoint revision is invalid.");
        }

        var checkpointRoot = CheckpointRoot(code, revision);
        var metadataJson = await storage.ReadTextAsync($"{checkpointRoot}/checkpoint.json", cancellationToken);
        if (metadataJson is null) return null;

        DesignCheckpoint? checkpoint;
        try
        {
            checkpoint = JsonSerializer.Deserialize<DesignCheckpoint>(metadataJson, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException("The design checkpoint metadata is invalid.", exception);
        }

        if (checkpoint is null || !StringComparer.Ordinal.Equals(checkpoint.Revision, revision))
        {
            throw new FactsheetDataException("The design checkpoint metadata does not match its revision.");
        }

        var files = await Task.WhenAll(
            storage.ReadTextAsync($"{checkpointRoot}/template.scriban", cancellationToken),
            storage.ReadTextAsync($"{checkpointRoot}/style.css", cancellationToken),
            storage.ReadTextAsync($"{checkpointRoot}/bindings.json", cancellationToken),
            storage.ReadTextAsync($"{checkpointRoot}/charts.json", cancellationToken));
        if (files.Any(file => file is null)) throw new FactsheetDataException("The design checkpoint is incomplete.");
        return new DesignCheckpointSnapshot(checkpoint, new DesignDocument(files[0]!, files[1]!, files[2]!, files[3]!));
    }

    public async Task<DesignCheckpoint?> RestoreCheckpointAsync(string companyCode, string revision, CancellationToken cancellationToken)
    {
        var checkpoint = await GetCheckpointAsync(companyCode, revision, cancellationToken);
        if (checkpoint is null) return null;
        await SaveDraftAsync(companyCode, checkpoint.Design, cancellationToken, "restore", revision);
        return (await GetCheckpointsAsync(companyCode, cancellationToken)).FirstOrDefault();
    }

    public IReadOnlyList<string> ValidateDocument(DesignDocument document)
    {
        var errors = new List<string>();
        errors.AddRange(templates.Validate(document.Template));
        errors.AddRange(styles.Validate(document.Style));
        var (bindingDocument, bindingErrors) = bindings.Validate(document.Bindings);
        errors.AddRange(bindingErrors);
        if (bindingDocument is not null)
        {
            var (_, chartErrors) = charts.Validate(document.Charts, bindingDocument);
            errors.AddRange(chartErrors);
        }

        return errors;
    }

    public async Task<VersionMetadata> CreateVersionAsync(string companyCode, DesignDocument document, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        Validate(document);
        var version = Guid.NewGuid().ToString("N");
        if (!await storage.TryCreateTextAsync(VersionPath(code, version), JsonSerializer.Serialize(document, JsonOptions), cancellationToken))
        {
            throw new IOException("A design version with this identifier already exists.");
        }

        return new VersionMetadata(version, DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<VersionMetadata>> ListVersionsAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var files = await storage.ListFilesAsync($"{CompanyRoot}/{code}/designs/versions", cancellationToken);
        var versions = files.Where(file => file.Name.EndsWith(".json", StringComparison.Ordinal))
            .Select(file => new VersionMetadata(file.Name[..^5], file.LastModifiedAt))
            .Where(item => IsVersion(item.Version)).ToList();

        var legacyRoot = $"{CompanyRoot}/{code}/designs/published";
        var legacyVersions = await storage.ListDirectoriesAsync(legacyRoot, cancellationToken);
        foreach (var version in legacyVersions.Where(IsVersion))
        {
            var legacyFiles = await storage.ListFilesAsync($"{legacyRoot}/{version}", cancellationToken);
            if (!DesignFiles.All(name => legacyFiles.Any(file => file.Name == name))) continue;
            var createdAt = legacyFiles.Max(file => file.LastModifiedAt);
            versions.Add(new VersionMetadata(version, createdAt));
        }

        return versions.DistinctBy(item => item.Version).OrderByDescending(item => item.CreatedAt).ToArray();
    }

    public async Task<DesignDocument?> GetVersionAsync(string companyCode, string version, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        if (!IsVersion(version)) throw new FactsheetDataException("The requested design version is invalid.");

        var json = await storage.ReadTextAsync(VersionPath(code, version), cancellationToken);
        if (json is not null)
        {
            try
            {
                var document = JsonSerializer.Deserialize<DesignDocument>(json, JsonOptions)
                    ?? throw new FactsheetDataException("The design version is empty.");
                Validate(document);
                return document;
            }
            catch (JsonException exception)
            {
                throw new FactsheetDataException("The design version contains invalid JSON.", exception);
            }
        }

        var files = await ReadDesignFilesAsync($"{CompanyRoot}/{code}/designs/published/{version}", cancellationToken);
        if (files.All(file => file is null)) return null;
        if (files.Any(file => file is null)) throw new FactsheetDataException("The legacy design version is incomplete.");
        var legacy = new DesignDocument(files[0]!, files[1]!, files[2]!, files[3]!);
        Validate(legacy);
        return legacy;
    }

    public async Task<PublishedDesign> PublishAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var draft = await GetDraftAsync(code, cancellationToken);
        Validate(draft);

        var publishedAt = DateTimeOffset.UtcNow;
        var published = new PublishedDesign(Guid.NewGuid().ToString("N"), publishedAt);
        var snapshotRoot = $"{CompanyRoot}/{code}/designs/published/{published.Revision}";
        await storage.WriteTextAsync($"{snapshotRoot}/template.scriban", draft.Template, cancellationToken);
        await storage.WriteTextAsync($"{snapshotRoot}/style.css", draft.Style, cancellationToken);
        await storage.WriteTextAsync($"{snapshotRoot}/bindings.json", draft.Bindings, cancellationToken);
        await storage.WriteTextAsync($"{snapshotRoot}/charts.json", draft.Charts, cancellationToken);
        await storage.WriteTextAsync(PublishedPointerPath(code), JsonSerializer.Serialize(published, JsonOptions), cancellationToken);
        return published;
    }

    public async Task<(PublishedDesign Publication, DesignDocument Document)?> GetPublishedAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = NormalizeCompanyCode(companyCode);
        if (await companies.GetAsync(code, cancellationToken) is null)
        {
            return null;
        }

        var pointer = await storage.ReadTextAsync(PublishedPointerPath(code), cancellationToken);
        if (pointer is null)
        {
            return null;
        }

        PublishedDesign? publication;
        try
        {
            publication = JsonSerializer.Deserialize<PublishedDesign>(pointer, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException("The published design pointer is invalid.", exception);
        }

        if (publication is null || !RevisionPattern.IsMatch(publication.Revision ?? string.Empty))
        {
            throw new FactsheetDataException("The published design pointer has an invalid revision.");
        }

        var snapshotRoot = $"{CompanyRoot}/{code}/designs/published/{publication.Revision}";
        var files = await Task.WhenAll(
            storage.ReadTextAsync($"{snapshotRoot}/template.scriban", cancellationToken),
            storage.ReadTextAsync($"{snapshotRoot}/style.css", cancellationToken),
            storage.ReadTextAsync($"{snapshotRoot}/bindings.json", cancellationToken),
            storage.ReadTextAsync($"{snapshotRoot}/charts.json", cancellationToken));
        if (files.Any(file => file is null))
        {
            throw new FactsheetDataException("The published design snapshot is incomplete.");
        }

        var document = new DesignDocument(files[0]!, files[1]!, files[2]!, files[3]!);
        Validate(document);
        return (publication, document);
    }

    public async Task<PublishedDesign?> GetPublicationStatusAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var pointer = await storage.ReadTextAsync(PublishedPointerPath(code), cancellationToken);
        if (pointer is null) return null;
        try
        {
            var publication = JsonSerializer.Deserialize<PublishedDesign>(pointer, JsonOptions);
            if (publication is null || !RevisionPattern.IsMatch(publication.Revision ?? string.Empty))
            {
                throw new FactsheetDataException("The published design pointer has an invalid revision.");
            }

            return publication;
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException("The published design pointer is invalid.", exception);
        }
    }

    public async Task<string?> GetPublishedStyleAsync(string companyCode, string? revision, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        if (!RevisionPattern.IsMatch(revision ?? string.Empty))
        {
            throw new FactsheetDataException("The requested design revision is invalid.");
        }

        var style = await storage.ReadTextAsync($"{CompanyRoot}/{code}/designs/published/{revision}/style.css", cancellationToken);
        if (style is null) return null;
        var errors = styles.Validate(style);
        if (errors.Count > 0) throw new DesignValidationException(errors);
        return style;
    }

    private async Task<string> RequireCompanyAsync(string companyCode, CancellationToken cancellationToken)
    {
        var normalized = NormalizeCompanyCode(companyCode);
        if (await companies.GetAsync(normalized, cancellationToken) is null)
        {
            throw new CompanyNotFoundException(normalized);
        }

        return normalized;
    }

    private async Task SaveCheckpointSnapshotAsync(string normalizedCode, DesignDocument document, string source, string? restoredFromRevision, CancellationToken cancellationToken)
    {
        var revision = Guid.NewGuid().ToString("N");
        var checkpoint = new DesignCheckpoint(revision, DateTimeOffset.UtcNow, source,
            restoredFromRevision is not null && RevisionPattern.IsMatch(restoredFromRevision) ? restoredFromRevision : null);
        var root = CheckpointRoot(normalizedCode, revision);
        await storage.WriteTextAsync($"{root}/template.scriban", document.Template, cancellationToken);
        await storage.WriteTextAsync($"{root}/style.css", document.Style, cancellationToken);
        await storage.WriteTextAsync($"{root}/bindings.json", document.Bindings, cancellationToken);
        await storage.WriteTextAsync($"{root}/charts.json", document.Charts, cancellationToken);
        await storage.WriteTextAsync($"{root}/checkpoint.json", JsonSerializer.Serialize(checkpoint, JsonOptions), cancellationToken);

        var checkpoints = await ReadCheckpointsAsync(normalizedCode, cancellationToken);
        foreach (var stale in checkpoints.Skip(MaximumCheckpointsPerCompany))
        {
            await storage.DeleteDirectoryAsync(CheckpointRoot(normalizedCode, stale.Revision), cancellationToken);
        }
    }

    private async Task<IReadOnlyList<DesignCheckpoint>> ReadCheckpointsAsync(string normalizedCode, CancellationToken cancellationToken)
    {
        var revisions = await storage.ListDirectoriesAsync($"{CompanyRoot}/{normalizedCode}/designs/checkpoints", cancellationToken);
        var checkpoints = new List<DesignCheckpoint>();
        foreach (var revision in revisions.Where(item => RevisionPattern.IsMatch(item)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var json = await storage.ReadTextAsync($"{CheckpointRoot(normalizedCode, revision)}/checkpoint.json", cancellationToken);
            if (json is null) continue;
            try
            {
                var checkpoint = JsonSerializer.Deserialize<DesignCheckpoint>(json, JsonOptions);
                if (checkpoint is not null && StringComparer.Ordinal.Equals(checkpoint.Revision, revision)) checkpoints.Add(checkpoint);
            }
            catch (JsonException exception)
            {
                throw new FactsheetDataException($"Design checkpoint '{revision}' metadata is invalid.", exception);
            }
        }

        return checkpoints.OrderByDescending(item => item.CreatedAt).ToArray();
    }

    private static string NormalizeCheckpointSource(string? source) => source switch
    {
        "ai" => "ai",
        "restore" => "restore",
        _ => "manual"
    };

    private void Validate(DesignDocument document)
    {
        var errors = ValidateDocument(document);
        if (errors.Count > 0)
        {
            throw new DesignValidationException(errors);
        }
    }

    private static string NormalizeCompanyCode(string? companyCode) =>
        CompanyCode.TryNormalize(companyCode, out var normalized)
            ? normalized
            : throw new DesignValidationException(CompanyCode.ValidationErrors(companyCode)["companyCode"]);

    private static string FilePath(string code, string file) => $"{CompanyRoot}/{code}/{file}";
    private static string VersionPath(string code, string version) => $"{CompanyRoot}/{code}/designs/versions/{version}.json";
    private static string PublishedPointerPath(string code) => $"{CompanyRoot}/{code}/designs/published.json";
    private static string CheckpointRoot(string code, string revision) => $"{CompanyRoot}/{code}/designs/checkpoints/{revision}";

    private static readonly string[] DesignFiles = ["template.scriban", "style.css", "bindings.json", "charts.json"];

    private Task<string?[]> ReadDesignFilesAsync(string root, CancellationToken cancellationToken) =>
        Task.WhenAll(DesignFiles.Select(file => storage.ReadTextAsync($"{root}/{file}", cancellationToken)));

    private static DesignDocument DefaultDocument(string companyCode)
    {
        var source = companyCode == "DK-CBG" ? QomelInspiredDocument : AbuDhabiInspiredDocument;
        var index = 0;
        var template = Regex.Replace(source.Template,
            "<(main|header|footer|nav|section|article|div|h1|h2|h3|p|span|strong|small|table|thead|tbody|tr|th|td)([^>]*)>", match =>
            {
                if (Regex.IsMatch(match.Groups[2].Value, "\\bdata-fs-id\\s*=")) return match.Value;
                var id = $"starter-{++index}";
                var name = $"{match.Groups[1].Value}-{index}";
                return $"<{match.Groups[1].Value}{match.Groups[2].Value} data-fs-id=\"{id}\" data-fs-name=\"{name}\">";
            }, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return source with { Template = template };
    }

    private static DesignDocument QomelInspiredDocument { get; } = new(
        """<main class="factsheet qomel-layout"><header class="hero"><p class="eyebrow">Investor relations · {{ company.companyCode }}</p><h1>{{ company.name }}</h1><p class="intro">{{ company.description }}</p><div class="hero-note"><span>Share price</span>{{ if quote.available }}<strong>{{ quote.data.sharePrice }} {{ quote.data.currency }}</strong><small>{{ quote.data.change }} · {{ quote.data.changePercentage }}%</small>{{ else }}<strong>{{ quote.error }}</strong>{{ end }}</div></header><section class="ticker"><span>{{ quote.data.symbol }}</span><span>{{ quote.data.market }}</span><span>{{ quote.data.currency }}</span><span>Instrument {{ quote.data.instrumentId }}</span></section><section class="overview"><div><p class="eyebrow">Company overview</p><h2>Built for the long term</h2><p>{{ content.data.description }}</p></div><div class="metrics"><article><span>ISIN</span><strong>{{ quote.data.isin }}</strong></article><article><span>Shares</span><strong>{{ quote.data.numberOfShares }}</strong></article><article><span>Previous close</span><strong>{{ quote.data.previousClose }}</strong></article></div></section><section class="market"><div><p class="eyebrow">Market performance</p><h2>Share price history</h2></div><div class="chart" data-chart="share-price"></div>{{ if history.available }}<p class="timestamp">Market data through {{ history.data.to }}</p>{{ else }}<p class="notice">{{ history.error }}</p>{{ end }}</section><section class="financial"><div><p class="eyebrow">Financial performance</p><h2>Annual highlights</h2></div>{{ if financial.datasets.annual.available }}<div class="chart" data-chart="annual-revenue"></div><table><thead><tr><th>Period</th><th>Revenue</th><th>Profit</th><th>EPS</th><th>Assets</th></tr></thead><tbody>{{ for row in financial.datasets.annual.data.rows }}<tr><td>{{ row.period }}</td><td>{{ row.revenue }}</td><td>{{ row.profit }}</td><td>{{ row.eps }}</td><td>{{ row.assets }}</td></tr>{{ end }}</tbody></table>{{ else }}<p class="notice">Published annual financial data is not available.</p>{{ end }}</section></main>""",
        """*{box-sizing:border-box}body{margin:0;background:#f4f7f6;color:#12383a;font:16px/1.55 system-ui,sans-serif}.factsheet{max-width:1180px;margin:auto;padding:clamp(1rem,4vw,3.5rem)}.hero{position:relative;min-height:360px;padding:clamp(2rem,6vw,5rem);border-radius:24px;background:linear-gradient(120deg,#062f32,#147665);color:#fff;display:flex;flex-direction:column;justify-content:center}.hero h1{font-size:clamp(2.5rem,6vw,5rem);line-height:1.05;max-width:720px;margin:.5rem 0}.intro{max-width:600px;color:#d5e8e3}.eyebrow{text-transform:uppercase;letter-spacing:.14em;font-size:.72rem;font-weight:700;color:#0f806d}.hero .eyebrow{color:#a8e1d1}.hero-note{position:absolute;right:32px;bottom:32px;display:grid;gap:3px;min-width:210px;padding:18px;border-radius:16px;background:#072f31;color:white}.hero-note strong{font-size:1.7rem}.hero-note small{color:#b7ded4}.ticker{display:flex;flex-wrap:wrap;gap:2rem;padding:18px 4px;border-bottom:1px solid #dce6e2;color:#537170;font-size:.85rem}.overview,.market,.financial{padding:clamp(2rem,5vw,4rem) 0;border-bottom:1px solid #dce6e2}.overview{display:grid;grid-template-columns:1fr 1.1fr;gap:3rem}.overview h2,.market h2,.financial h2{margin:.25rem 0 1.2rem;font-size:clamp(1.5rem,3vw,2.2rem)}.metrics{display:grid;grid-template-columns:repeat(3,1fr);gap:12px}.metrics article{padding:16px;background:#fff;border:1px solid #e0e9e5;border-radius:14px}.metrics span,.metrics strong{display:block}.metrics span{font-size:.72rem;color:#708783}.metrics strong{margin-top:8px;overflow-wrap:anywhere}.chart{min-height:300px}.timestamp,.notice{color:#718580;font-size:.85rem}table{width:100%;border-collapse:collapse;text-align:left;font-size:.86rem}th,td{padding:12px;border-bottom:1px solid #e1e9e6}th{color:#6a817d;font-size:.72rem;text-transform:uppercase}@media(max-width:720px){.hero-note{position:static;margin-top:1.5rem;width:100%}.overview{grid-template-columns:1fr}.metrics{grid-template-columns:1fr}.ticker{gap:12px}table{display:block;overflow-x:auto}}""",
        DefaultBindings,
        """{"charts":[{"id":"share-price","type":"line","title":"Share price","source":"market.history","dataPath":"data.points","categoryField":"timestamp","series":[{"name":"Close","valueField":"close","metric":"marketPrice","color":"#12a594"}]},{"id":"annual-revenue","type":"column","title":"Annual revenue","source":"financial.datasets","datasetCode":"annual","dataPath":"rows","categoryField":"period","series":[{"name":"Revenue","valueField":"revenue","metric":"revenue","color":"#147665"}]}]}""");

    private static DesignDocument AbuDhabiInspiredDocument { get; } = new(
        """<main class="factsheet ada-layout"><nav class="masthead"><strong>{{ company.name }}</strong><span>Investor relations</span><span>{{ company.companyCode }}</span></nav><section class="quote-band"><div><p class="eyebrow">Market quote</p><h1>{{ company.name }}</h1><p>{{ quote.data.symbol }} · {{ quote.data.market }} · {{ quote.data.isin }}</p></div><div class="quote-card">{{ if quote.available }}<strong>{{ quote.data.sharePrice }} <small>{{ quote.data.currency }}</small></strong><span>Change {{ quote.data.change }} ({{ quote.data.changePercentage }}%)</span><span>Previous close {{ quote.data.previousClose }}</span>{{ else }}<span>{{ quote.error }}</span>{{ end }}</div></section><section class="price-section"><div class="section-heading"><div><p class="eyebrow">Share graph</p><h2>Historical performance</h2></div><span>Instrument {{ quote.data.instrumentId }}</span></div><div class="chart" data-chart="share-price"></div>{{ if history.available }}<small>Data to {{ history.data.to }}</small>{{ else }}<p>{{ history.error }}</p>{{ end }}</section><section class="company-profile"><div><p class="eyebrow">About the company</p><h2>{{ company.name }}</h2><p>{{ company.description }}</p><p>{{ content.data.description }}</p></div><dl><dt>Trading currency</dt><dd>{{ quote.data.currency }}</dd><dt>Number of shares</dt><dd>{{ quote.data.numberOfShares }}</dd><dt>Market</dt><dd>{{ quote.data.market }}</dd><dt>Last updated</dt><dd>{{ quote.data.quoteDataTimestamp }}</dd></dl></section><section class="financial-section"><p class="eyebrow">Financial statements</p><h2>Annual results</h2>{{ if financial.datasets.annual.available }}<div class="chart" data-chart="annual-revenue"></div><table><thead><tr><th>Year</th><th>Revenue</th><th>Profit</th><th>EPS</th><th>Total assets</th></tr></thead><tbody>{{ for row in financial.datasets.annual.data.rows }}<tr><td>{{ row.period }}</td><td>{{ row.revenue }}</td><td>{{ row.profit }}</td><td>{{ row.eps }}</td><td>{{ row.assets }}</td></tr>{{ end }}</tbody></table>{{ else }}<p>No published financial dataset.</p>{{ end }}</section></main>""",
        """body{margin:0;color:#202d3c;background:white;font:15px/1.55 Arial,Helvetica,sans-serif}.factsheet{max-width:1080px;margin:0 auto;padding:0 clamp(1rem,4vw,3rem)}.masthead{height:76px;display:flex;align-items:center;gap:30px;border-bottom:1px solid #e3e7eb;color:#66717e;font-size:.8rem}.masthead strong{margin-right:auto;color:#1a2734;font-size:1rem}.quote-band{margin-top:44px;padding:28px 32px;background:#182635;color:white;display:flex;justify-content:space-between;align-items:center;gap:24px}.quote-band .eyebrow{color:#aebbc6}.quote-band h1{font-size:clamp(1.8rem,4vw,3rem);margin:.2rem 0}.quote-band p{margin:.2rem 0}.quote-card{min-width:235px;display:grid;gap:6px;padding:16px;background:#fff;color:#243447}.quote-card strong{font-size:2rem}.quote-card small{font-size:.9rem;font-weight:400}.quote-card span{color:#697681;font-size:.8rem}.eyebrow{font-size:.68rem;font-weight:700;letter-spacing:.14em;text-transform:uppercase;color:#698296}.price-section,.company-profile,.financial-section{padding:38px 0;border-bottom:1px solid #e3e7eb}.section-heading{display:flex;align-items:end;justify-content:space-between}.section-heading h2,.company-profile h2,.financial-section h2{margin:.2rem 0 1rem;font-size:1.65rem}.section-heading span,.price-section small{color:#7b8792;font-size:.78rem}.chart{min-height:300px}.company-profile{display:grid;grid-template-columns:1fr 330px;gap:48px}.company-profile dl{display:grid;grid-template-columns:1fr 1fr;gap:8px 16px;margin:0}.company-profile dt{color:#7b8792;font-size:.77rem}.company-profile dd{margin:0;font-weight:600;overflow-wrap:anywhere}.financial-section table{width:100%;border-collapse:collapse;text-align:left;font-size:.84rem}.financial-section th,.financial-section td{padding:12px;border-bottom:1px solid #e3e7eb}.financial-section th{color:#788490;font-size:.7rem;text-transform:uppercase}@media(max-width:680px){.quote-band{align-items:stretch;flex-direction:column}.quote-card{width:100%}.company-profile{grid-template-columns:1fr;gap:20px}.masthead{gap:12px;font-size:.7rem}}""",
        DefaultBindings,
        """{"charts":[{"id":"share-price","type":"area","title":"Share performance","source":"market.history","dataPath":"data.points","categoryField":"timestamp","series":[{"name":"Closing price","valueField":"close","metric":"marketPrice","color":"#356b8a"},{"name":"Volume","valueField":"volume","metric":"marketVolume","color":"#a8c4d5"}]},{"id":"annual-revenue","type":"bar","title":"Revenue by year","source":"financial.datasets","datasetCode":"annual","dataPath":"rows","categoryField":"period","series":[{"name":"Revenue","valueField":"revenue","metric":"revenue","color":"#356b8a"}]}]}""");

    private const string DefaultBindings = """{"sources":[{"name":"company.profile","alias":"company"},{"name":"market.quote","alias":"quote"},{"name":"market.history","alias":"history","historyDays":90},{"name":"financial.datasets","alias":"financial","datasetCodes":["annual"]},{"name":"company.content","alias":"content"}]}""";
}
