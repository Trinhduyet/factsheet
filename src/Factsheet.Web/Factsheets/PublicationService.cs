using System.Text.Json;
using Factsheet.Web.Companies;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Scriban.Syntax;

namespace Factsheet.Web.Factsheets;

public sealed class CompanyPublicationLock
{
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public SemaphoreSlim For(string normalizedCode) =>
        _gates[(uint)StringComparer.Ordinal.GetHashCode(normalizedCode) % _gates.Length];
}

public sealed class PublicationService(
    IFileStorage storage,
    CompanyService companies,
    DesignService designs,
    PublishedDatasetStore datasets,
    ReleaseBindingValidator bindingValidator,
    DataResolver dataResolver,
    ScribanRenderer scriban,
    CompanyPublicationLock publicationLock)
{
    public async Task<PublishedManifest> GetAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = Normalize(companyCode);
        if (await companies.GetAsync(code, cancellationToken) is null)
            throw new CompanyNotFoundException(code);

        var current = await PublishedManifest.ReadAsync(storage, code, cancellationToken);
        if (current is not null) return current;

        var legacyDesign = await designs.GetPublicationStatusAsync(code, cancellationToken);
        var legacyDatasets = await datasets.GetLegacyVersionsAsync(code, cancellationToken);
        return new PublishedManifest(code, PublishedManifest.InitialVersion, legacyDesign?.Revision,
            legacyDatasets, new Dictionary<string, string>(), legacyDesign?.PublishedAt, null, null, null);
    }

    public Task<PublishedManifest> SelectDesignAsync(string companyCode, string version, string? expectedReleaseVersion,
        string actor, bool rollback, CancellationToken cancellationToken) =>
        ActivateAsync(companyCode, null, version, expectedReleaseVersion, actor, rollback, cancellationToken);

    public Task<PublishedManifest> SelectDatasetAsync(string companyCode, string datasetCode, string version,
        string? expectedReleaseVersion, string actor, bool rollback, CancellationToken cancellationToken)
    {
        if (!BindingsValidator.IsDatasetCode(datasetCode))
            throw new FactsheetDataException("The dataset code is invalid.");
        return ActivateAsync(companyCode, datasetCode, version, expectedReleaseVersion, actor, rollback, cancellationToken);
    }

    private async Task<PublishedManifest> ActivateAsync(string companyCode, string? datasetCode, string version,
        string? expectedReleaseVersion, string actor, bool rollback, CancellationToken cancellationToken)
    {
        if (expectedReleaseVersion != PublishedManifest.InitialVersion && !DesignService.IsVersion(expectedReleaseVersion))
            throw new FactsheetDataException("Supply the current expectedReleaseVersion before publishing or rolling back.");
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 256)
            throw new FactsheetDataException("A valid publication identity is required.");

        var code = Normalize(companyCode);
        var gate = publicationLock.For(code);
        await gate.WaitAsync(cancellationToken);
        try
        {
            var current = await GetAsync(code, cancellationToken);
            if (current.ReleaseVersion != expectedReleaseVersion)
                throw new ReleaseConflictException(current.ReleaseVersion);

            var designVersion = datasetCode is null ? version : current.DesignVersion;
            var datasetVersions = new Dictionary<string, string>(current.DatasetVersions, StringComparer.Ordinal);
            if (datasetCode is not null)
            {
                if (datasetVersions.Keys.Any(key => key != datasetCode && key.Equals(datasetCode, StringComparison.OrdinalIgnoreCase)))
                    throw new FactsheetDataException("Use the original casing of the existing dataset code.");
                datasetVersions[datasetCode] = version;
                if (await datasets.GetVersionAsync(code, datasetCode, version, cancellationToken) is null)
                    throw new DatasetVersionNotFoundException(datasetCode, version);
            }
            if (datasetVersions.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != datasetVersions.Count)
                throw new ReleaseCompatibilityException("The existing dataset codes contain case-insensitive duplicates.");
            if (datasetVersions.Count > PublishedManifest.MaximumDatasets)
                throw new ReleaseCompatibilityException("A release can reference at most 256 datasets.");

            var baseline = current.BindingDatasetVersions;
            if (designVersion is not null)
            {
                var design = await designs.GetVersionAsync(code, designVersion, cancellationToken)
                    ?? throw new DesignVersionNotFoundException(designVersion);
                var errors = designs.ValidateDocument(design);
                if (errors.Count != 0) throw new DesignValidationException(errors);
                var previousDatasetVersion = datasetCode is null ? null
                    : (current.ReleaseVersion == PublishedManifest.InitialVersion ? current.DatasetVersions : baseline).GetValueOrDefault(datasetCode);
                var designBindings = await bindingValidator.ValidateAsync(code, design, datasetVersions, datasetCode,
                    previousDatasetVersion, cancellationToken);
                var resolved = await dataResolver.ResolveAsync(code, designBindings, cancellationToken, datasetVersions, fetchMarket: false);
                if (!resolved.Globals.ContainsKey("language"))
                    resolved.Globals["language"] = "en";
                try
                {
                    await scriban.RenderAsync(design.Template, resolved.Globals, cancellationToken);
                }
                catch (ScriptRuntimeException exception)
                {
                    throw new DesignValidationException([exception.Message]);
                }
                catch (FactsheetRenderTimeoutException exception)
                {
                    throw new DesignValidationException([exception.Message]);
                }

                // Approving a design fixes its schema contract until the next design approval.
                if (datasetCode is null || current.ReleaseVersion == PublishedManifest.InitialVersion)
                {
                    baseline = designBindings.Sources!.SelectMany(source => source!.DatasetCodes ?? [])
                        .ToDictionary(key => key!, key => datasetCode is null ? datasetVersions[key!]
                            : current.DatasetVersions.GetValueOrDefault(key!) ?? datasetVersions[key!], StringComparer.Ordinal);
                }
            }

            var action = rollback ? "rollback" : "publish";
            var next = new PublishedManifest(code, Guid.NewGuid().ToString("N"), designVersion, datasetVersions,
                baseline, DateTimeOffset.UtcNow, actor, datasetCode is null ? $"{action}-design" : $"{action}-dataset", current.ReleaseVersion);
            cancellationToken.ThrowIfCancellationRequested();
            await storage.WriteTextAsync(PublishedManifest.PathFor(code), JsonSerializer.Serialize(next, PublishedManifest.JsonOptions), cancellationToken);
            return next;
        }
        finally
        {
            gate.Release();
        }
    }

    private static string Normalize(string companyCode) => CompanyCode.TryNormalize(companyCode, out var code)
        ? code : throw new CompanyInputException(CompanyCode.ValidationErrors(companyCode));
}

public sealed class ReleaseConflictException(string currentReleaseVersion)
    : Exception("Another publication changed this company release. Reload it before retrying.")
{
    public string CurrentReleaseVersion { get; } = currentReleaseVersion;
}

public sealed class DesignVersionNotFoundException(string version) : Exception($"Design version '{version}' was not found.");
