namespace Factsheet.Web.Companies;

public sealed record CompanyInput(string? CompanyCode, string? Name, string? Description);

public sealed record CompanyRecord(
    string CompanyCode,
    string Name,
    string? Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed class CompanyInputException(Dictionary<string, string[]> errors)
    : Exception("Company input is invalid.")
{
    public Dictionary<string, string[]> Errors { get; } = errors;
}

public sealed class CompanyConflictException(string message) : Exception(message);
