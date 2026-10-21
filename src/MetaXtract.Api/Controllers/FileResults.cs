using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Controllers;

/// <summary>File and zip responses shared by the controllers that serve generated folders.</summary>
internal static class FileResults
{
    /// <summary>
    /// Streams a file opened with shared read/delete access, so a generation run can replace it while it is
    /// being downloaded. A <paramref name="downloadName"/> makes the response an attachment.
    /// </summary>
    public static FileStreamResult SharedFile(this ControllerBase controller, string fullPath, string contentType, string? downloadName = null) =>
        downloadName is null
            ? controller.File(DocumentStore.OpenShared(fullPath), contentType)
            : controller.File(DocumentStore.OpenShared(fullPath), contentType, downloadName);

    /// <summary>
    /// Zips the listed files (see <see cref="FileArchive.CreateAsync"/>) and streams the zip; the number of
    /// files left out by <paramref name="include"/> goes in the <see cref="FileArchive.SkippedHeader"/> header.
    /// </summary>
    public static async Task<FileStreamResult> ZipAsync(this ControllerBase controller,
        IEnumerable<(string EntryName, string? FullPath)> files, Func<string, bool> include, string downloadName, CancellationToken ct)
    {
        var (zip, skipped) = await FileArchive.CreateAsync(files, include, ct);
        controller.Response.Headers[FileArchive.SkippedHeader] = skipped.ToString(CultureInfo.InvariantCulture);
        return controller.File(zip, "application/zip", downloadName);
    }

    /// <summary>
    /// Delete-all requests must repeat the database folder name (data\{database}), ignoring case and surrounding
    /// spaces, so a stray request or click cannot empty a folder.
    /// </summary>
    public static bool ConfirmsDatabase(string? confirm, string databaseFolder) =>
        !string.IsNullOrWhiteSpace(confirm) && string.Equals(confirm.Trim(), databaseFolder, StringComparison.OrdinalIgnoreCase);

    public static ObjectResult ConfirmationRequired(this ControllerBase controller, string databaseFolder) => controller.Problem(
        $"Type the database name '{databaseFolder}' to confirm. Nothing was deleted.",
        statusCode: StatusCodes.Status400BadRequest, title: "Confirmation required");

    /// <summary>200 with the counts; the paths that could not be deleted are listed (files stay where they are).</summary>
    public static OkObjectResult Deleted(this ControllerBase controller, DeleteFilesResult result) =>
        controller.Ok(new { deleted = result.Deleted, failed = result.Failed });
}
