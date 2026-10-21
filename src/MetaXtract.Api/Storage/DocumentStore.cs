using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Documentation;

namespace MetaXtract.Api.Storage;

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>
/// Local JSON file store for generated documents. Writes are atomic (temp file + rename), so a
/// failed or interrupted generation never leaves a half-written file behind.
/// </summary>
public sealed class DocumentStore
{
    public const string DatabaseFileName = "database.json";

    /// <summary>Attempts at replacing a file that a reader has open (Windows refuses the rename meanwhile).</summary>
    public const int ReplaceAttempts = 5;

    private readonly ILogger<DocumentStore> _logger;
    private IndexCache? _indexCache;

    private sealed record IndexCache(DateTime LastWriteUtc, DatabaseIndex Index);

    public DocumentStore(IOptions<DocumentationOptions> options, IOptions<DatabaseOptions> database, IHostEnvironment environment, ILogger<DocumentStore> logger)
    {
        _logger = logger;
        var name = ConnectionDescription.Describe(database.Value).Database;
        DatabaseFolder = DocumentationOptions.DatabaseFolderName(name);
        DirectoryPath = DocumentationOptions.ResolveDirectory(options.Value.OutputDirectory, environment.ContentRootPath, name);
    }

    public string DirectoryPath { get; }

    /// <summary>The configured database as a folder name (what "{database}" in the folder settings becomes).</summary>
    public string DatabaseFolder { get; }

    public static string SchemaFileName(string schema, string table) => $"{Safe(schema)}.{Safe(table)}.json";
    public static string DataFileName(string schema, string table) => $"{Safe(schema)}.{Safe(table)}.data.json";

    private static string Safe(string name) =>
        DocumentationOptions.ReplaceInvalidFileNameChars(name).TrimEnd('.', ' ');

    /// <summary>
    /// Opens a file for reading without blocking writers: the atomic replace (rename over the file) and
    /// deletes still work while it is being read or downloaded.
    /// </summary>
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);

    public async Task WriteAsync<T>(string fileName, T document, CancellationToken ct)
    {
        var target = ResolvePath(fileName);
        Directory.CreateDirectory(DirectoryPath);
        var temp = Path.Combine(DirectoryPath, $".{fileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                await JsonSerializer.SerializeAsync(stream, document, JsonDefaults.Options, ct);
            await ReplaceAsync(temp, target, ct);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <summary>
    /// Renames <paramref name="source"/> over <paramref name="target"/>, retrying with a short backoff while
    /// another process (an editor, antivirus, a reader without FileShare.Delete) holds the target open.
    /// </summary>
    public static async Task ReplaceAsync(string source, string target, CancellationToken ct, int attempts = ReplaceAttempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // File.Replace (ReplaceFile on Windows) works while readers hold the target open with
                // FileShare.Delete (see OpenShared); File.Move refuses any open target on Windows.
                if (File.Exists(target))
                    File.Replace(source, target, destinationBackupFileName: null, ignoreMetadataErrors: true);
                else
                    File.Move(source, target);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (1 << (attempt - 1))), ct);
            }
        }
    }

    /// <summary>Full path of an existing generated file, or null. Only plain file names inside the output folder are accepted.</summary>
    public string? GetExistingPath(string fileName)
    {
        var path = ResolvePath(fileName);
        return File.Exists(path) ? path : null;
    }

    public bool Exists(string fileName) => GetExistingPath(fileName) is not null;

    /// <summary>
    /// Full path of an existing file listed by <see cref="ListFiles"/> ('/'-separated, subfolders allowed),
    /// or null. Rejects rooted paths, '..' segments and hidden or temp files, so nothing outside the
    /// output folder can be read.
    /// </summary>
    public string? GetListedFilePath(string relativePath) => ResolveFileUnder(DirectoryPath, relativePath);

    /// <summary>
    /// Full path of an existing file inside <paramref name="directory"/> for a '/'-separated relative path, or
    /// null. Rejects rooted paths, '..' and hidden segments, so nothing outside the directory can be read.
    /// </summary>
    public static string? ResolveFileUnder(string directory, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains(':'))
            return null;
        var segments = relativePath.Split('/', '\\');
        if (segments.Any(s => s.Length == 0 || s.StartsWith('.')))
            return null;
        var root = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(directory, Path.Combine(segments)));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    public void Delete(string fileName)
    {
        var path = ResolvePath(fileName);
        if (File.Exists(path))
        {
            File.Delete(path);
            _logger.LogInformation("Removed stale file {File}", fileName);
        }
    }

    /// <summary>
    /// Deletes every file <see cref="ListFiles"/> shows (hidden and temp files stay), then empty subfolders. The
    /// output folder itself is kept. Call through <see cref="Documentation.DocumentationGenerator.DeleteAllFilesAsync"/>
    /// so it cannot overlap a generation run.
    /// </summary>
    public DeleteFilesResult DeleteAllFiles()
    {
        var result = DeleteFilesUnder(DirectoryPath, ListFiles().Select(f => f.Path), _logger);
        Volatile.Write(ref _indexCache, null);
        return result;
    }

    /// <summary>
    /// Deletes files given as '/'-separated paths relative to <paramref name="directory"/> (each checked with
    /// <see cref="ResolveFileUnder"/>), then removes subfolders left empty. A file that cannot be deleted is
    /// reported in <see cref="DeleteFilesResult.Failed"/>; the others are still deleted.
    /// </summary>
    public static DeleteFilesResult DeleteFilesUnder(string directory, IEnumerable<string> relativePaths, ILogger logger)
    {
        var deleted = 0;
        var failed = new List<string>();
        foreach (var relative in relativePaths)
        {
            var full = ResolveFileUnder(directory, relative);
            if (full is null)
                continue;
            try
            {
                File.Delete(full);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not delete {File}", full);
                failed.Add(relative);
            }
        }
        if (Directory.Exists(directory))
        {
            // Deepest first, so a folder whose subfolders were all empty becomes empty too. Hidden folders stay.
            foreach (var dir in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories)
                         .Where(d => !Path.GetRelativePath(directory, d).Split(Path.DirectorySeparatorChar).Any(s => s.StartsWith('.')))
                         .OrderByDescending(d => d.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(ex, "Could not remove folder {Folder}", dir);
                }
            }
        }
        logger.LogInformation("Deleted {Count} file(s) in {Directory}; {Failed} could not be deleted", deleted, directory, failed.Count);
        return new DeleteFilesResult(deleted, failed);
    }

    /// <summary>Lists generated files (relative paths with '/'), skipping in-progress temp files.</summary>
    public IReadOnlyList<GeneratedFileInfo> ListFiles()
    {
        if (!Directory.Exists(DirectoryPath))
            return [];
        return new DirectoryInfo(DirectoryPath).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(DirectoryPath, f.FullName).Split(Path.DirectorySeparatorChar).Any(s => s.StartsWith('.')))
            .Select(f =>
            {
                var relative = Path.GetRelativePath(DirectoryPath, f.FullName).Replace('\\', '/');
                var kind = relative == DatabaseFileName ? "database"
                    : f.Name.EndsWith(".data.json", StringComparison.OrdinalIgnoreCase) ? "tableData"
                    : f.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ? "tableSchema"
                    : f.Extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ? "markdown"
                    : "other";
                return new GeneratedFileInfo(relative, kind, f.Length, f.LastWriteTimeUtc);
            })
            .OrderBy(f => f.Kind == "database" ? 0 : f.Kind == "markdown" ? 2 : 1)
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Reads the table index from database.json (cached until the file changes).</summary>
    public async Task<DatabaseIndex?> ReadIndexAsync(CancellationToken ct)
    {
        var path = GetExistingPath(DatabaseFileName);
        if (path is null)
            return null;

        // The cache is an immutable record swapped as one reference, so concurrent requests never see a torn value.
        var lastWrite = File.GetLastWriteTimeUtc(path);
        if (Volatile.Read(ref _indexCache) is { } cached && cached.LastWriteUtc == lastWrite)
            return cached.Index;

        try
        {
            await using var stream = OpenShared(path);
            var index = await JsonSerializer.DeserializeAsync<DatabaseIndex>(stream, JsonDefaults.Options, ct)
                        ?? throw new JsonException("database.json is empty");
            Volatile.Write(ref _indexCache, new IndexCache(lastWrite, index));
            return index;
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "database.json is not valid JSON");
            return null;
        }
    }

    private string ResolvePath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(['/', '\\']) >= 0 || fileName.Contains(".."))
            throw new ArgumentException($"Invalid document file name '{fileName}'.", nameof(fileName));
        var full = Path.GetFullPath(Path.Combine(DirectoryPath, fileName));
        if (!full.StartsWith(DirectoryPath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid document file name '{fileName}'.", nameof(fileName));
        return full;
    }

    private void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException ex) { _logger.LogWarning(ex, "Could not delete temp file {Path}", path); }
    }
}

/// <summary>Subset of database.json needed to serve the read endpoints.</summary>
public sealed class DatabaseIndex
{
    public IndexMeta? Meta { get; init; }
    public List<TableEntry> Tables { get; init; } = [];
    /// <summary>The "generation" block of database.json (last run summary), passed through as-is.</summary>
    public JsonElement? Generation { get; init; }

    public TableEntry? Find(string schema, string table) =>
        Tables.FirstOrDefault(t => string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(t.Name, table, StringComparison.OrdinalIgnoreCase));
}

public sealed record GeneratedFileInfo(string Path, string Kind, long SizeBytes, DateTime LastModifiedUtc);

/// <summary>Outcome of deleting all files of a folder: how many were deleted and the paths that could not be.</summary>
public sealed record DeleteFilesResult(int Deleted, IReadOnlyList<string> Failed);

public sealed class IndexMeta
{
    public DateTime GeneratedAtUtc { get; init; }
    public string? GenerationRunId { get; init; }
    public IndexSource? Source { get; init; }
}

public sealed class IndexSource
{
    public string? Database { get; init; }
}
