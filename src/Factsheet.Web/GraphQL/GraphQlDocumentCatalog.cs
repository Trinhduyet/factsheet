using System.Collections.Concurrent;
using System.Reflection;

namespace Factsheet.Web.GraphQL;

public sealed class GraphQlDocumentCatalog
{
    private static readonly Assembly Assembly = typeof(GraphQlDocumentCatalog).Assembly;
    private static readonly ConcurrentDictionary<string, string> Documents = new(StringComparer.Ordinal);

    public string Get(string operationName) => Documents.GetOrAdd(operationName, ReadDocument);

    private static string ReadDocument(string operationName)
    {
        if (operationName.Length == 0 || operationName.Any(character => !char.IsAsciiLetterOrDigit(character)))
        {
            throw new ArgumentException("GraphQL operation name is invalid.", nameof(operationName));
        }

        var resourceName = $"Factsheet.Web.GraphQL.{operationName}.graphql";
        using var stream = Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"GraphQL document '{operationName}' is not embedded in the application.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
