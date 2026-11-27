namespace Factsheet.Web.GraphQL;

public sealed class EurolandGraphQlOptions
{
    public const string SectionName = "GraphQL";

    public string Endpoint { get; init; } = "https://dev.vn.euroland.com/tools/apigateway/graphql";
    public string ConfigurationEndpoint { get; init; } = "https://dev.vn.euroland.com/tools/sharegraph3/api/sharegraph3/graphql";
    public int TimeoutSeconds { get; init; } = 15;
    public int MaxHistoryDays { get; init; } = 366;
}
