namespace Factsheet.Web.Storage;

public interface IFileStorage
{
    Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken);
    Task WriteTextAsync(string relativePath, string contents, CancellationToken cancellationToken);
    Task<bool> TryCreateTextAsync(string relativePath, string contents, CancellationToken cancellationToken);
    Task<IReadOnlyList<StoredFile>> ListFilesAsync(string relativePath, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> ListDirectoriesAsync(string relativePath, CancellationToken cancellationToken);
    Task DeleteDirectoryAsync(string relativePath, CancellationToken cancellationToken);
}

public sealed record StoredFile(string Name, DateTimeOffset LastModifiedAt);
