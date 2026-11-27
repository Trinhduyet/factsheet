using System.Text;
using System.Text.Json;
using Factsheet.Web.Companies;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;

namespace Factsheet.Web.Factsheets;

public sealed class CompanyContentService(IFileStorage storage, CompanyService companies)
{
    private const int MaximumBytes = 256_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<JsonElement> GetAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var json = await storage.ReadTextAsync($"companies/{code}/content.json", cancellationToken) ?? "{}";
        return ParseObject(json);
    }

    public async Task<JsonElement> SaveAsync(string companyCode, JsonElement content, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        if (content.ValueKind != JsonValueKind.Object)
        {
            throw new FactsheetDataException("Company content must be a JSON object.");
        }

        var json = JsonSerializer.Serialize(content, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > MaximumBytes)
        {
            throw new FactsheetDataException("Company content exceeds the 256 KB size limit.");
        }

        var parsed = ParseObject(json);
        await storage.WriteTextAsync($"companies/{code}/content.json", json, cancellationToken);
        return parsed;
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

    private static JsonElement ParseObject(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaximumBytes)
        {
            throw new FactsheetDataException("Company content exceeds the 256 KB size limit.");
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new FactsheetDataException("Company content must be a JSON object.");
            }

            return document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException("Company content contains invalid JSON.", exception);
        }
    }
}
