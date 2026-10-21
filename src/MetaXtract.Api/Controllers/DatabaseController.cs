using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Documentation;
using MetaXtract.Api.Security;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Controllers;

/// <summary>
/// Generates and serves the AI-ready database documentation JSON. Read endpoints only serve the
/// generated files and never connect to the database.
/// </summary>
[ApiController]
[Route("api/database")]
[Produces("application/json")]
public sealed class DatabaseController(
    DocumentationGenerator generator,
    DocumentStore store,
    IHostApplicationLifetime lifetime,
    IOptions<DatabaseOptions> databaseOptions,
    IOptions<SamplingOptions> samplingOptions,
    IOptions<SanitizationOptions> sanitizationOptions,
    IOptions<DocumentationOptions> documentationOptions,
    IOptionsMonitor<SecurityOptions> securityOptions,
    IAuthorizationService authorization,
    ILogger<DatabaseController> logger) : ControllerBase
{
    /// <summary>Backend status: configured target, output folder, whether a run is in progress, last run summary.</summary>
    /// <remarks>
    /// Does not connect to the database. Open to everyone so start scripts can wait for the backend, but
    /// without a session it only reports that the backend is online.
    /// </remarks>
    [HttpGet("status")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated != true)
            return Ok(new { status = "online" });

        var options = databaseOptions.Value;
        var connection = ConnectionDescription.Describe(options);
        var index = await store.ReadIndexAsync(ct);
        return Ok(new
        {
            status = "online",
            provider = options.Provider.ToString(),
            server = connection.Server,
            database = connection.Database,
            outputDirectory = store.DirectoryPath,
            isGenerating = generator.IsRunning,
            progress = generator.Progress,
            hasGeneratedFiles = index is not null,
            generatedAtUtc = index?.Meta?.GeneratedAtUtc,
            generationRunId = index?.Meta?.GenerationRunId,
            tableCount = index?.Tables.Count,
            lastGeneration = index?.Generation,
        });
    }

    /// <summary>Lists the files in the output folder (JSON outputs and any Markdown documentation).</summary>
    [HttpGet("files")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Files() => Ok(new { outputDirectory = store.DirectoryPath, files = store.ListFiles() });

    /// <summary>Read-only view of the effective configuration (connection, sampling, sanitization, output).</summary>
    /// <remarks>Never returns passwords, keys or the raw connection string. Does not connect to the database.</remarks>
    [HttpGet("configuration")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public IActionResult Configuration()
    {
        var database = databaseOptions.Value;
        var sampling = samplingOptions.Value;
        var sanitization = sanitizationOptions.Value;
        var security = securityOptions.CurrentValue;
        return Ok(new
        {
            connection = ConnectionDescription.Describe(database),
            extraction = new
            {
                database.CommandTimeoutSeconds,
                database.IncludeSchemas,
                database.ExcludeSchemas,
                database.ExactRowCounts,
                documentationOptions.Value.IncludeModuleDefinitions,
                documentationOptions.Value.RemoveStaleFiles,
                documentationOptions.Value.SchemaOnly,
            },
            sampling = new { sampling.MaxRowsPerTable, sampling.MaxStringLength, sampling.FullProfileMaxRows },
            sanitization = new
            {
                sanitization.Enabled,
                sanitization.ScrubFreeText,
                maskingKeyConfigured = !string.IsNullOrEmpty(sanitization.MaskingKey),
                excludeColumns = sanitization.ExcludeColumns.Count,
                maskColumns = sanitization.MaskColumns.Count,
                allowColumns = sanitization.AllowColumns.Count,
            },
            security = new { security.UserName, passwordConfigured = !string.IsNullOrEmpty(security.Password), security.SessionHours },
            outputDirectory = store.DirectoryPath,
        });
    }

    /// <summary>Returns one generated file (JSON or Markdown) by its path from GET /files.</summary>
    /// <remarks>Sample-data files (*.data.json) require role MetaXtract.DataReader.</remarks>
    [HttpGet("files/content")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FileContent([FromQuery] string path)
    {
        var fullPath = store.GetListedFilePath(path);
        var contentType = fullPath is null ? null : ContentTypeOf(fullPath);
        if (fullPath is null || contentType is null)
            return Problem($"File '{path}' was not found in the output folder.", statusCode: StatusCodes.Status404NotFound, title: "Document not found");

        if (IsSampleData(fullPath) && !await CanReadDataAsync())
            return DataReaderRequired();

        return this.SharedFile(fullPath, contentType, Path.GetFileName(fullPath));
    }

    /// <summary>Downloads all generated files as one zip.</summary>
    /// <remarks>
    /// Sample-data files are only included for role MetaXtract.DataReader; the number left out is in the
    /// X-MetaXtract-Skipped response header.
    /// </remarks>
    [HttpGet("files/archive")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [Produces("application/zip")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> FileArchive(CancellationToken ct)
    {
        var files = store.ListFiles();
        if (files.Count == 0)
            return NotGenerated();

        var includeData = await CanReadDataAsync();
        return await this.ZipAsync(files.Select(f => (f.Path, store.GetListedFilePath(f.Path))), path => includeData || !IsSampleData(path),
            Storage.FileArchive.NameFor(store.DatabaseFolder, store.DirectoryPath), ct);
    }

    /// <summary>Deletes all snapshot files (data\{database}\extracted). The AI catalog is not touched.</summary>
    /// <remarks>
    /// Requires role MetaXtract.Generator and <paramref name="confirm"/> = the database folder name. Refused (409)
    /// while a snapshot is being generated. Hidden and temp files stay; the folder itself is kept.
    /// </remarks>
    [HttpDelete("files")]
    [Authorize(Policy = AuthPolicies.Generate)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeleteAllFiles([FromQuery] string? confirm, CancellationToken ct)
    {
        if (!FileResults.ConfirmsDatabase(confirm, store.DatabaseFolder))
            return this.ConfirmationRequired(store.DatabaseFolder);
        try
        {
            var result = await generator.DeleteAllFilesAsync(ct);
            logger.LogWarning("{User} deleted all snapshot files: {Deleted} deleted, {Failed} failed", User.Identity?.Name, result.Deleted, result.Failed.Count);
            return this.Deleted(result);
        }
        catch (GenerationInProgressException)
        {
            return Problem("A snapshot is being generated. Wait until it finishes, then delete. Nothing was deleted.",
                statusCode: StatusCodes.Status409Conflict, title: "Generation in progress");
        }
    }

    private static bool IsSampleData(string path) => path.EndsWith(".data.json", StringComparison.OrdinalIgnoreCase);

    private static string? ContentTypeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => "application/json; charset=utf-8",
        ".md" => "text/markdown; charset=utf-8",
        _ => null,
    };

    private async Task<bool> CanReadDataAsync() => (await authorization.AuthorizeAsync(User, AuthPolicies.ReadData)).Succeeded;

    private ObjectResult DataReaderRequired() => Problem(
        "Your account is not allowed to view sample data.",
        statusCode: StatusCodes.Status403Forbidden, title: "Data reader role required");

    /// <summary>Reads the database (read-only) and regenerates all JSON files.</summary>
    /// <remarks>Existing files are preserved when the catalog cannot be read. Requires role MetaXtract.Generator.</remarks>
    [HttpPost("generate")]
    [Authorize(Policy = AuthPolicies.Generate)]
    [ProducesResponseType<GenerationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Generate(
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] GenerateRequest? request)
    {
        try
        {
            // Not bound to the request: a client disconnect should not abandon a half-finished run.
            var result = await generator.GenerateAsync(request?.Tables,
                new GenerationRunOptions(request?.SchemaOnly, request?.Sanitize), lifetime.ApplicationStopping);
            return Ok(result);
        }
        catch (TableSelectionException ex)
        {
            return Problem(string.Join("; ", ex.Problems) + ". Nothing was generated.", statusCode: StatusCodes.Status400BadRequest, title: "Unknown tables");
        }
        catch (GenerationInProgressException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status409Conflict, title: "Generation in progress");
        }
        catch (DatabaseExtractionException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable, title: "Database extraction failed");
        }
    }

    /// <summary>Tables that can be documented, with row counts, read live from the database catalog.</summary>
    /// <remarks>
    /// Connects to the database (catalog only, read-only); requires role MetaXtract.Generator. Respects
    /// Database:IncludeSchemas / ExcludeSchemas. "documented" marks tables that have files from an earlier run.
    /// </remarks>
    [HttpGet("tables/available")]
    [Authorize(Policy = AuthPolicies.Generate)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> AvailableTables(CancellationToken ct)
    {
        try
        {
            var tables = await generator.ListAvailableTablesAsync(ct);
            var index = await store.ReadIndexAsync(ct);
            var documented = (index?.Tables ?? []).Select(t => t.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Ok(new
            {
                count = tables.Count,
                totalRows = tables.Sum(t => t.RowCount),
                tables = tables.Select(t => new { t.Schema, t.Name, t.FullName, t.RowCount, t.RowCountKnown, t.ColumnCount, documented = documented.Contains(t.FullName) }),
            });
        }
        catch (DatabaseExtractionException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable, title: "Database extraction failed");
        }
    }

    /// <summary>Returns database.json: overview, schemas, tables, relationships and summary statistics.</summary>
    [HttpGet("overview")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public IActionResult Overview() => ServeFile(DocumentStore.DatabaseFileName);

    /// <summary>Lists documented tables (from database.json).</summary>
    [HttpGet("tables")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Tables([FromQuery] string? schema, CancellationToken ct)
    {
        var index = await store.ReadIndexAsync(ct);
        if (index is null)
            return NotGenerated();

        var tables = index.Tables
            .Where(t => schema is null || string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return Ok(new
        {
            generatedAtUtc = index.Meta?.GeneratedAtUtc,
            generationRunId = index.Meta?.GenerationRunId,
            count = tables.Count,
            tables,
        });
    }

    /// <summary>Returns {schema}.{table}.json: columns, keys, indexes, constraints, triggers and dependencies.</summary>
    [HttpGet("tables/{schema}/{table}")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> Table(string schema, string table, CancellationToken ct) =>
        ServeTableFile(schema, table, e => e.Files.Schema, ct);

    /// <summary>Returns {schema}.{table}.data.json: sanitized sample rows and profile statistics.</summary>
    /// <remarks>Requires role MetaXtract.DataReader.</remarks>
    [HttpGet("tables/{schema}/{table}/data")]
    [Authorize(Policy = AuthPolicies.ReadData)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<IActionResult> TableData(string schema, string table, CancellationToken ct) =>
        ServeTableFile(schema, table, e => e.Files.Data, ct);

    private async Task<IActionResult> ServeTableFile(string schema, string table, Func<TableEntry, string> selectFile, CancellationToken ct)
    {
        var index = await store.ReadIndexAsync(ct);
        if (index is null)
            return NotGenerated();

        // File names come from database.json, never from the URL, so path traversal is impossible.
        var entry = index.Find(schema, table);
        if (entry is null)
            return Problem($"Table '{schema}.{table}' is not documented.", statusCode: StatusCodes.Status404NotFound, title: "Table not found");

        return ServeFile(selectFile(entry));
    }

    private IActionResult ServeFile(string fileName)
    {
        var path = store.GetExistingPath(fileName);
        if (path is null)
        {
            logger.LogDebug("Requested document {File} does not exist", fileName);
            return fileName == DocumentStore.DatabaseFileName
                ? NotGenerated()
                : Problem($"File '{fileName}' has not been generated.", statusCode: StatusCodes.Status404NotFound, title: "Document not found");
        }
        return this.SharedFile(path, "application/json; charset=utf-8");
    }

    private ObjectResult NotGenerated() => Problem(
        "Documentation has not been generated yet. Call POST /api/database/generate first.",
        statusCode: StatusCodes.Status404NotFound, title: "Not generated");
}

/// <summary>
/// Body of POST /api/database/generate. No body or an empty list means all tables. SchemaOnly and Sanitize
/// override Documentation:SchemaOnly and Sanitization:Enabled for this run only; null keeps the configured value.
/// </summary>
public sealed record GenerateRequest(IReadOnlyList<string>? Tables, bool? SchemaOnly = null, bool? Sanitize = null);
