using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MetaXtract.Api.Documentation;
using MetaXtract.Api.Security;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Controllers;

/// <summary>
/// Read-only information for the AI documentation step (Generate-Docs): catalog status, installed AI agents
/// and the prompt. Nothing here runs an agent or contacts an AI provider.
/// </summary>
[ApiController]
[Route("api/ai-docs")]
[Produces("application/json")]
public sealed class AiDocsController(AiDocumentation aiDocs, DocumentStore store) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var catalog = aiDocs.GetCatalogStatus();
        var index = await store.ReadIndexAsync(ct);
        var exportedUtc = index?.Meta?.GeneratedAtUtc;
        var exportName = index?.Meta?.Source?.Database;
        var installed = aiDocs.FindInstalledAgents();

        // Out of date when the snapshot is newer than the documentation, or describes another database.
        var outOfDate = catalog.Exists && exportedUtc is not null
            && (catalog.UpdatedUtc < exportedUtc
                || (exportName is not null && catalog.DatabaseName is not null && !string.Equals(exportName, catalog.DatabaseName, StringComparison.OrdinalIgnoreCase)));

        // Complete when every file the prompt asks for the snapshot's tables exists and was written after the snapshot.
        var expected = index is null ? [] : AiDocumentation.ExpectedCatalogFiles(index.Tables.Select(t => t.FullName));
        var written = aiDocs.ListCatalogFiles()
            .Where(f => exportedUtc is null || f.LastModifiedUtc >= exportedUtc)
            .Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var present = expected.Count(written.Contains);
        var run = aiDocs.ReadLastRun();

        return Ok(new
        {
            catalog = new
            {
                catalog.Exists,
                catalog.FileCount,
                catalog.UpdatedUtc,
                catalog.DatabaseName,
                catalog.TableCount,
                outOfDate,
                directory = aiDocs.CatalogPath,
                expectedFiles = expected.Count,
                presentFiles = present,
                complete = expected.Count > 0 && present == expected.Count,
            },
            run,
            snapshot = new { exists = index is not null, generatedAtUtc = exportedUtc, database = exportName },
            agents = installed.Where(a => a.Supported).Select(a => new { a.Command, a.Name, a.Tested }),
            unsupportedAgents = installed.Where(a => !a.Supported).Select(a => new { a.Command, a.Name }),
            scriptPath = aiDocs.ScriptPath,
            databaseFolder = aiDocs.DatabaseFolder,
            promptAvailable = aiDocs.PromptPath is not null,
        });
    }

    /// <summary>Files in the AI documentation catalog (Markdown documents and JSON files).</summary>
    [HttpGet("files")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Files() => Ok(new { directory = aiDocs.CatalogPath, files = aiDocs.ListCatalogFiles() });

    /// <summary>One catalog file by its path from GET /files.</summary>
    /// <remarks>
    /// Requires role MetaXtract.DataReader for every catalog file: an AI agent wrote them, so Markdown and
    /// JSON alike may contain sample values from the *.data.json files.
    /// </remarks>
    [HttpGet("files/content")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FileContent([FromQuery] string path, [FromServices] IAuthorizationService authorization)
    {
        if (!await CanReadDataAsync(authorization))
            return DataReaderRequired();

        var fullPath = aiDocs.GetCatalogFilePath(path);
        if (fullPath is null)
            return Problem($"File '{path}' was not found in the AI documentation folder.", statusCode: StatusCodes.Status404NotFound, title: "Document not found");

        var isMarkdown = fullPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        return this.SharedFile(fullPath, isMarkdown ? "text/markdown; charset=utf-8" : "application/json; charset=utf-8", Path.GetFileName(fullPath));
    }

    /// <summary>All AI documentation files as one zip, inside a catalog/ folder (catalog/tables/..., catalog/documentation/...).</summary>
    /// <remarks>
    /// Requires role MetaXtract.DataReader, like each catalog file. The X-MetaXtract-Skipped response header
    /// is kept for symmetry with the extracted-files zip and is always 0 here.
    /// </remarks>
    [HttpGet("files/archive")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FileArchive([FromServices] IAuthorizationService authorization, CancellationToken ct)
    {
        if (!await CanReadDataAsync(authorization))
            return DataReaderRequired();

        var files = aiDocs.ListCatalogFiles();
        if (files.Count == 0)
            return Problem("No AI documentation has been generated yet. Run Generate-Docs first.", statusCode: StatusCodes.Status404NotFound, title: "Not generated");

        return await this.ZipAsync(files.Select(f => (CatalogEntryName(f.Path), aiDocs.GetCatalogFilePath(f.Path))), _ => true,
            Storage.FileArchive.NameFor(aiDocs.DatabaseFolder, aiDocs.CatalogPath), ct);
    }

    /// <summary>Deletes all AI documentation files (data\{database}\catalog). The snapshot files are not touched.</summary>
    /// <remarks>
    /// Requires role MetaXtract.Generator and <paramref name="confirm"/> = the database folder name. Refused (409)
    /// while Generate-Docs is running. Only Markdown and JSON files are deleted; the folder itself is kept.
    /// </remarks>
    [HttpDelete("files")]
    [Authorize(Policy = AuthPolicies.Generate)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public IActionResult DeleteAllFiles([FromQuery] string? confirm, [FromServices] ILogger<AiDocsController> logger)
    {
        if (!FileResults.ConfirmsDatabase(confirm, aiDocs.DatabaseFolder))
            return this.ConfirmationRequired(aiDocs.DatabaseFolder);
        if (aiDocs.ReadLastRun()?.Status == "running")
            return Problem("Generate-Docs is running. Wait until it finishes or stop it, then delete. Nothing was deleted.",
                statusCode: StatusCodes.Status409Conflict, title: "Generate-Docs is running");

        var result = aiDocs.DeleteCatalogFiles(logger);
        logger.LogWarning("{User} deleted all AI documentation files: {Deleted} deleted, {Failed} failed", User.Identity?.Name, result.Deleted, result.Failed.Count);
        return this.Deleted(result);
    }

    /// <summary>Path of a catalog file inside the zip: everything sits in a catalog/ folder.</summary>
    public static string CatalogEntryName(string relativePath) => "catalog/" + relativePath;

    private async Task<bool> CanReadDataAsync(IAuthorizationService authorization) =>
        (await authorization.AuthorizeAsync(User, AuthPolicies.ReadData)).Succeeded;

    private ObjectResult DataReaderRequired() => Problem(
        "Your account is not allowed to view sample data, which the AI documentation may contain.",
        statusCode: StatusCodes.Status403Forbidden, title: "Data reader role required");

    /// <summary>The AI documentation prompt (Markdown), exactly as Generate-Docs gives it to the agent.</summary>
    [HttpGet("prompt")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [Produces("text/markdown")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public IActionResult Prompt()
    {
        var path = aiDocs.PromptPath;
        return path is null
            ? Problem($"{AiDocumentation.PromptFileName} was not found in the MetaXtract folder.", statusCode: StatusCodes.Status404NotFound, title: "Prompt not found")
            : this.SharedFile(path, "text/markdown; charset=utf-8");
    }
}
