using System.IO.Compression;

namespace MetaXtract.Api.Storage;

/// <summary>Builds a zip of listed files for "Download all"; files the caller may not read are left out and counted.</summary>
public static class FileArchive
{
    public const string SkippedHeader = "X-MetaXtract-Skipped";

    /// <param name="files">Entries as (path inside the zip, full path on disk); null full paths are ignored.</param>
    /// <param name="include">Whether the caller may receive the file at this full path.</param>
    public static async Task<(MemoryStream Zip, int Skipped)> CreateAsync(
        IEnumerable<(string EntryName, string? FullPath)> files, Func<string, bool> include, CancellationToken ct)
    {
        var skipped = 0;
        var buffer = new MemoryStream();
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
                await using var source = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
                await using var target = entry.Open();
                await source.CopyToAsync(target, ct);
            }
        }
        buffer.Position = 0;
        return (buffer, skipped);
    }

    /// <summary>Zip file name such as metaxtract-catalog-20261017-120000.zip.</summary>
    public static string NameFor(string directory) =>
        $"metaxtract-{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip";
}
