using System.Text.Json;
using Factsheet.Web.Storage;

namespace Factsheet.Web.Companies;

public sealed class CompanyService(IFileStorage storage)
{
    private const int MaximumCompanies = 600;
    private const string CompanyRoot = "companies";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<CompanyRecord>> ListAsync(CancellationToken cancellationToken, Func<string, bool>? canAccess = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var records = new List<CompanyRecord>();
            foreach (var code in await storage.ListDirectoriesAsync(CompanyRoot, cancellationToken))
            {
                if (!CompanyCode.TryNormalize(code, out var normalized) || !string.Equals(code, normalized, StringComparison.Ordinal) ||
                    (canAccess is not null && !canAccess(normalized))) continue;

                var record = await ReadAsync(code, cancellationToken);
                if (record is not null)
                {
                    records.Add(record);
                }
            }

            return records.OrderBy(company => company.CompanyCode, StringComparer.Ordinal).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CompanyRecord?> GetAsync(string normalizedCode, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await ReadAsync(normalizedCode, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CompanyRecord> CreateAsync(CompanyInput input, CancellationToken cancellationToken)
    {
        var normalizedCode = Validate(input);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (await ReadAsync(normalizedCode, cancellationToken) is not null)
            {
                throw new CompanyConflictException($"CompanyCode '{normalizedCode}' already exists.");
            }

            if ((await storage.ListDirectoriesAsync(CompanyRoot, cancellationToken)).Count >= MaximumCompanies)
            {
                throw new CompanyConflictException($"A maximum of {MaximumCompanies} companies is supported in this phase.");
            }

            var now = DateTimeOffset.UtcNow;
            var record = new CompanyRecord(normalizedCode, input.Name!.Trim(), NormalizeDescription(input.Description), now, now);
            await WriteAsync(record, cancellationToken);
            return record;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CompanyRecord?> UpdateAsync(string normalizedRouteCode, CompanyInput input, CancellationToken cancellationToken)
    {
        var normalizedBodyCode = Validate(input);
        if (!StringComparer.Ordinal.Equals(normalizedRouteCode, normalizedBodyCode))
        {
            throw new CompanyInputException(new Dictionary<string, string[]>
            {
                ["companyCode"] = ["CompanyCode cannot be changed. Create a new company instead."]
            });
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var current = await ReadAsync(normalizedRouteCode, cancellationToken);
            if (current is null)
            {
                return null;
            }

            var updated = current with
            {
                Name = input.Name!.Trim(),
                Description = NormalizeDescription(input.Description),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await WriteAsync(updated, cancellationToken);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> DeleteAsync(string normalizedCode, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (await ReadAsync(normalizedCode, cancellationToken) is null)
            {
                return false;
            }

            await storage.DeleteDirectoryAsync(CompanyDirectory(normalizedCode), cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Validate(CompanyInput input)
    {
        var errors = new Dictionary<string, string[]>();
        if (!CompanyCode.TryNormalize(input.CompanyCode, out var normalizedCode))
        {
            errors["companyCode"] = CompanyCode.ValidationErrors(input.CompanyCode)["companyCode"];
        }

        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 120)
        {
            errors["name"] = ["Name is required and must be at most 120 characters."];
        }

        if (input.Description?.Length > 500)
        {
            errors["description"] = ["Description must be at most 500 characters."];
        }

        if (errors.Count > 0)
        {
            throw new CompanyInputException(errors);
        }

        return normalizedCode;
    }

    private async Task<CompanyRecord?> ReadAsync(string code, CancellationToken cancellationToken)
    {
        if (!CompanyCode.TryNormalize(code, out var normalized)) return null;

        var json = await storage.ReadTextAsync(CompanyFile(normalized), cancellationToken);
        var record = json is null ? null : JsonSerializer.Deserialize<CompanyRecord>(json, JsonOptions);
        return string.Equals(record?.CompanyCode, normalized, StringComparison.Ordinal) ? record : null;
    }

    private Task WriteAsync(CompanyRecord record, CancellationToken cancellationToken) =>
        storage.WriteTextAsync(CompanyFile(record.CompanyCode), JsonSerializer.Serialize(record, JsonOptions), cancellationToken);

    private static string? NormalizeDescription(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : description.Trim();

    private static string CompanyDirectory(string code) => $"{CompanyRoot}/{code}";
    private static string CompanyFile(string code) => $"{CompanyDirectory(code)}/company.json";
}
