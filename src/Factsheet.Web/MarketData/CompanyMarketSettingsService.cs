using System.Text.Json;
using Factsheet.Web.Companies;
using Factsheet.Web.Storage;

namespace Factsheet.Web.MarketData;

public sealed class CompanyMarketSettingsService(IFileStorage storage)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string CompanyRoot = "companies";

    public async Task<CompanyMarketSettings?> GetAsync(string normalizedCode, CancellationToken cancellationToken)
    {
        var json = await storage.ReadTextAsync(SettingsFile(normalizedCode), cancellationToken);
        return json is null ? null : JsonSerializer.Deserialize<CompanyMarketSettings>(json, JsonOptions);
    }

    public Task SaveAsync(CompanyMarketSettings settings, CancellationToken cancellationToken)
    {
        if (!CompanyCode.TryNormalize(settings.CompanyCode, out var normalized)
            || !StringComparer.Ordinal.Equals(normalized, settings.CompanyCode))
        {
            throw new ArgumentException("CompanyCode must be normalized before storing market settings.", nameof(settings));
        }

        if (settings.InstrumentId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "InstrumentId must be positive.");
        }

        return storage.WriteTextAsync(SettingsFile(normalized), JsonSerializer.Serialize(settings, JsonOptions), cancellationToken);
    }

    private static string SettingsFile(string normalizedCode) => $"{CompanyRoot}/{normalizedCode}/settings.json";
}
