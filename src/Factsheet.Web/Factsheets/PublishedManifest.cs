using System.Text.Json;
using System.Text.Json.Serialization;
using Factsheet.Web.Companies;
using Factsheet.Web.Storage;

namespace Factsheet.Web.Factsheets;

public sealed record PublishedManifest(
    string CompanyCode,
    string ReleaseVersion,
    string? DesignVersion,
    IReadOnlyDictionary<string, string> DatasetVersions,
    IReadOnlyDictionary<string, string> BindingDatasetVersions,
    DateTimeOffset? PublishedAt,
    string? PublishedBy,
    string? Operation,
    string? PreviousReleaseVersion)
{
    internal const int MaximumDatasets = 256;
    internal const string InitialVersion = "0";
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    internal static string PathFor(string normalizedCode) => $"companies/{normalizedCode}/published.json";

    public static async Task<PublishedManifest?> ReadAsync(IFileStorage storage, string companyCode, CancellationToken cancellationToken)
    {
        if (!Companies.CompanyCode.TryNormalize(companyCode, out var code))
            throw new CompanyInputException(Companies.CompanyCode.ValidationErrors(companyCode));

        var json = await storage.ReadTextAsync(PathFor(code), cancellationToken);
        if (json is null) return null;
        if (json.Length > 65_536) throw InvalidManifest();

        try
        {
            var manifest = JsonSerializer.Deserialize<PublishedManifest>(json, JsonOptions);
            if (manifest is null || manifest.CompanyCode != code
                || !DesignService.IsVersion(manifest.ReleaseVersion)
                || (manifest.DesignVersion is not null && !DesignService.IsVersion(manifest.DesignVersion))
                || manifest.DatasetVersions is null || manifest.DatasetVersions.Count > MaximumDatasets
                || manifest.DatasetVersions.Keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.DatasetVersions.Count
                || manifest.DatasetVersions.Any(pair => !BindingsValidator.IsDatasetCode(pair.Key) || !PublishedDatasetStore.IsVersion(pair.Value))
                || manifest.BindingDatasetVersions is null || manifest.BindingDatasetVersions.Count > 50
                || manifest.BindingDatasetVersions.Any(pair => !manifest.DatasetVersions.ContainsKey(pair.Key) || !PublishedDatasetStore.IsVersion(pair.Value))
                || (manifest.DesignVersion is null && manifest.BindingDatasetVersions.Count != 0)
                || (manifest.DesignVersion is null && manifest.DatasetVersions.Count == 0)
                || manifest.PublishedAt is null || string.IsNullOrWhiteSpace(manifest.PublishedBy) || manifest.PublishedBy.Length > 256
                || manifest.Operation is not ("publish-design" or "rollback-design" or "publish-dataset" or "rollback-dataset")
                || (manifest.PreviousReleaseVersion != InitialVersion && !DesignService.IsVersion(manifest.PreviousReleaseVersion))
                || manifest.ReleaseVersion == manifest.PreviousReleaseVersion)
                throw InvalidManifest();

            return manifest;
        }
        catch (JsonException exception)
        {
            throw InvalidManifest(exception);
        }
    }

    private static FactsheetDataException InvalidManifest(Exception? exception = null) =>
        new("The stored publication manifest is invalid.", exception);
}
