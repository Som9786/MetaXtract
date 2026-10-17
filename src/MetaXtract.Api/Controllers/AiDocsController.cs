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
            },
            snapshot = new { exists = index is not null, generatedAtUtc = exportedUtc, database = exportName },
            agents = installed.Where(a => a.Supported).Select(a => new { a.Command, a.Name, a.Tested }),
            unsupportedAgents = installed.Where(a => !a.Supported).Select(a => new { a.Command, a.Name }),
            scriptPath = aiDocs.ScriptPath,
            promptAvailable = aiDocs.PromptPath is not null,
        });
    }

    /// <summary>Files in the AI documentation catalog (Markdown documents and UI data).</summary>
    [HttpGet("files")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Files() => Ok(new { directory = aiDocs.CatalogPath, files = aiDocs.ListCatalogFiles() });

    /// <summary>One catalog file by its path from GET /files.</summary>
    /// <remarks>
    /// Markdown documents can contain sanitized sample rows, so they need role MetaXtract.DataReader like the
    /// *.data.json files; UI data (JSON) holds no sample values.
    /// </remarks>
    [HttpGet("files/content")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FileContent([FromQuery] string path, [FromServices] IAuthorizationService authorization)
    {
        var fullPath = aiDocs.GetCatalogFilePath(path);
        if (fullPath is null)
            return Problem($"File '{path}' was not found in the AI documentation folder.", statusCode: StatusCodes.Status404NotFound, title: "Document not found");

        var isMarkdown = fullPath.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        if (isMarkdown && !(await authorization.AuthorizeAsync(User, AuthPolicies.ReadData)).Succeeded)
            return Problem("Your account is not allowed to view sample data, which the AI documents contain.",
                statusCode: StatusCodes.Status403Forbidden, title: "Data reader role required");

        return PhysicalFile(fullPath, isMarkdown ? "text/markdown; charset=utf-8" : "application/json; charset=utf-8", Path.GetFileName(fullPath));
    }

    /// <summary>All AI documentation files as one zip.</summary>
    /// <remarks>
    /// Markdown documents are only included for role MetaXtract.DataReader; the number left out is in the
    /// X-MetaXtract-Skipped response header.
    /// </remarks>
    [HttpGet("files/archive")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FileArchive([FromServices] IAuthorizationService authorization, CancellationToken ct)
    {
        var files = aiDocs.ListCatalogFiles();
        if (files.Count == 0)
            return Problem("No AI documentation has been generated yet. Run Generate-Docs first.", statusCode: StatusCodes.Status404NotFound, title: "Not generated");

        var includeMarkdown = (await authorization.AuthorizeAsync(User, AuthPolicies.ReadData)).Succeeded;
        var (zip, skipped) = await Storage.FileArchive.CreateAsync(
            files.Select(f => (f.Path, aiDocs.GetCatalogFilePath(f.Path))),
            path => includeMarkdown || !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase), ct);
        Response.Headers[Storage.FileArchive.SkippedHeader] = skipped.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return File(zip, "application/zip", Storage.FileArchive.NameFor(aiDocs.CatalogPath));
    }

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
            ? Problem($"{AiDocumentation.PromptFileName} was not found next to MetaXtract.", statusCode: StatusCodes.Status404NotFound, title: "Prompt not found")
            : PhysicalFile(path, "text/markdown; charset=utf-8");
    }
}
