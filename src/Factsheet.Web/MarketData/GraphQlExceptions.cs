namespace Factsheet.Web.MarketData;

public abstract class GraphQlException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class GraphQlResponseException(IReadOnlyList<string> errors, int upstreamStatusCode)
    : GraphQlException("The GraphQL provider returned one or more operation errors.")
{
    public IReadOnlyList<string> Errors { get; } = errors;
    public int UpstreamStatusCode { get; } = upstreamStatusCode;
}

public sealed class GraphQlHttpException(int upstreamStatusCode)
    : GraphQlException($"The GraphQL provider returned HTTP {upstreamStatusCode}.")
{
    public int UpstreamStatusCode { get; } = upstreamStatusCode;
}

public sealed class GraphQlTransportException(string message, Exception? innerException = null)
    : GraphQlException(message, innerException);

public sealed class GraphQlTimeoutException(int timeoutSeconds, Exception innerException)
    : GraphQlException($"The GraphQL request timed out after {timeoutSeconds} seconds.", innerException);

public sealed class InstrumentDataMismatchException(string message)
    : GraphQlException(message);

public sealed class InstrumentNotFoundException(int instrumentId)
    : GraphQlException($"GraphQL returned no data for InstrumentId {instrumentId}.");
