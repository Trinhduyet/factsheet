namespace Factsheet.Web.Factsheets;

public enum FactsheetDataSourceKind
{
    CompanyProfile,
    CompanyContent,
    MarketQuote,
    MarketHistory,
    FinancialDatasets
}

/// <summary>Closed registry for the only source identifiers templates may request.</summary>
public sealed class DataSourceRegistry
{
    private static readonly IReadOnlyDictionary<string, FactsheetDataSourceKind> Sources =
        new Dictionary<string, FactsheetDataSourceKind>(StringComparer.Ordinal)
        {
            ["company.profile"] = FactsheetDataSourceKind.CompanyProfile,
            ["company.content"] = FactsheetDataSourceKind.CompanyContent,
            ["market.quote"] = FactsheetDataSourceKind.MarketQuote,
            ["market.history"] = FactsheetDataSourceKind.MarketHistory,
            ["financial.datasets"] = FactsheetDataSourceKind.FinancialDatasets
        };

    public IReadOnlyCollection<string> RegisteredSourceNames => Sources.Keys.ToArray();

    public bool TryResolve(string name, out FactsheetDataSourceKind kind) => Sources.TryGetValue(name, out kind);

    public static bool IsRegistered(string name) => Sources.ContainsKey(name);
}
