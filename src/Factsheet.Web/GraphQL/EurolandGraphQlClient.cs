using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Factsheet.Web.MarketData;
using Microsoft.Extensions.Options;

namespace Factsheet.Web.GraphQL;

public sealed class EurolandGraphQlClient(
    HttpClient httpClient,
    IOptions<EurolandGraphQlOptions> options,
    GraphQlDocumentCatalog documents)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly EurolandGraphQlOptions _options = options.Value;

    public Task<TickerUpdateData> GetTickerUpdateAsync(string companyCode, int instrumentId, CancellationToken cancellationToken) =>
        ExecuteAsync<TickerUpdateVariables, TickerUpdateData>(
            companyCode,
            "TickerUpdate",
            new TickerUpdateVariables([instrumentId], AdjClose: false, ToCurrency: null, AdditionalRealtimeIds: []),
            cancellationToken);

    public Task<ChartHistoryData> GetChartHistoryAsync(
        string companyCode,
        ChartHistoryVariables variables,
        CancellationToken cancellationToken) =>
        ExecuteAsync<ChartHistoryVariables, ChartHistoryData>(companyCode, "ChartHistory", variables, cancellationToken);

    public Task<CompanyConfigurationData> GetCompanyConfigurationAsync(string companyCode, CancellationToken cancellationToken) =>
        ExecuteRequestAsync<GraphQlQueryRequest, CompanyConfigurationData>(
            BuildConfigurationUri(companyCode),
            new GraphQlQueryRequest(documents.Get("CompanyConfiguration")),
            cancellationToken);

    private async Task<TData> ExecuteAsync<TVariables, TData>(
        string companyCode,
        string operationName,
        TVariables variables,
        CancellationToken cancellationToken)
    {
        return await ExecuteRequestAsync<GraphQlRequest<TVariables>, TData>(
            BuildRequestUri(companyCode, operationName),
            new GraphQlRequest<TVariables>(operationName, documents.Get(operationName), variables),
            cancellationToken);
    }

    private async Task<TData> ExecuteRequestAsync<TRequest, TData>(Uri requestUri, TRequest body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
        request.Headers.Accept.ParseAdd("application/graphql-response+json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Content = JsonContent.Create(body, options: JsonOptions);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GraphQlTimeoutException(_options.TimeoutSeconds, exception);
        }
        catch (HttpRequestException exception)
        {
            throw new GraphQlTransportException("Could not reach the Euroland GraphQL endpoint.", exception);
        }

        using (response)
        {
            GraphQlEnvelope<TData>? envelope;
            try
            {
                envelope = await response.Content.ReadFromJsonAsync<GraphQlEnvelope<TData>>(JsonOptions, cancellationToken);
            }
            catch (JsonException exception)
            {
                throw new GraphQlTransportException("The Euroland GraphQL endpoint returned invalid JSON.", exception);
            }

            if (envelope?.Errors is { Count: > 0 })
            {
                throw new GraphQlResponseException(envelope.Errors.Select(error => error.Message).ToArray(), (int)response.StatusCode);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new GraphQlHttpException((int)response.StatusCode);
            }

            if (envelope is null || envelope.Data is null)
            {
                throw new GraphQlTransportException("The Euroland GraphQL response did not contain data.");
            }

            return envelope.Data!;
        }
    }

    private Uri BuildRequestUri(string companyCode, string operationName)
    {
        var builder = new UriBuilder(_options.Endpoint);
        builder.Query = string.Join('&',
            $"companycode={Uri.EscapeDataString(companyCode)}",
            "lang=",
            $"name={Uri.EscapeDataString(operationName)}");
        return builder.Uri;
    }

    private Uri BuildConfigurationUri(string companyCode)
    {
        var builder = new UriBuilder(_options.ConfigurationEndpoint)
        {
            Query = $"companyCode={Uri.EscapeDataString(companyCode)}&lang="
        };
        return builder.Uri;
    }
}
