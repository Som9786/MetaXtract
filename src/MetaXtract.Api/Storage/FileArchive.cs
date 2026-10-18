using System.IO.Compression;

namespace MetaXtract.Api.Storage;

/// <summary>Builds a zip of listed files for "Download all"; files the caller may not read are left out and counted.</summary>
public static class FileArchive
{
    public const string SkippedHeader = "X-MetaXtract-Skipped";

    /// <summary>
    /// Writes the zip to a temporary file that is deleted when the returned stream is closed, so large
    /// folders are streamed to the client instead of being held in memory.
    /// </summary>
    /// <param name="files">Entries as (path inside the zip, full path on disk); null full paths are ignored.</param>
    /// <param name="include">Whether the caller may receive the file at this full path.</param>
    /// <param name="ct">Cancels building the zip (the temporary file is removed).</param>
    public static async Task<(Stream Zip, int Skipped)> CreateAsync(
        IEnumerable<(string EntryName, string? FullPath)> files, Func<string, bool> include, CancellationToken ct)
    {
        var skipped = 0;
        var buffer = new FileStream(Path.Combine(Path.GetTempPath(), $"metaxtract-{Guid.NewGuid():N}.zip"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (entryName, fullPath) in files)
                {
                    if (fullPath is null)
                        continue;
                    if (!include(fullPath))
                    {
                        skipped++;
                        continue;
                    }
                    var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                    await using var source = DocumentStore.OpenShared(fullPath);
                    await using var target = entry.Open();
                    await source.CopyToAsync(target, ct);
                }
            }
            buffer.Position = 0;
            return (buffer, skipped);
        }
        catch
        {
            await buffer.DisposeAsync();
            throw;
        }
    }

    /// <summary>Zip file name such as metaxtract-Sales-catalog-20261017-120000.zip (database folder name, then the folder).</summary>
    public static string NameFor(string databaseFolder, string directory) =>
        $"metaxtract-{databaseFolder}-{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";
}
