using System.Text.RegularExpressions;
using Factsheet.Web.Storage;

namespace Factsheet.Web.Companies;

public static partial class CompanyCode
{
    public const int MaximumLength = 32;

    [GeneratedRegex("^[A-Z0-9]+(?:-[A-Z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = value?.Trim().ToUpperInvariant() ?? string.Empty;
        return normalized.Length <= MaximumLength && Pattern().IsMatch(normalized) && StoragePath.IsSafeSegment(normalized);
    }

    public static Dictionary<string, string[]> ValidationErrors(string? value) => new()
    {
        ["companyCode"] = [$"CompanyCode '{value}' must contain 1–32 letters or digits, with optional single hyphens between segments."]
    };
}
