using System.Text.Json;
using System.Text.RegularExpressions;
using Factsheet.Web.Companies;
using Factsheet.Web.Factsheets;
using Factsheet.Web.MarketData;
using Factsheet.Web.Storage;

namespace Factsheet.Web.Ai;

public sealed record DesignerChatEntry(string Id, string Role, string Content, DateTimeOffset CreatedAt, IReadOnlyList<string> ReferenceImages);
public sealed record DesignerChatHistory(IReadOnlyList<DesignerChatEntry> Messages);
public sealed record DesignerChatHistoryInput(IReadOnlyList<DesignerChatEntry?>? Messages);

public sealed class DesignerChatHistoryService(IFileStorage storage, CompanyService companies)
{
    private const int MaximumMessages = 100;
    private const int MaximumStoredCharacters = 256_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex ImageNamePattern = new("^[A-Za-z0-9._ -]{1,100}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public async Task<DesignerChatHistory> GetAsync(string companyCode, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var json = await storage.ReadTextAsync(PathFor(code), cancellationToken);
        if (json is null) return new DesignerChatHistory(Array.Empty<DesignerChatEntry>());
        try
        {
            var history = JsonSerializer.Deserialize<DesignerChatHistory>(json, JsonOptions)
                ?? throw new FactsheetDataException("The saved AI chat history is invalid.");
            return history;
        }
        catch (JsonException exception)
        {
            throw new FactsheetDataException("The saved AI chat history is invalid.", exception);
        }
    }

    public async Task<DesignerChatHistory> SaveAsync(string companyCode, DesignerChatHistoryInput input, CancellationToken cancellationToken)
    {
        var code = await RequireCompanyAsync(companyCode, cancellationToken);
        var messages = input.Messages ?? Array.Empty<DesignerChatEntry?>();
        if (messages.Count > MaximumMessages)
        {
            throw Invalid("Chat history can contain at most 100 messages.");
        }

        var output = new List<DesignerChatEntry>(messages.Count);
        var totalCharacters = 0;
        foreach (var message in messages)
        {
            if (message is null || !Guid.TryParse(message.Id, out _) || message.Role is not ("user" or "assistant")
                || message.Role == "user" && string.IsNullOrWhiteSpace(message.Content))
            {
                throw Invalid("Chat history contains an invalid message.");
            }

            totalCharacters += message.Content.Length;
            if (message.Content.Length > 20_000 || totalCharacters > MaximumStoredCharacters)
            {
                throw Invalid("Chat history exceeds the permitted size.");
            }

            var images = message.ReferenceImages ?? Array.Empty<string>();
            if (images.Count > 3 || images.Any(name => !ImageNamePattern.IsMatch(name)))
            {
                throw Invalid("Chat history contains an invalid screenshot reference.");
            }

            output.Add(message with { Content = message.Content, ReferenceImages = images.ToArray() });
        }

        var historyToSave = new DesignerChatHistory(output);
        await storage.WriteTextAsync(PathFor(code), JsonSerializer.Serialize(historyToSave, JsonOptions), cancellationToken);
        return historyToSave;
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

    private static string PathFor(string code) => $"companies/{code}/designer/chat-history.json";
    private static MarketDataInputException Invalid(string message) => new(new Dictionary<string, string[]> { ["messages"] = [message] });
}
