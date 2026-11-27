using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Factsheet.Web.Companies;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.Factsheets;

public sealed class PublishedDatasetStore(IFileStorage storage, CompanyService companies, IOptions<FactsheetRuntimeOptions> options)
{
    private static readonly Regex VersionPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly int _maximumBytes = options.Value.MaximumFinancialDatasetBytes;

    public static bool IsVersion(string? version) =>
        version is not null && VersionPattern.IsMatch(version) && StoragePath.IsSafeSegment($"{version}.json");

    public async Task<PublishedDataset?> GetAsync(string companyCode, string datasetCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateDatasetCode(datasetCode);
        var manifest = await PublishedManifest.ReadAsync(storage, code, cancellationToken);
        string? version;
        if (manifest is null)
        {
            version = await ReadLegacyVersionAsync(DatasetRoot(code, datasetCode), datasetCode, cancellationToken);
        }
        else
        {
            manifest.DatasetVersions.TryGetValue(datasetCode, out version);
        }

        return version is null ? null : await ReadVersionAsync(code, datasetCode, version, cancellationToken)
            ?? throw new FactsheetDataException($"Published dataset '{datasetCode}' version '{version}' is missing.");
    }

    public async Task<IReadOnlyDictionary<string, string>> GetLegacyVersionsAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var datasetCodes = await storage.ListDirectoriesAsync($"companies/{code}/datasets", cancellationToken);
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var datasetCode in datasetCodes.Where(BindingsValidator.IsDatasetCode))
        {
            var version = await ReadLegacyVersionAsync(DatasetRoot(code, datasetCode), datasetCode, cancellationToken);
            if (version is not null) versions.Add(datasetCode, version);
        }

        return versions;
    }

    public async Task SaveDraftAsync(string companyCode, string datasetCode, string json, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateDraft(datasetCode, json);
        await storage.WriteTextAsync($"{DatasetRoot(code, datasetCode)}/draft.json", json, cancellationToken);
    }

    public async Task<string?> GetDraftAsync(string companyCode, string datasetCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateDatasetCode(datasetCode);
        return await storage.ReadTextAsync($"{DatasetRoot(code, datasetCode)}/draft.json", cancellationToken);
    }

    public void ValidateDraft(string datasetCode, string json)
    {
        ValidateDatasetCode(datasetCode);
        using var data = ParseData(json, datasetCode);
    }

    public async Task<VersionMetadata> CreateVersionAsync(string companyCode, string datasetCode, string json, CancellationToken cancellationToken)
    {
        var version = Guid.NewGuid().ToString("N");
        await WriteVersionAsync(companyCode, datasetCode, version, json, cancellationToken);
        return new VersionMetadata(version, DateTimeOffset.UtcNow);
    }

    public async Task<IReadOnlyList<VersionMetadata>> ListVersionsAsync(string companyCode, string datasetCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateDatasetCode(datasetCode);
        var files = await storage.ListFilesAsync($"{DatasetRoot(code, datasetCode)}/versions", cancellationToken);
        return files.Where(file => file.Name.EndsWith(".json", StringComparison.Ordinal))
            .Select(file => new VersionMetadata(file.Name[..^5], file.LastModifiedAt))
            .Where(item => IsVersion(item.Version))
            .OrderByDescending(item => item.CreatedAt)
            .ToArray();
    }

    public async Task<PublishedDataset?> GetVersionAsync(string companyCode, string datasetCode, string version, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateIdentifiers(datasetCode, version);
        return await ReadVersionAsync(code, datasetCode, version, cancellationToken);
    }

    public async Task<PublishedDataset> WriteVersionAsync(string companyCode, string datasetCode, string version, string json, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateIdentifiers(datasetCode, version);
        using var data = ParseData(json, datasetCode);
        if (!await storage.TryCreateTextAsync(VersionPath(code, datasetCode, version), json, cancellationToken))
        {
            throw new DatasetVersionConflictException(datasetCode, version);
        }

        return new PublishedDataset(datasetCode, version, data.RootElement.Clone());
    }

    public async Task<PublishedDataset> PublishVersionAsync(string companyCode, string datasetCode, string version, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        ValidateIdentifiers(datasetCode, version);
        var data = await ReadVersionAsync(code, datasetCode, version, cancellationToken)
            ?? throw new DatasetVersionNotFoundException(datasetCode, version);
        await storage.WriteTextAsync($"{DatasetRoot(code, datasetCode)}/published.json", JsonSerializer.Serialize(new { version }), cancellationToken);
        return data;
    }

    private async Task<PublishedDataset?> ReadVersionAsync(string code, string datasetCode, string version, CancellationToken cancellationToken)
    {
        var json = await storage.ReadTextAsync(VersionPath(code, datasetCode, version), cancellationToken);
        if (json is null) return null;
        using var data = ParseData(json, datasetCode);
        return new PublishedDataset(datasetCode, version, data.RootElement.Clone());
    }

    private async Task<string?> ReadLegacyVersionAsync(string root, string datasetCode, CancellationToken cancellationToken)
    {
        var pointer = await storage.ReadTextAsync($"{root}/published.json", cancellationToken);
        if (pointer is null) return null;

        try
        {
            using var document = JsonDocument.Parse(pointer, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("version", out var property)
                || property.ValueKind != JsonValueKind.String
                || !IsVersion(property.GetString()))
            {
                throw new FactsheetDataException($"Published dataset '{datasetCode}' has an invalid version pointer.");
            }

            return property.GetString();
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException($"Published dataset '{datasetCode}' has an invalid version pointer.", exception);
        }
    }

    private async Task<string> RequireCompanyAsync(string companyCode, CancellationToken cancellationToken)
    {
        if (!CompanyCode.TryNormalize(companyCode, out var normalized))
        {
            throw new CompanyInputException(CompanyCode.ValidationErrors(companyCode));
        }

        return await companies.GetAsync(normalized, cancellationToken) is null
            ? throw new CompanyNotFoundException(normalized)
            : normalized;
    }

    private static void ValidateDatasetCode(string datasetCode)
    {
        if (!BindingsValidator.IsDatasetCode(datasetCode))
        {
            throw new FactsheetDataException("The dataset code is invalid.");
        }
    }

    private static void ValidateIdentifiers(string datasetCode, string version)
    {
        ValidateDatasetCode(datasetCode);
        if (!IsVersion(version))
        {
            throw new FactsheetDataException("The dataset version is not a path-safe identifier.");
        }
    }

    private JsonDocument ParseData(string json, string datasetCode)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new FactsheetDataException("Dataset JSON is required.");
        }

        if (Encoding.UTF8.GetByteCount(json) > _maximumBytes)
        {
            throw new FactsheetDataException($"Dataset '{datasetCode}' exceeds the configured size limit.");
        }

        try
        {
            var data = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            if (data.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return data;
            }

            data.Dispose();
            throw new FactsheetDataException("A financial dataset must be a JSON object or array.");
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException($"Dataset '{datasetCode}' contains invalid JSON.", exception);
        }
    }

    private static string DatasetRoot(string code, string datasetCode) => $"companies/{code}/datasets/{datasetCode}";
    private static string VersionPath(string code, string datasetCode, string version) => $"{DatasetRoot(code, datasetCode)}/versions/{version}.json";
}

public sealed record VersionMetadata(string Version, DateTimeOffset? CreatedAt);

public sealed class DatasetVersionConflictException(string datasetCode, string version)
    : Exception($"Dataset '{datasetCode}' version '{version}' already exists and is immutable.");

public sealed class DatasetVersionNotFoundException(string datasetCode, string version)
    : Exception($"Dataset '{datasetCode}' version '{version}' does not exist.");
