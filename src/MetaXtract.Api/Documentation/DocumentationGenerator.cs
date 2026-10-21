using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Sanitization;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Documentation;

public sealed class GenerationInProgressException() : Exception("A documentation generation run is already in progress.");

public sealed class DatabaseExtractionException(string message, Exception inner) : Exception(message, inner);

/// <summary>Some requested table names do not match exactly one available table; nothing was written.</summary>
public sealed class TableSelectionException(IReadOnlyList<string> problems)
    : Exception("Table selection: " + string.Join("; ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>A table that can be documented (its schema passes Database:IncludeSchemas / ExcludeSchemas).</summary>
/// <remarks>RowCount comes from the catalog (no COUNT(*)); it is 0 with RowCountKnown false for never-analyzed PostgreSQL tables.</remarks>
public sealed record AvailableTable(string Schema, string Name, string FullName, long RowCount, int ColumnCount, bool RowCountKnown = true);

public sealed record GenerationResult(
    string RunId,
    string Status,
    DateTime StartedAtUtc,
    DateTime CompletedAtUtc,
    long DurationMs,
    string OutputDirectory,
    int TableCount,
    int SchemaFilesWritten,
    int DataFilesWritten,
    int DataFilesFailed,
    IReadOnlyList<GenerationError> Errors,
    IReadOnlyList<string> Warnings,
    // The tables this run wrote, or null when it covered all tables.
    IReadOnlyList<string>? SelectedTables = null,
    // True when the run wrote structure files only (no table data read).
    bool SchemaOnly = false,
    // False when sample values were written unmasked.
    bool Sanitized = true);

/// <summary>Per-run overrides of Documentation:SchemaOnly and Sanitization:Enabled; null keeps the configured value.</summary>
public sealed record GenerationRunOptions(bool? SchemaOnly = null, bool? Sanitize = null);

/// <summary>Progress of a running generation: files planned for this run and files handled so far.</summary>
public sealed record GenerationProgress(int FilesPlanned, int FilesDone, DateTime StartedAtUtc);

/// <summary>
/// Orchestrates one generation run: read the catalog, then write per-table schema and data files,
/// then database.json. If the catalog cannot be read nothing is written, so existing files survive.
/// </summary>
/// <remarks>
/// Each file is replaced atomically and database.json (the index the read endpoints use) is written last;
/// stale files are only deleted after a fully successful run. A run that is cancelled or stopped midway
/// (application shutdown) therefore deletes nothing and keeps the previous database.json, but the tables
/// it reached already have their new files, so the folder can briefly mix two runs until the next
/// generation (each file's meta.generationRunId tells them apart). Writing to a staging folder and swapping
/// it in would avoid that, but a partial (selected tables) run builds on the previous files, so it is not done.
/// </remarks>
public sealed class DocumentationGenerator(
    IDatabaseProviderFactory providerFactory,
    DocumentStore store,
    SensitiveColumnClassifier classifier,
    ValueSanitizer sanitizer,
    IOptions<DatabaseOptions> databaseOptions,
    IOptions<SamplingOptions> samplingOptions,
    IOptions<DocumentationOptions> documentationOptions,
    IOptions<SanitizationOptions> sanitizationOptions,
    ILogger<DocumentationGenerator> logger)
{
    private static readonly GeneratorInfo Generator = new("MetaXtract",
        typeof(DocumentationGenerator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SamplingOptions _sampling = samplingOptions.Value;

    private GenerationProgress? _progress;

    public bool IsRunning => _gate.CurrentCount == 0;

    /// <summary>Files planned and handled so far by the running generation; null while reading the catalog or when idle.</summary>
    public GenerationProgress? Progress => Volatile.Read(ref _progress);

    private void ReportProgress(GenerationProgress? progress) => Volatile.Write(ref _progress, progress);

    /// <summary>Generates files for all tables, or only for <paramref name="selectedTables"/> when given.</summary>
    /// <remarks>
    /// A selection writes only those tables' files and keeps the other documented tables from earlier runs;
    /// unknown or ambiguous names are rejected before anything is written. <paramref name="runOptions"/> overrides
    /// the configured schema-only and sanitization settings for this run only.
    /// </remarks>
    public async Task<GenerationResult> GenerateAsync(IReadOnlyCollection<string>? selectedTables, GenerationRunOptions? runOptions, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
            throw new GenerationInProgressException();
        try
        {
            var schemaOnly = runOptions?.SchemaOnly ?? documentationOptions.Value.SchemaOnly;
            var sanitize = runOptions?.Sanitize ?? sanitizationOptions.Value.Enabled;
            return await RunAsync(selectedTables is { Count: > 0 } ? selectedTables : null, schemaOnly, sanitize, ct);
        }
        finally
        {
            ReportProgress(null);
            _gate.Release();
        }
    }

    public Task<GenerationResult> GenerateAsync(IReadOnlyCollection<string>? selectedTables, CancellationToken ct) =>
        GenerateAsync(selectedTables, null, ct);

    public Task<GenerationResult> GenerateAsync(CancellationToken ct) => GenerateAsync(null, null, ct);

    /// <summary>Deletes all snapshot files. Takes the generation lock, so it never runs while a snapshot is written.</summary>
    /// <exception cref="GenerationInProgressException">A generation run is in progress.</exception>
    public async Task<DeleteFilesResult> DeleteAllFilesAsync(CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
            throw new GenerationInProgressException();
        try
        {
            return store.DeleteAllFiles();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Tables that can be documented, read from the database catalog (read-only; nothing is written). Row counts
    /// are catalog counts or estimates: no COUNT(*) runs here, even with Database:ExactRowCounts.
    /// </summary>
    public async Task<IReadOnlyList<AvailableTable>> ListAvailableTablesAsync(CancellationToken ct)
    {
        var snapshot = await ReadCatalogAsync(providerFactory.Create(), countRows: false, "table list", ct);
        return snapshot.Tables.Where(t => IncludeSchema(t.Schema))
            .Select(t => new AvailableTable(t.Schema, t.Name, t.FullName, t.RowCount, t.Columns.Count, t.RowCountKnown))
            .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Matches requested names ("schema.table", or "table" when only one schema has it; case-insensitive) to
    /// available tables. Throws <see cref="TableSelectionException"/> listing every name that does not match.
    /// </summary>
    public static List<TableInfo> ResolveSelection(IEnumerable<TableInfo> available, IEnumerable<string> requested)
    {
        var tables = available.ToList();
        var result = new List<TableInfo>();
        var problems = new List<string>();
        foreach (var raw in requested.Select(r => r.Trim().Trim('[', ']', '"')).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var name = raw.Replace("].[", ".").Replace("\".\"", ".");
            var exact = tables.Where(t => string.Equals(t.FullName, name, StringComparison.OrdinalIgnoreCase)).ToList();
            var matches = exact.Count > 0 ? exact
                : tables.Where(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 1)
            {
                if (!result.Contains(matches[0]))
                    result.Add(matches[0]);
            }
            else if (matches.Count == 0)
                problems.Add($"'{raw}' was not found");
            else
                problems.Add($"'{raw}' is ambiguous ({string.Join(", ", matches.Select(m => m.FullName))}); use schema.table");
        }
        if (problems.Count > 0)
            throw new TableSelectionException(problems);
        return result;
    }

    private async Task<CatalogSnapshot> ReadCatalogAsync(IDatabaseProvider provider, bool countRows, string purpose, CancellationToken ct)
    {
        try
        {
            return await provider.ReadCatalogAsync(countRows, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Catalog extraction failed ({Purpose}); existing files were left untouched", purpose);
            throw new DatabaseExtractionException(
                $"Could not read the database catalog ({ex.GetType().Name}: {ex.Message}). Existing JSON files were preserved.", ex);
        }
    }

    private async Task<GenerationResult> RunAsync(IReadOnlyCollection<string>? selection, bool schemaOnly, bool sanitize, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var runId = $"{started:yyyyMMddTHHmmssZ}-{Guid.NewGuid().ToString("N")[..8]}";
        var provider = providerFactory.Create();
        // A schema-only run still writes free text (descriptions, trigger and constraint code): always scrub it.
        sanitize |= schemaOnly;
        logger.LogInformation("Generation {RunId} started using {Provider} (schema only: {SchemaOnly}, sanitized: {Sanitized})",
            runId, provider.ProviderType, schemaOnly, sanitize);
        if (!sanitize)
            logger.LogWarning("Generation {RunId} runs without sanitization: sample values are written unmasked", runId);

        // Schema-only: no COUNT(*), and the catalog row counts are left out of the output too.
        var snapshot = await ReadCatalogAsync(provider, countRows: !schemaOnly, $"run {runId}", ct);
        if (schemaOnly)
        {
            foreach (var t in snapshot.Tables)
            {
                t.RowCount = 0;
                t.RowCountSource = TableInfo.OmittedRowCountSource;
            }
        }

        var previousIndex = await store.ReadIndexAsync(ct);
        var availableTables = snapshot.Tables.Where(t => IncludeSchema(t.Schema)).ToList();
        var tables = selection is null ? availableTables : ResolveSelection(availableTables, selection);
        var selectedNames = selection is null ? null : tables.Select(t => t.FullName).ToList();
        var tablesByName = snapshot.Tables.ToDictionary(t => t.FullName, StringComparer.OrdinalIgnoreCase);
        var incoming = snapshot.Tables.SelectMany(t => t.ForeignKeys)
            .ToLookup(fk => $"{fk.ReferencedSchema}.{fk.ReferencedTable}", StringComparer.OrdinalIgnoreCase);
        var source = new SourceInfo(snapshot.Database.Provider, snapshot.Database.Server, snapshot.Database.Name, snapshot.Database.ProductVersion);
        DocumentMeta Meta(string type, Dictionary<string, string> related) => new()
        {
            DocumentType = type,
            GeneratedAtUtc = started,
            GenerationRunId = runId,
            Generator = Generator,
            Source = source,
            RelatedFiles = related,
        };

        // Descriptions and SQL expressions are free text from the database: scrub them like sample values.
        Func<string, string> scrub = sanitize ? text => sanitizer.Scrub(text, out _) : text => text;

        var errors = new List<GenerationError>();
        var warnings = new List<string>(snapshot.Warnings);
        var tableEntries = new List<TableEntry>();
        var sensitiveTotal = 0;
        int schemaWritten = 0, dataWritten = 0, dataFailed = 0;

        // Two files per table (one when schema-only) plus database.json; a file counts as done once written or failed.
        var filesPlanned = tables.Count * (schemaOnly ? 1 : 2) + 1;
        var filesDone = 0;
        ReportProgress(new GenerationProgress(filesPlanned, 0, started));

        foreach (var table in tables)
        {
            ct.ThrowIfCancellationRequested();
            var schemaFile = DocumentStore.SchemaFileName(table.Schema, table.Name);
            var dataFile = DocumentStore.DataFileName(table.Schema, table.Name);
            var related = new Dictionary<string, string>
            {
                ["database"] = DocumentStore.DatabaseFileName,
                ["schema"] = schemaFile,
                ["data"] = dataFile,
            };
            var sensitivity = table.Columns.ToDictionary(c => c.Name, c => classifier.Classify(table, c), StringComparer.OrdinalIgnoreCase);
            sensitiveTotal += sensitivity.Values.Count(s => s.IsSensitive);

            var schemaOk = false;
            try
            {
                var doc = DocumentBuilder.BuildTable(Meta(DocumentTypes.Table, related), snapshot, table, tablesByName,
                    incoming[table.FullName].ToList(), sensitivity, scrub, sanitize);
                await store.WriteAsync(schemaFile, doc, ct);
                schemaWritten++;
                schemaOk = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Writing schema file for {Table} failed", table.FullName);
                errors.Add(new GenerationError(table.FullName, "schema", ex.Message, store.Exists(schemaFile)));
            }
            ReportProgress(new GenerationProgress(filesPlanned, ++filesDone, started));

            string dataStatus;
            bool? dataSanitized;
            if (schemaOnly && schemaOk)
            {
                // A data file from an earlier run would no longer match this table's new schema file.
                store.Delete(dataFile);
                dataStatus = "notExtracted";
                dataSanitized = null;
            }
            else if (schemaOnly)
            {
                // The previous schema file is kept, so its data file (if any) still belongs to it.
                var retained = store.Exists(dataFile);
                dataStatus = retained ? "retainedPrevious" : "notExtracted";
                dataSanitized = retained ? PreviousSanitized(previousIndex, table.FullName, dataFile) : null;
            }
            else
            {
                try
                {
                    var dataDoc = await BuildDataDocumentAsync(provider, Meta(DocumentTypes.TableData, related), table, sensitivity, sanitize, warnings, ct);
                    await store.WriteAsync(dataFile, dataDoc, ct);
                    dataWritten++;
                    dataStatus = "generated";
                    dataSanitized = sanitize;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    dataFailed++;
                    var retained = store.Exists(dataFile);
                    dataStatus = retained ? "retainedPrevious" : "failed";
                    dataSanitized = retained ? PreviousSanitized(previousIndex, table.FullName, dataFile) : null;
                    logger.LogError(ex, "Sampling {Table} failed; previous data file retained: {Retained}", table.FullName, retained);
                    errors.Add(new GenerationError(table.FullName, "data", ex.Message, retained));
                }
                ReportProgress(new GenerationProgress(filesPlanned, ++filesDone, started));
            }

            tableEntries.Add(new TableEntry
            {
                Schema = table.Schema,
                Name = table.Name,
                FullName = table.FullName,
                MermaidEntity = DocumentBuilder.MermaidEntity(table.Schema, table.Name),
                Description = scrub.Scrub(table.Description),
                RowCount = table.ReportedRowCount,
                RowCountSource = table.RowCountSource,
                ColumnCount = table.Columns.Count,
                PrimaryKey = table.PrimaryKey?.Columns ?? [],
                References = table.ForeignKeys.Select(f => $"{f.ReferencedSchema}.{f.ReferencedTable}").Distinct().Order().ToList(),
                ReferencedBy = incoming[table.FullName].Select(f => $"{f.Schema}.{f.Table}").Distinct().Order().ToList(),
                IndexCount = table.Indexes.Count,
                CheckConstraintCount = table.CheckConstraints.Count,
                TriggerCount = table.Triggers.Count,
                DependentObjectCount = table.DependentObjects.Count,
                SensitiveColumnCount = sensitivity.Values.Count(s => s.IsSensitive),
                TemporalType = table.TemporalType,
                Files = new TableFiles(schemaFile, dataFile),
                DataFileStatus = dataStatus,
                Sanitized = dataSanitized,
            });
        }

        // A partial run keeps the other tables documented by earlier runs: their files are left as they were and
        // they stay listed in database.json while they still exist and their schema file is present.
        var documentedTables = tables;
        if (selectedNames is not null && previousIndex is not null)
        {
            var written = tableEntries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var available = availableTables.Select(t => t.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var kept = previousIndex.Tables
                .Where(e => !written.Contains(e.FullName) && available.Contains(e.FullName) && store.Exists(e.Files.Schema))
                .ToList();
            // Entries from before the per-table flag existed: read it from the kept data file.
            foreach (var e in kept.Where(e => e.Sanitized is null && store.Exists(e.Files.Data)))
                e.Sanitized = DataFileSanitized(e.Files.Data);
            tableEntries.AddRange(kept);
            sensitiveTotal += kept.Sum(e => e.SensitiveColumnCount);
            var documented = tableEntries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            documentedTables = availableTables.Where(t => documented.Contains(t.FullName)).ToList();
            var order = documentedTables.Select((t, i) => (t.FullName, i)).ToDictionary(x => x.FullName, x => x.i, StringComparer.OrdinalIgnoreCase);
            tableEntries = tableEntries.OrderBy(e => order[e.FullName]).ToList();
        }

        var completed = DateTime.UtcNow;
        var status = errors.Count == 0 ? "Succeeded" : "CompletedWithErrors";
        var databaseDoc = BuildDatabaseDocument(Meta(DocumentTypes.Database, new() { ["tableSchema"] = "{schema}.{table}.json", ["tableData"] = "{schema}.{table}.data.json" }),
            // Summary row figures only when every listed table has a row count: kept tables may come from a schema-only run.
            snapshot, documentedTables, tableEntries, sensitiveTotal, scrub, hasRowCounts: tableEntries.All(e => e.RowCount is not null), new GenerationInfo
            {
                StartedAtUtc = started,
                CompletedAtUtc = completed,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Status = status,
                Settings = new Dictionary<string, object?>
                {
                    ["provider"] = provider.ProviderType.ToString(),
                    ["maxRowsPerTable"] = _sampling.MaxRowsPerTable,
                    ["maxStringLength"] = _sampling.MaxStringLength,
                    ["fullProfileMaxRows"] = _sampling.FullProfileMaxRows,
                    ["includeSchemas"] = databaseOptions.Value.IncludeSchemas,
                    ["excludeSchemas"] = databaseOptions.Value.ExcludeSchemas,
                    ["exactRowCounts"] = databaseOptions.Value.ExactRowCounts,
                    // Structure only: no data files, statistics or row counts.
                    ["schemaOnly"] = schemaOnly,
                    // False: sample values (and free text) are written unmasked; sensitive columns are still flagged.
                    ["sanitized"] = sanitize,
                    ["maskTokensStableAcrossRuns"] = sanitizer.StableTokens,
                    ["freeTextScrubbing"] = sanitize && sanitizer.ScrubEnabled,
                    // null = all tables; otherwise the tables this run wrote (others kept from earlier runs).
                    ["tableSelection"] = selectedNames,
                },
                TableCount = tables.Count,
                SchemaFilesWritten = schemaWritten,
                DataFilesWritten = dataWritten,
                DataFilesFailed = dataFailed,
                Warnings = warnings,
                Errors = errors,
            });
        await store.WriteAsync(DocumentStore.DatabaseFileName, databaseDoc, ct);
        ReportProgress(new GenerationProgress(filesPlanned, ++filesDone, started));

        // Only a full run decides what is stale; a partial run never deletes files.
        if (selectedNames is null && errors.Count == 0 && documentationOptions.Value.RemoveStaleFiles && previousIndex is not null)
        {
            var current = tableEntries.SelectMany(t => new[] { t.Files.Schema, t.Files.Data }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var stale in previousIndex.Tables.SelectMany(t => new[] { t.Files.Schema, t.Files.Data }).Where(f => !current.Contains(f)))
                store.Delete(stale);
        }

        logger.LogInformation("Generation {RunId} finished: {Status}, {Tables} tables, {Errors} errors in {Ms} ms",
            runId, status, tables.Count, errors.Count, stopwatch.ElapsedMilliseconds);

        return new GenerationResult(runId, status, started, completed, stopwatch.ElapsedMilliseconds, store.DirectoryPath,
            tables.Count, schemaWritten, dataWritten, dataFailed, errors, warnings, selectedNames, schemaOnly, sanitize);
    }

    /// <summary>Whether a data file kept from an earlier run is sanitized: from the previous index, else from the file itself.</summary>
    private bool? PreviousSanitized(DatabaseIndex? previousIndex, string fullName, string dataFile) =>
        previousIndex?.Tables.FirstOrDefault(e => string.Equals(e.FullName, fullName, StringComparison.OrdinalIgnoreCase))?.Sanitized
        ?? DataFileSanitized(dataFile);

    /// <summary>
    /// sanitization.enabled of a data file; files written before the switch existed have no such property and are
    /// sanitized. Null when the file is missing or unreadable.
    /// </summary>
    private bool? DataFileSanitized(string dataFile)
    {
        var path = store.GetExistingPath(dataFile);
        if (path is null)
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            return !doc.RootElement.TryGetProperty("sanitization", out var s) || !s.TryGetProperty("enabled", out var enabled)
                || enabled.ValueKind != JsonValueKind.False;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read {File} to tell whether it is sanitized", dataFile);
            return null;
        }
    }

    private bool IncludeSchema(string schema)
    {
        var o = databaseOptions.Value;
        if (o.IncludeSchemas.Count > 0 && !o.IncludeSchemas.Contains(schema, StringComparer.OrdinalIgnoreCase))
            return false;
        return !o.ExcludeSchemas.Contains(schema, StringComparer.OrdinalIgnoreCase);
    }

    // ---------------- data file ----------------

    private async Task<TableDataDocument> BuildDataDocumentAsync(IDatabaseProvider provider, DocumentMeta meta, TableInfo table,
        IReadOnlyDictionary<string, ColumnSensitivity> sensitivity, bool sanitize, List<string> warnings, CancellationToken ct)
    {
        // Without sanitization, masked columns are written as read; excluded columns are still never read.
        ColumnAction ValueAction(ColumnInfo c) => !sanitize && sensitivity[c.Name].Action == ColumnAction.Mask ? ColumnAction.Include : sensitivity[c.Name].Action;

        var included = table.Columns.Where(c => sensitivity[c.Name].Action != ColumnAction.Exclude).ToList();
        var (plan, planDescription) = SamplingPlanner.Create(table, sensitivity, _sampling);
        var sample = await provider.ReadSampleAsync(table, plan, included, ct);

        Dictionary<string, ColumnAggregate>? aggregates = null;
        string? skippedReason = null;
        if (table.RowCount > _sampling.FullProfileMaxRows)
        {
            skippedReason = $"Table has {table.RowCount:N0} rows, above Sampling:FullProfileMaxRows ({_sampling.FullProfileMaxRows:N0}); statistics are sample-based only.";
        }
        else
        {
            try
            {
                aggregates = await provider.ReadProfileAsync(table,
                    included.Select(c => new ColumnRequest(c, ValueAction(c) == ColumnAction.Include)).ToList(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Full-table profile for {Table} failed", table.FullName);
                skippedReason = $"Full-table profiling failed: {ex.Message}";
                warnings.Add($"{table.FullName}: full-table profile failed ({ex.Message})");
            }
        }

        // Sanitize every value before it is placed in the document.
        var maxLen = Math.Max(16, _sampling.MaxStringLength);
        var truncated = new int[included.Count];
        var redactions = new int[included.Count];
        var rows = new List<Dictionary<string, object?>>(sample.Rows.Count);
        var columnValues = included.Select(_ => new List<object?>(sample.Rows.Count)).ToArray();

        foreach (var raw in sample.Rows)
        {
            var row = new Dictionary<string, object?>(included.Count);
            for (var i = 0; i < included.Count; i++)
            {
                var value = SanitizeValue(included[i], sensitivity[included[i].Name].Category, ValueAction(included[i]), sanitize, raw[i], maxLen,
                    ref truncated[i], ref redactions[i]);
                row[included[i].Name] = value;
                columnValues[i].Add(value);
            }
            rows.Add(row);
        }

        var sanitizationColumns = table.Columns.Select(c =>
        {
            var s = sensitivity[c.Name];
            var idx = included.IndexOf(c);
            var action = s.Action switch
            {
                ColumnAction.Exclude => "excluded",
                ColumnAction.Mask => sanitize ? "masked" : "notMasked",
                _ when c.Category == TypeCategory.Binary => "summarized",
                _ => "included"
            };
            return new ColumnSanitization
            {
                Column = c.Name,
                Action = action,
                Category = s.Category.ToString(),
                Source = s.Source,
                Reason = s.Reason ?? (action == "summarized" ? "Binary content replaced by its size" : null),
                ValuesTruncated = idx >= 0 ? truncated[idx] : 0,
                Redactions = idx >= 0 ? redactions[idx] : 0,
            };
        }).ToList();

        var profiles = included.Select((c, i) => new ColumnProfile
        {
            Column = c.Name,
            TypeCategory = c.Category.ToString(),
            FullTable = aggregates?.GetValueOrDefault(c.Name) is { } a ? ToFullProfile(a, table.RowCount, ValueAction(c)) : null,
            Sample = ToSampleProfile(c, ValueAction(c), columnValues[i]),
        }).ToList();

        object? dateRange = null;
        if (plan.DateColumn is { } dc && included.FindIndex(c => c.Name == dc) is var di and >= 0)
        {
            var values = columnValues[di].OfType<string>().Order(StringComparer.Ordinal).ToList();
            if (values.Count > 0)
                dateRange = new { column = dc, oldest = values[0], newest = values[^1] };
        }

        return new TableDataDocument
        {
            Meta = meta,
            Table = new TableRef(table.Schema, table.Name, table.FullName, table.RowCount, table.RowCountSource),
            Sampling = new SamplingSection
            {
                MaxRows = plan.MaxRows,
                RowsReturned = rows.Count,
                TableRowCount = table.RowCount,
                CoveragePercent = table.RowCount > 0 ? Math.Round(100.0 * rows.Count / table.RowCount, 2) : null,
                IsCompleteTable = plan.Strategy != SamplingStrategy.EvenlySpacedByKey && (rows.Count < plan.MaxRows || rows.Count >= table.RowCount),
                Strategy = plan.Strategy.ToString(),
                Description = planDescription,
                OrderBy = plan.OrderBy.Select(o => new OrderEntry(o.Column, o.Descending ? "DESC" : "ASC")).ToList(),
                DateColumn = plan.DateColumn,
                SampleDateRange = dateRange,
                Step = plan.Strategy == SamplingStrategy.EvenlySpacedByKey ? plan.Step : null,
                Deterministic = plan.Deterministic,
            },
            Sanitization = new SanitizationSection
            {
                Enabled = sanitize,
                Guarantee = sanitize ? new SanitizationSection().Guarantee : SanitizationSection.UnsanitizedGuarantee,
                MaskTokensStableAcrossRuns = sanitizer.StableTokens,
                FreeTextScrubbing = sanitize && sanitizer.ScrubEnabled,
                MaxStringLength = maxLen,
                Columns = sanitizationColumns,
            },
            Profile = new ProfileSection
            {
                FullTableStatistics = aggregates is not null,
                FullTableSkippedReason = skippedReason,
                Columns = profiles,
            },
            Rows = rows,
        };
    }

    private object? SanitizeValue(ColumnInfo column, SensitivityCategory category, ColumnAction action, bool sanitize, object? raw, int maxLen,
        ref int truncated, ref int redactions)
    {
        if (raw is null)
            return null;
        if (action == ColumnAction.Mask)
            return sanitizer.Mask(category, raw);
        if (column.Category == TypeCategory.Binary)
            return $"[BINARY:{raw} bytes]";

        var value = ValueSanitizer.Normalize(raw);
        if (value is not string text || column.Category is TypeCategory.Date or TypeCategory.DateTime or TypeCategory.Time or TypeCategory.Guid or TypeCategory.RowVersion)
            return value;

        // Scrub before truncating so a cut-off value cannot leave a partial email/number behind.
        if (sanitize)
        {
            text = sanitizer.Scrub(text, out var n);
            redactions += n;
        }
        if (text.Length > maxLen)
        {
            text = text[..maxLen] + "…[truncated]";
            truncated++;
        }
        return text;
    }

    private static FullTableProfile ToFullProfile(ColumnAggregate a, long rowCount, ColumnAction action)
    {
        var nonNull = Math.Max(0, rowCount - a.NullCount);
        var allowValues = action == ColumnAction.Include;
        return new FullTableProfile
        {
            NullCount = a.NullCount,
            NullPercent = rowCount > 0 ? Math.Round(100.0 * a.NullCount / rowCount, 2) : 0,
            DistinctCount = a.DistinctCount,
            DistinctPercent = a.DistinctCount is { } d && nonNull > 0 ? Math.Round(100.0 * d / nonNull, 2) : null,
            IsUnique = a.DistinctCount is { } u && nonNull > 0 ? u == nonNull : null,
            Min = allowValues ? ValueSanitizer.Normalize(a.Min) : null,
            Max = allowValues ? ValueSanitizer.Normalize(a.Max) : null,
            MinLength = allowValues ? a.MinLength : null,
            MaxLength = allowValues ? a.MaxLength : null,
            AvgLength = allowValues ? a.AvgLength : null,
        };
    }

    private SampleProfile ToSampleProfile(ColumnInfo column, ColumnAction action, List<object?> values)
    {
        var nonNull = values.Where(v => v is not null).ToList();
        var keys = nonNull.Select(v => JsonSerializer.Serialize(v, JsonDefaults.Options)).ToList();
        var distinct = keys.Distinct().Count();
        var strings = column.Category == TypeCategory.String && action == ColumnAction.Include ? nonNull.OfType<string>().ToList() : [];

        List<ValueCount>? top = null;
        if (action == ColumnAction.Include
            && column.Category is TypeCategory.String or TypeCategory.Integer or TypeCategory.Boolean or TypeCategory.Decimal
            && distinct > 0 && distinct <= _sampling.TopValuesMaxDistinct && distinct < nonNull.Count)
        {
            top = nonNull.GroupBy(v => JsonSerializer.Serialize(v, JsonDefaults.Options))
                .Select(g => new ValueCount(g.First(), g.Count()))
                .OrderByDescending(v => v.Count).ThenBy(v => Convert.ToString(v.Value))
                .ToList();
        }

        return new SampleProfile
        {
            NonNullCount = nonNull.Count,
            NullCount = values.Count - nonNull.Count,
            DistinctCount = distinct,
            MinLength = strings.Count > 0 ? strings.Min(x => x.Length) : null,
            MaxLength = strings.Count > 0 ? strings.Max(x => x.Length) : null,
            TopValues = top,
        };
    }

    // ---------------- database.json ----------------

    private static DatabaseDocument BuildDatabaseDocument(DocumentMeta meta, CatalogSnapshot snapshot, List<TableInfo> tables,
        List<TableEntry> entries, int sensitiveTotal, Func<string, string> scrub, bool hasRowCounts, GenerationInfo generation)
    {
        var included = tables.Select(t => t.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byName = snapshot.Tables.ToDictionary(t => t.FullName, StringComparer.OrdinalIgnoreCase);
        var foreignKeys = snapshot.Tables.SelectMany(t => t.ForeignKeys)
            .Where(fk => included.Contains($"{fk.Schema}.{fk.Table}") || included.Contains($"{fk.ReferencedSchema}.{fk.ReferencedTable}"))
            .ToList();
        var related = foreignKeys.SelectMany(fk => new[] { $"{fk.Schema}.{fk.Table}", $"{fk.ReferencedSchema}.{fk.ReferencedTable}" })
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Invert table dependencies so each module lists the tables it references.
        var moduleTables = tables.SelectMany(t => t.DependentObjects.Select(d => (Module: $"{d.Schema}.{d.Name}", Table: t.FullName)))
            .ToLookup(x => x.Module, x => x.Table, StringComparer.OrdinalIgnoreCase);
        ModuleEntry Module(ModuleInfo m) => new()
        {
            Schema = m.Schema,
            Name = m.Name,
            Type = m.Type,
            Description = scrub.Scrub(m.Description),
            CreateDate = m.CreateDate,
            ModifyDate = m.ModifyDate,
            ReferencedTables = moduleTables[$"{m.Schema}.{m.Name}"].Distinct().Order().ToList(),
        };
        var modules = snapshot.Modules.Where(m => tables.Count == snapshot.Tables.Count || included.Any(t => t.StartsWith(m.Schema + ".", StringComparison.OrdinalIgnoreCase))).ToList();

        var d = snapshot.Database;
        return new DatabaseDocument
        {
            Meta = meta,
            Database = new DatabaseSection
            {
                Name = d.Name,
                Provider = d.Provider,
                Server = d.Server,
                ProductVersion = d.ProductVersion,
                Edition = d.Edition,
                Collation = d.Collation,
                CompatibilityLevel = d.CompatibilityLevel,
                CreateDate = d.CreateDate,
                Description = scrub.Scrub(d.Description),
                ExtendedProperties = scrub.Scrub(d.ExtendedProperties),
            },
            Summary = new DatabaseSummary
            {
                SchemaCount = tables.Select(t => t.Schema).Distinct().Count(),
                TableCount = tables.Count,
                ColumnCount = tables.Sum(t => t.Columns.Count),
                TotalRows = hasRowCounts ? tables.Sum(t => t.RowCount) : null,
                RelationshipCount = foreignKeys.Count,
                IndexCount = tables.Sum(t => t.Indexes.Count),
                UniqueConstraintCount = tables.Sum(t => t.UniqueConstraints.Count),
                CheckConstraintCount = tables.Sum(t => t.CheckConstraints.Count),
                DefaultConstraintCount = tables.Sum(t => t.Columns.Count(c => c.DefaultDefinition is not null)),
                TriggerCount = tables.Sum(t => t.Triggers.Count),
                ViewCount = modules.Count(m => m.Type.Contains("VIEW")),
                ProcedureCount = modules.Count(m => m.Type == "PROCEDURE"),
                FunctionCount = modules.Count(m => m.Type.Contains("FUNCTION")),
                TablesWithDescription = tables.Count(t => t.Description is not null),
                ColumnsWithDescription = tables.Sum(t => t.Columns.Count(c => c.Description is not null)),
                SensitiveColumnCount = sensitiveTotal,
                TablesWithoutPrimaryKey = tables.Where(t => t.PrimaryKey is null).Select(t => t.FullName).ToList(),
                TablesWithoutRelationships = tables.Where(t => !related.Contains(t.FullName)).Select(t => t.FullName).ToList(),
                EmptyTables = hasRowCounts ? tables.Where(t => t.RowCount == 0).Select(t => t.FullName).ToList() : null,
                LargestTables = hasRowCounts ? tables.OrderByDescending(t => t.RowCount).Take(10).Select(t => new TableSize(t.FullName, t.RowCount)).ToList() : null,
                RootTables = entries.Where(e => e.References.All(r => r == e.FullName) && e.ReferencedBy.Any(r => r != e.FullName))
                    .Select(e => e.FullName).ToList(),
            },
            Schemas = snapshot.Schemas
                .Where(s => tables.Any(t => t.Schema == s.Name) || modules.Any(m => m.Schema == s.Name))
                .Select(s => new SchemaEntry
                {
                    Name = s.Name,
                    Owner = s.Owner,
                    Description = scrub.Scrub(s.Description),
                    TableCount = tables.Count(t => t.Schema == s.Name),
                    ViewCount = modules.Count(m => m.Schema == s.Name && m.Type.Contains("VIEW")),
                    RoutineCount = modules.Count(m => m.Schema == s.Name && !m.Type.Contains("VIEW")),
                    Tables = tables.Where(t => t.Schema == s.Name).Select(t => t.Name).ToList(),
                }).ToList(),
            Tables = entries,
            Relationships = foreignKeys.Select(fk => DocumentBuilder.BuildRelationship(fk, byName.GetValueOrDefault($"{fk.Schema}.{fk.Table}"), scrub)).ToList(),
            ProgrammableObjects = new ProgrammableObjects
            {
                Views = modules.Where(m => m.Type.Contains("VIEW")).Select(Module).ToList(),
                Procedures = modules.Where(m => m.Type == "PROCEDURE").Select(Module).ToList(),
                Functions = modules.Where(m => m.Type.Contains("FUNCTION")).Select(Module).ToList(),
            },
            Generation = generation,
            AiGuidance = new AiGuidance(),
        };
    }
}
