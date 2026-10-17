using System.Data.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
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
    IOptionsMonitor<SecurityOptions> securityOptions,
    ILogger<DatabaseController> logger) : ControllerBase
{
    /// <summary>Backend status: configured target, output folder, whether a run is in progress, last run summary.</summary>
    /// <remarks>Does not connect to the database.</remarks>
    [HttpGet("status")]
    [Authorize(Policy = AuthPolicies.ReadMetadata)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var options = databaseOptions.Value;
        var (server, database) = DescribeTarget(options);
        var index = await store.ReadIndexAsync(ct);
        return Ok(new
        {
            status = "online",
            provider = options.Provider.ToString(),
            server,
            database,
            outputDirectory = store.DirectoryPath,
            isGenerating = generator.IsRunning,
            apiKeyConfigured = securityOptions.CurrentValue.ApiKeys.Count > 0,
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

    // Server/database names only; credentials in the connection string are never returned.
    private static (string? Server, string? Database) DescribeTarget(DatabaseOptions options)
    {
        try
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = options.GetConnectionString() };
            string? Get(params string[] keys) => keys.Select(k => builder.TryGetValue(k, out var v) ? Convert.ToString(v) : null)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            return (Get("Server", "Data Source", "Host", "Address"), Get("Database", "Initial Catalog"));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (null, null);
        }
    }

    /// <summary>Reads the database (read-only) and regenerates all JSON files.</summary>
    /// <remarks>Existing files are preserved when the catalog cannot be read. Requires role MetaXtract.Generator.</remarks>
    [HttpPost("generate")]
    [Authorize(Policy = AuthPolicies.Generate)]
    [ProducesResponseType<GenerationResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Generate()
    {
        try
        {
            // Not bound to the request: a client disconnect should not abandon a half-finished run.
            var result = await generator.GenerateAsync(lifetime.ApplicationStopping);
            return Ok(result);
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
        return PhysicalFile(path, "application/json; charset=utf-8");
    }

    private ObjectResult NotGenerated() => Problem(
        "Documentation has not been generated yet. Call POST /api/database/generate first.",
        statusCode: StatusCodes.Status404NotFound, title: "Not generated");
}
