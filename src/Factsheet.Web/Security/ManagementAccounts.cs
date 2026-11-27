using System.Security.Claims;
using System.Security.Cryptography;
using Factsheet.Web.Companies;

namespace Factsheet.Web.Security;

internal sealed class ManagementAuthOptions
{
    public const string SectionName = "ManagementAuth";
    public bool AllowInsecureLoopback { get; set; }
    public string? Origin { get; set; }
    public List<ManagementAccountOptions> Accounts { get; set; } = [];
}

internal sealed class ManagementAccountOptions
{
    public string UserName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool IsAdmin { get; set; }
    public List<string> CompanyCodes { get; set; } = [];
}

internal sealed class ManagementAccounts
{
    public const string Scheme = "FactsheetManagement";
    private const int HashIterations = 600_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private static readonly byte[] UnknownAccountSalt = RandomNumberGenerator.GetBytes(SaltSize);
    private readonly Dictionary<string, ManagementAccount> _accounts = new(StringComparer.OrdinalIgnoreCase);

    public ManagementAccounts(ManagementAuthOptions options)
    {
        foreach (var entry in options.Accounts)
        {
            var userName = entry.UserName.Trim();
            if (userName.Length is < 1 or > 80 || userName.Any(char.IsControl))
                throw new InvalidOperationException("Management account names must contain 1–80 characters without control characters.");

            var (salt, hash) = ParseHash(entry.PasswordHash);
            var companies = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in entry.CompanyCodes)
            {
                if (!CompanyCode.TryNormalize(value, out var company))
                    throw new InvalidOperationException("Management company grants must be valid CompanyCodes.");
                companies.Add(company);
            }

            var account = new ManagementAccount(userName, entry.IsAdmin, companies, salt, hash);
            if (!_accounts.TryAdd(userName, account))
                throw new InvalidOperationException("Management account names must be unique.");
        }
    }

    public bool HasAccounts => _accounts.Count > 0;

    public ManagementAccount? Find(ClaimsPrincipal? principal) =>
        principal?.Identity is { IsAuthenticated: true, Name: { } name } && _accounts.TryGetValue(name, out var account)
            ? account
            : null;

    public ManagementAccount? Authenticate(string? userName, string? password)
    {
        if (userName is null || userName.Length is < 1 or > 80 || password is null || password.Length is < 1 or > 256)
            return null;

        _accounts.TryGetValue(userName.Trim(), out var account);
        var candidate = Rfc2898DeriveBytes.Pbkdf2(password, account?.Salt ?? UnknownAccountSalt, HashIterations, HashAlgorithmName.SHA256, HashSize);
        try
        {
            return account is not null && CryptographicOperations.FixedTimeEquals(candidate, account.Hash) ? account : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(candidate);
        }
    }

    private static (byte[] Salt, byte[] Hash) ParseHash(string input)
    {
        var parts = input.Split(':');
        if (parts is ["v1", var saltText, var hashText] && saltText.Length == 24 && hashText.Length == 44)
        {
            var salt = new byte[SaltSize];
            var hash = new byte[HashSize];
            if (Convert.TryFromBase64String(saltText, salt, out var saltLength) && saltLength == SaltSize &&
                Convert.TryFromBase64String(hashText, hash, out var hashLength) && hashLength == HashSize)
                return (salt, hash);
        }

        throw new InvalidOperationException("Management account password hashes must use the documented v1 format.");
    }
}

internal sealed record ManagementAccount(string UserName, bool IsAdmin, IReadOnlySet<string> CompanyCodes, byte[] Salt, byte[] Hash)
{
    public bool CanAccess(string companyCode) => IsAdmin || CompanyCodes.Contains(companyCode);
}
