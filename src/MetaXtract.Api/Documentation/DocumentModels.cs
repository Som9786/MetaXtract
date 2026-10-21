namespace MetaXtract.Api.Documentation;

// Shapes of the generated JSON files. Property order here is the order in the files.
// Conventions shared by every file:
//   * "meta" header with schemaVersion, documentType, source and the provenance legend.
//   * Confirmed catalog facts use plain property names; their free text lives in "description"
//     (with "descriptionSource" where relevant).
//   * Deterministic generator output (statistics, heuristics, cardinality) is labelled "derived".
//   * "aiAnnotations" blocks are placeholders for AI-inferred content and are always empty here.

public static class DocumentTypes
{
    public const string SchemaVersion = "1.0";
    public const string Database = "database";
    public const string Table = "table";
    public const string TableData = "tableData";
}

public sealed class DocumentMeta
{
    public string SchemaVersion { get; init; } = DocumentTypes.SchemaVersion;
    public required string DocumentType { get; init; }
    public required DateTime GeneratedAtUtc { get; init; }
    public required string GenerationRunId { get; init; }
    public required GeneratorInfo Generator { get; init; }
    public required SourceInfo Source { get; init; }
    public Dictionary<string, string> Provenance { get; init; } = ProvenanceLegend.Values;
    public Dictionary<string, string> RelatedFiles { get; init; } = [];
}

public sealed record GeneratorInfo(string Name, string Version);
public sealed record SourceInfo(string Provider, string? Server, string Database, string? ProductVersion);

public static class ProvenanceLegend
{
    public static readonly Dictionary<string, string> Values = new()
    {
        ["confirmed"] = "Read directly from the database system catalog: structure, keys, constraints, indexes, triggers, dependencies, row counts and descriptions from extended properties / comments.",
        ["derived"] = "Computed deterministically by the generator from confirmed facts or sampled data: statistics, relationship cardinality, Mermaid lines, sampling choices and sensitivity classification. Fields named 'derived' or documented as heuristics may be imperfect.",
        ["aiInferred"] = "Reserved for AI-generated interpretation (business purpose, modules, column meanings). Always empty in generated files; any AI-added content must be labelled as inferred.",
    };
}

public sealed class AiAnnotations
{
    public string Status { get; init; } = "notGenerated";
    public string Provenance { get; init; } = "aiInferred";
    public string? Summary { get; init; }
    public string? BusinessPurpose { get; init; }
    public string? BusinessModule { get; init; }
    public Dictionary<string, string> ColumnNotes { get; init; } = [];
    public List<string> DataRules { get; init; } = [];
}

// ---------------- database.json ----------------

public sealed class DatabaseDocument
{
    public required DocumentMeta Meta { get; init; }
    public required DatabaseSection Database { get; init; }
    public required DatabaseSummary Summary { get; init; }
    public required List<SchemaEntry> Schemas { get; init; }
    public required List<TableEntry> Tables { get; init; }
    public required List<RelationshipEntry> Relationships { get; init; }
    public required ProgrammableObjects ProgrammableObjects { get; init; }
    public required GenerationInfo Generation { get; init; }
    public required AiGuidance AiGuidance { get; init; }
    public DatabaseAiAnnotations AiAnnotations { get; init; } = new();
}

public sealed class DatabaseSection
{
    public required string Name { get; init; }
    public required string Provider { get; init; }
    public string? Server { get; init; }
    public string? ProductVersion { get; init; }
    public string? Edition { get; init; }
    public string? Collation { get; init; }
    public int? CompatibilityLevel { get; init; }
    public DateTime? CreateDate { get; init; }
    public string? Description { get; init; }
    public Dictionary<string, string?> ExtendedProperties { get; init; } = [];
}

public sealed class DatabaseSummary
{
    public string Provenance { get; init; } = "derived";
    public int SchemaCount { get; init; }
    public int TableCount { get; init; }
    public int ColumnCount { get; init; }
    /// <summary>Null in a schema-only run (no row counts).</summary>
    public long? TotalRows { get; init; }
    public int RelationshipCount { get; init; }
    public int IndexCount { get; init; }
    public int UniqueConstraintCount { get; init; }
    public int CheckConstraintCount { get; init; }
    public int DefaultConstraintCount { get; init; }
    public int TriggerCount { get; init; }
    public int ViewCount { get; init; }
    public int ProcedureCount { get; init; }
    public int FunctionCount { get; init; }
    public int TablesWithDescription { get; init; }
    public int ColumnsWithDescription { get; init; }
    public int SensitiveColumnCount { get; init; }
    public List<string> TablesWithoutPrimaryKey { get; init; } = [];
    public List<string> TablesWithoutRelationships { get; init; } = [];
    /// <summary>Null in a schema-only run (no row counts).</summary>
    public List<string>? EmptyTables { get; init; } = [];
    public List<TableSize>? LargestTables { get; init; } = [];
    public List<string> RootTables { get; init; } = [];
}

public sealed record TableSize(string Table, long RowCount);

public sealed class SchemaEntry
{
    public required string Name { get; init; }
    public string? Owner { get; init; }
    public string? Description { get; init; }
    public int TableCount { get; init; }
    public int ViewCount { get; init; }
    public int RoutineCount { get; init; }
    public List<string> Tables { get; init; } = [];
}

public sealed class TableEntry
{
    public required string Schema { get; init; }
    public required string Name { get; init; }
    public required string FullName { get; init; }
    public required string MermaidEntity { get; init; }
    public string? Description { get; init; }
    /// <summary>Null when not extracted (schema-only run; rowCountSource says so).</summary>
    public long? RowCount { get; init; }
    public string? RowCountSource { get; init; }
    public int ColumnCount { get; init; }
    public List<string> PrimaryKey { get; init; } = [];
    public List<string> References { get; init; } = [];
    public List<string> ReferencedBy { get; init; } = [];
    public int IndexCount { get; init; }
    public int CheckConstraintCount { get; init; }
    public int TriggerCount { get; init; }
    public int DependentObjectCount { get; init; }
    public int SensitiveColumnCount { get; init; }
    public string? TemporalType { get; init; }
    public required TableFiles Files { get; init; }
    /// <summary>generated | retainedPrevious | failed | notExtracted (schema-only run)</summary>
    public required string DataFileStatus { get; init; }
    /// <summary>
    /// Whether this table's data file is sanitized: false = unmasked sample values; null = no data file. Set per
    /// table because a run of selected tables keeps other tables' files from earlier runs with other settings.
    /// </summary>
    public bool? Sanitized { get; set; }
}

public sealed record TableFiles(string Schema, string Data);

public sealed class RelationshipEntry
{
    public required string Name { get; init; }
    public required RelationshipEnd From { get; init; }
    public required RelationshipEnd To { get; init; }
    public string OnDelete { get; init; } = "NO_ACTION";
    public string OnUpdate { get; init; } = "NO_ACTION";
    public bool IsEnabled { get; init; }
    public bool IsTrusted { get; init; }
    public bool IsSelfReference { get; init; }
    public string? Description { get; init; }
    public required RelationshipDerived Derived { get; init; }
}

/// <summary>"From" is the referencing (child) table, "To" the referenced (parent) table.</summary>
public sealed record RelationshipEnd(string Schema, string Table, string FullName, List<string> Columns);

public sealed class RelationshipDerived
{
    /// <summary>many-to-one or one-to-one (child to parent).</summary>
    public required string Cardinality { get; init; }
    /// <summary>required when all FK columns are NOT NULL, otherwise optional.</summary>
    public required string ParentOptionality { get; init; }
    public required string Mermaid { get; init; }
}

public sealed class ProgrammableObjects
{
    public List<ModuleEntry> Views { get; init; } = [];
    public List<ModuleEntry> Procedures { get; init; } = [];
    public List<ModuleEntry> Functions { get; init; } = [];
}

public sealed class ModuleEntry
{
    public required string Schema { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public string? Description { get; init; }
    public DateTime? CreateDate { get; init; }
    public DateTime? ModifyDate { get; init; }
    public List<string> ReferencedTables { get; init; } = [];
}

public sealed class GenerationInfo
{
    public required DateTime StartedAtUtc { get; init; }
    public required DateTime CompletedAtUtc { get; init; }
    public long DurationMs { get; init; }
    /// <summary>Succeeded | CompletedWithErrors</summary>
    public required string Status { get; init; }
    public required Dictionary<string, object?> Settings { get; init; }
    public int TableCount { get; init; }
    public int SchemaFilesWritten { get; init; }
    public int DataFilesWritten { get; init; }
    public int DataFilesFailed { get; init; }
    public List<string> Warnings { get; init; } = [];
    public List<GenerationError> Errors { get; init; } = [];
}

public sealed record GenerationError(string Table, string Stage, string Message, bool PreviousFileRetained);

public sealed class DatabaseAiAnnotations
{
    public string Status { get; init; } = "notGenerated";
    public string Provenance { get; init; } = "aiInferred";
    public string? Overview { get; init; }
    public List<object> BusinessModules { get; init; } = [];
    public List<string> Glossary { get; init; } = [];
}

public sealed class AiGuidance
{
    public string Purpose { get; init; } =
        "These files describe one database so that an AI model can write user-friendly documentation and Mermaid ER diagrams without connecting to the database.";
    public Dictionary<string, string> FileLayout { get; init; } = new()
    {
        ["database.json"] = "Overview: database facts, schemas, table index (with file names), all relationships, programmable objects, summary statistics, generation log.",
        ["{schema}.{table}.json"] = "Full structure of one table: columns, keys, foreign keys (outgoing and incoming), indexes, constraints, defaults, triggers, dependent objects, sensitivity classification.",
        ["{schema}.{table}.data.json"] = "Sanitized sample rows of one table with sampling metadata, sanitization report and column profile statistics.",
    };
    public List<string> FactsVersusInference { get; init; } =
    [
        "Treat every value outside 'aiAnnotations' and 'derived' blocks as a confirmed database fact.",
        "'description' fields hold only descriptions stored in the database (descriptionSource names the origin); null means the database has no description.",
        "When you explain a table or column beyond its stored description, label that text as inferred (e.g. 'Inferred:').",
        "Sample rows are a small, sanitized subset; never present sample-based statistics as whole-table facts unless profile scope is 'fullTable'.",
    ];
    public MermaidGuidance Mermaid { get; init; } = new();
    public List<string> SanitizationNotes { get; init; } =
    [
        "Values like [MASKED:<Category>:<hash>] are keyed-hash tokens of sensitive values: equal tokens mean equal source values, the originals are not recoverable.",
        "Values like [REDACTED:<Kind>] replace PII or secrets detected inside free text.",
        "Columns with action 'excluded' were never read from the database.",
        "Check sanitization per table, not per run: a run of selected tables keeps other tables' files from earlier runs. A table whose 'sanitized' is false in database.json (its data file has sanitization.enabled false) holds real values in columns marked 'notMasked'; never copy them into documentation.",
        "A table with dataFileStatus 'notExtracted' has no data file (schema-only run) and a null rowCount; document it from its structure only.",
        "[BINARY:n bytes] summarizes binary content.",
    ];
    public List<string> SuggestedOutputs { get; init; } =
    [
        "Database overview with business modules (group tables by naming, schemas and relationships).",
        "Per-table page: business purpose, column meanings, keys, relationships, indexes, constraints, triggers, data rules and sample-data observations.",
        "Mermaid erDiagram for each table (the table plus its direct neighbours) and for the whole database.",
    ];
}

public sealed class MermaidGuidance
{
    public string DiagramType { get; init; } = "erDiagram";
    public string EntityNaming { get; init; } = "Use 'mermaidEntity' values (schema_table with non-alphanumeric characters replaced by '_').";
    public string Relationships { get; init; } = "Each relationship has derived.mermaid: a ready-to-use line '<parent> <cardinality> <child> : \"<fk name>\"'.";
    public string Attributes { get; init; } = "Table columns carry 'mermaidType' and key markers (PK, FK, UK) in 'mermaidKeys'.";
    public Dictionary<string, string> CardinalityLegend { get; init; } = new()
    {
        ["||--o{"] = "parent exactly one, child zero or many (NOT NULL foreign key)",
        ["|o--o{"] = "parent zero or one, child zero or many (nullable foreign key)",
        ["||--o|"] = "one-to-one: foreign key columns are also unique in the child",
        ["|o--o|"] = "optional one-to-one",
    };
}

// ---------------- {schema}.{table}.json ----------------

public sealed class TableDocument
{
    public required DocumentMeta Meta { get; init; }
    public required TableSection Table { get; init; }
    public required List<ColumnEntry> Columns { get; init; }
    public KeyEntry? PrimaryKey { get; init; }
    public List<KeyEntry> UniqueConstraints { get; init; } = [];
    public List<ForeignKeyEntry> ForeignKeys { get; init; } = [];
    public List<ReferencedByEntry> ReferencedBy { get; init; } = [];
    public List<IndexEntry> Indexes { get; init; } = [];
    public List<CheckConstraintEntry> CheckConstraints { get; init; } = [];
    public List<DefaultConstraintEntry> DefaultConstraints { get; init; } = [];
    public List<TriggerEntry> Triggers { get; init; } = [];
    public required DependenciesEntry Dependencies { get; init; }
    public required TableDerived Derived { get; init; }
    public AiAnnotations AiAnnotations { get; init; } = new();
}

public sealed class TableSection
{
    public required string Schema { get; init; }
    public required string Name { get; init; }
    public required string FullName { get; init; }
    public required string ObjectId { get; init; }
    public string Type { get; init; } = "TABLE";
    public DateTime? CreateDate { get; init; }
    public DateTime? ModifyDate { get; init; }
    /// <summary>Null when not extracted (schema-only run; rowCountSource says so).</summary>
    public long? RowCount { get; init; }
    public string? RowCountSource { get; init; }
    public string? TemporalType { get; init; }
    public bool IsPartitioned { get; init; }
    public string? Description { get; init; }
    public string? DescriptionSource { get; init; }
    public Dictionary<string, string?> ExtendedProperties { get; init; } = [];
}

public sealed class ColumnEntry
{
    public int Ordinal { get; init; }
    public required string Name { get; init; }
    public required string DataType { get; init; }
    public required string FullDataType { get; init; }
    public required string BaseType { get; init; }
    public required string TypeCategory { get; init; }
    public int? MaxLength { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public bool IsNullable { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsForeignKey { get; init; }
    public List<ColumnReference> References { get; init; } = [];
    public bool IsUnique { get; init; }
    public bool IsIndexed { get; init; }
    public bool IsIdentity { get; init; }
    public IdentityEntry? Identity { get; init; }
    public bool IsComputed { get; init; }
    public string? ComputedDefinition { get; init; }
    public bool IsPersisted { get; init; }
    public DefaultEntry? Default { get; init; }
    public string? Collation { get; init; }
    public bool IsRowGuid { get; init; }
    public bool IsSparse { get; init; }
    public string? GeneratedAlwaysType { get; init; }
    public string? Description { get; init; }
    public string? DescriptionSource { get; init; }
    public Dictionary<string, string?> ExtendedProperties { get; init; } = [];
    public object? DataClassification { get; init; }
    public required SensitivityEntry Sensitivity { get; init; }
    public required string MermaidType { get; init; }
    public List<string> MermaidKeys { get; init; } = [];
}

public sealed record ColumnReference(string Schema, string Table, string Column, string ForeignKey);
public sealed record IdentityEntry(string? Seed, string? Increment);
public sealed record DefaultEntry(string? Name, string? Definition);

public sealed class SensitivityEntry
{
    public string Provenance { get; init; } = "derived";
    public required string Category { get; init; }
    /// <summary>include | mask | notMasked (sensitive, sanitization off) | exclude</summary>
    public required string SampleHandling { get; init; }
    public required string Source { get; init; }
    public string? Reason { get; init; }
}

public sealed class KeyEntry
{
    public required string Name { get; init; }
    public List<string> Columns { get; init; } = [];
    public bool? IsClustered { get; init; }
    public string? Description { get; init; }
}

public sealed class ForeignKeyEntry
{
    public required string Name { get; init; }
    public List<string> Columns { get; init; } = [];
    public required RelationshipEnd References { get; init; }
    public string OnDelete { get; init; } = "NO_ACTION";
    public string OnUpdate { get; init; } = "NO_ACTION";
    public bool IsEnabled { get; init; }
    public bool IsTrusted { get; init; }
    public string? Description { get; init; }
    public required RelationshipDerived Derived { get; init; }
}

public sealed class ReferencedByEntry
{
    public required string Name { get; init; }
    public required RelationshipEnd From { get; init; }
    public List<string> ReferencedColumns { get; init; } = [];
    public string OnDelete { get; init; } = "NO_ACTION";
    public string OnUpdate { get; init; } = "NO_ACTION";
    public bool IsEnabled { get; init; }
    public required RelationshipDerived Derived { get; init; }
}

public sealed class IndexEntry
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool IsUnique { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsUniqueConstraint { get; init; }
    public bool IsDisabled { get; init; }
    public List<IndexKeyEntry> KeyColumns { get; init; } = [];
    public List<string> IncludedColumns { get; init; } = [];
    public string? FilterDefinition { get; init; }
    public string? Definition { get; init; }
    public string? Description { get; init; }
}

public sealed record IndexKeyEntry(string Column, string Direction);

public sealed class CheckConstraintEntry
{
    public required string Name { get; init; }
    public required string Definition { get; init; }
    public string? Column { get; init; }
    public bool IsEnabled { get; init; }
    public bool IsTrusted { get; init; }
    public string? Description { get; init; }
}

public sealed record DefaultConstraintEntry(string? Name, string Column, string? Definition);

public sealed class TriggerEntry
{
    public required string Name { get; init; }
    public required string Timing { get; init; }
    public List<string> Events { get; init; } = [];
    public string? Level { get; init; }
    public bool IsEnabled { get; init; }
    public string? Definition { get; init; }
    public string? Description { get; init; }
}

public sealed class DependenciesEntry
{
    public List<DependentEntry> UsedBy { get; init; } = [];
    public string? Note { get; init; }
}

public sealed record DependentEntry(string Schema, string Name, string FullName, string Type, List<string> ReferencedColumns);

public sealed class TableDerived
{
    public string Provenance { get; init; } = "derived";
    public required string MermaidEntity { get; init; }
    public List<string> MermaidRelationships { get; init; } = [];
    public List<string> NeighbourTables { get; init; } = [];
    public int SensitiveColumnCount { get; init; }
    public bool HasPrimaryKey { get; init; }
    public bool IsRootTable { get; init; }
    public bool IsLeafTable { get; init; }
}

// ---------------- {schema}.{table}.data.json ----------------

public sealed class TableDataDocument
{
    public required DocumentMeta Meta { get; init; }
    public required TableRef Table { get; init; }
    public required SamplingSection Sampling { get; init; }
    public required SanitizationSection Sanitization { get; init; }
    public required ProfileSection Profile { get; init; }
    public required List<Dictionary<string, object?>> Rows { get; init; }
}

public sealed record TableRef(string Schema, string Name, string FullName, long? RowCount, string? RowCountSource);

public sealed class SamplingSection
{
    public string Provenance { get; init; } = "derived";
    public int MaxRows { get; init; }
    public int RowsReturned { get; init; }
    public long TableRowCount { get; init; }
    public double? CoveragePercent { get; init; }
    public bool IsCompleteTable { get; init; }
    public required string Strategy { get; init; }
    public required string Description { get; init; }
    public List<OrderEntry> OrderBy { get; init; } = [];
    public string? DateColumn { get; init; }
    public object? SampleDateRange { get; init; }
    public long? Step { get; init; }
    public bool Deterministic { get; init; }
}

public sealed record OrderEntry(string Column, string Direction);

public sealed class SanitizationSection
{
    public const string UnsanitizedGuarantee =
        "NOT SANITIZED: sample values are stored as read from the database, including sensitive columns (still flagged in 'columns' with action 'notMasked'). Credential columns and excluded columns are still never read.";

    /// <summary>False for a run with sanitization switched off (Sanitization:Enabled or the per-run override).</summary>
    public bool Enabled { get; init; } = true;
    public string Guarantee { get; init; } =
        "No unmasked sensitive values are stored: credential columns are never read, sensitive columns are replaced by keyed-hash tokens, and PII/secrets inside free text are redacted.";
    public string MaskFormat { get; init; } = Sanitization.ValueSanitizer.MaskFormat;
    public bool MaskTokensStableAcrossRuns { get; init; }
    public bool FreeTextScrubbing { get; init; }
    public int MaxStringLength { get; init; }
    public List<ColumnSanitization> Columns { get; init; } = [];
}

public sealed class ColumnSanitization
{
    public required string Column { get; init; }
    /// <summary>included | masked | notMasked (sensitive, sanitization off) | excluded | summarized</summary>
    public required string Action { get; init; }
    public required string Category { get; init; }
    public required string Source { get; init; }
    public string? Reason { get; init; }
    public int ValuesTruncated { get; init; }
    public int Redactions { get; init; }
}

public sealed class ProfileSection
{
    public string Provenance { get; init; } = "derived";
    public bool FullTableStatistics { get; init; }
    public string? FullTableSkippedReason { get; init; }
    public List<ColumnProfile> Columns { get; init; } = [];
}

public sealed class ColumnProfile
{
    public required string Column { get; init; }
    public required string TypeCategory { get; init; }
    public FullTableProfile? FullTable { get; init; }
    public required SampleProfile Sample { get; init; }
}

public sealed class FullTableProfile
{
    public long NullCount { get; init; }
    public double NullPercent { get; init; }
    public long? DistinctCount { get; init; }
    public double? DistinctPercent { get; init; }
    public bool? IsUnique { get; init; }
    public object? Min { get; init; }
    public object? Max { get; init; }
    public long? MinLength { get; init; }
    public long? MaxLength { get; init; }
    public double? AvgLength { get; init; }
}

public sealed class SampleProfile
{
    public int NonNullCount { get; init; }
    public int NullCount { get; init; }
    public int DistinctCount { get; init; }
    public int? MinLength { get; init; }
    public int? MaxLength { get; init; }
    public List<ValueCount>? TopValues { get; init; }
}

public sealed record ValueCount(object? Value, int Count);
