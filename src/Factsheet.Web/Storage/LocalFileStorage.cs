namespace Factsheet.Web.Storage;

public sealed class LocalFileStorage : IFileStorage
{
    private static readonly EnumerationOptions ListingOptions = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };
    private readonly string _rootPath;
    private readonly string _rootPrefix;

    public LocalFileStorage(string rootPath)
    {
        _rootPath = Path.GetFullPath(rootPath);
        _rootPrefix = Path.EndsInDirectorySeparator(_rootPath) ? _rootPath : _rootPath + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(_rootPath);
    }

    public async Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Resolve(relativePath);
        try
        {
            await using var stream = File.Open(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            });
            using var reader = new StreamReader(stream, leaveOpen: true);
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public Task WriteTextAsync(string relativePath, string contents, CancellationToken cancellationToken) =>
        WriteAsync(relativePath, contents, overwrite: true, cancellationToken);

    public Task<bool> TryCreateTextAsync(string relativePath, string contents, CancellationToken cancellationToken) =>
        WriteAsync(relativePath, contents, overwrite: false, cancellationToken);

    private async Task<bool> WriteAsync(string relativePath, string contents, bool overwrite, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Resolve(relativePath);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");

        try
        {
            await File.WriteAllTextAsync(temporaryPath, contents, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite);
            return true;
        }
        catch (IOException) when (!overwrite && File.Exists(path))
        {
            return false;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public Task<IReadOnlyList<StoredFile>> ListFilesAsync(string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Resolve(relativePath);
        IReadOnlyList<StoredFile> files = Directory.Exists(path)
            ? new DirectoryInfo(path).EnumerateFiles("*", ListingOptions)
                .Select(file => new StoredFile(file.Name, file.LastWriteTimeUtc)).ToArray()
            : Array.Empty<StoredFile>();
        return Task.FromResult(files);
    }

    public Task<IReadOnlyList<string>> ListDirectoriesAsync(string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Resolve(relativePath);
        IReadOnlyList<string> directories = Directory.Exists(path)
            ? new DirectoryInfo(path).EnumerateDirectories("*", ListingOptions).Select(directory => directory.Name).ToArray()
            : Array.Empty<string>();
        return Task.FromResult(directories);
    }

    public Task DeleteDirectoryAsync(string relativePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Resolve(relativePath);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        return Task.CompletedTask;
    }

    private string Resolve(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException("A non-empty relative storage path is required.", nameof(relativePath));
        }

        var segments = relativePath.Split('/');
        if (segments.Any(segment => !StoragePath.IsSafeSegment(segment)))
        {
            throw new ArgumentException("The relative storage path contains an invalid segment.", nameof(relativePath));
        }

        var path = Path.GetFullPath(Path.Combine(_rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(_rootPrefix, comparison))
        {
            throw new ArgumentException("The storage path must remain inside the configured data root.", nameof(relativePath));
        }

        var current = _rootPath;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new IOException("Storage paths cannot traverse symbolic links or reparse points.");
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                break;
            }
        }

        return path;
    }
}
