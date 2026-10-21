namespace MetaXtract.Api.Database;

// Provider-neutral snapshot of the database catalog. Every value here is a confirmed
// fact read from the system catalog; nothing is inferred.

public enum TypeCategory
{
    Integer,
    Decimal,
    Float,
    Boolean,
    String,
    Date,
    DateTime,
    Time,
    Guid,
    Binary,
    RowVersion,
    Xml,
    Json,
    Spatial,
    Other
}

public sealed class CatalogSnapshot
{
    public required DatabaseInfo Database { get; init; }
    public List<SchemaInfo> Schemas { get; init; } = [];
    public List<TableInfo> Tables { get; init; } = [];
    public List<ModuleInfo> Modules { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}

public sealed class DatabaseInfo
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

public sealed class SchemaInfo
{
    public required string Name { get; init; }
    public string? Owner { get; init; }
    public string? Description { get; init; }
}

public sealed class TableInfo
{
    public required string ObjectId { get; init; }
    public required string Schema { get; init; }
    public required string Name { get; init; }
    public string FullName => $"{Schema}.{Name}";
    public DateTime? CreateDate { get; init; }
    public DateTime? ModifyDate { get; init; }
    /// <summary>Rows (0 when the size is unknown, see <see cref="RowCountKnown"/>).</summary>
    public long RowCount { get; set; }
    public string RowCountSource { get; set; } = "catalog";

    /// <summary><see cref="RowCountSource"/> of a table whose size the catalog does not know (never analyzed).</summary>
    public const string UnknownRowCountSource = "unknown:never-analyzed";

    public bool RowCountKnown => RowCountSource != UnknownRowCountSource;

    /// <summary><see cref="RowCountSource"/> of a table in a schema-only run: the row count is left out of the output.</summary>
    public const string OmittedRowCountSource = "omitted:schemaOnly";

    /// <summary>The row count as written to the output: null when it was omitted (schema-only run).</summary>
    public long? ReportedRowCount => RowCountSource == OmittedRowCountSource ? null : RowCount;
    public string? TemporalType { get; init; }
    public bool IsPartitioned { get; init; }
    public string? Description { get; set; }
    public Dictionary<string, string?> ExtendedProperties { get; init; } = [];

    public List<ColumnInfo> Columns { get; init; } = [];
    public KeyConstraintInfo? PrimaryKey { get; set; }
    public List<KeyConstraintInfo> UniqueConstraints { get; init; } = [];
    public List<ForeignKeyInfo> ForeignKeys { get; init; } = [];
    public List<IndexInfo> Indexes { get; init; } = [];
    public List<CheckConstraintInfo> CheckConstraints { get; init; } = [];
    public List<TriggerInfo> Triggers { get; init; } = [];
    public List<DependentObjectInfo> DependentObjects { get; init; } = [];

    public ColumnInfo? FindColumn(string name) =>
        Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
}

public sealed class ColumnInfo
{
    public required int Ordinal { get; init; }
    public required string Name { get; init; }
    /// <summary>Declared type name (may be a user-defined alias type).</summary>
    public required string DataType { get; init; }
    /// <summary>Underlying system type name.</summary>
    public required string BaseType { get; init; }
    /// <summary>Type with length/precision, e.g. nvarchar(100), decimal(18,2).</summary>
    public required string FullDataType { get; init; }
    public required TypeCategory Category { get; init; }
    /// <summary>Max length in characters (strings) or bytes (binary); -1 means MAX/unbounded.</summary>
    public int? MaxLength { get; init; }
    public int? Precision { get; init; }
    public int? Scale { get; init; }
    public bool IsNullable { get; init; }
    public bool IsIdentity { get; init; }
    public string? IdentitySeed { get; init; }
    public string? IdentityIncrement { get; init; }
    public bool IsComputed { get; init; }
    public string? ComputedDefinition { get; init; }
    public bool IsPersisted { get; init; }
    public string? DefaultConstraintName { get; init; }
    public string? DefaultDefinition { get; init; }
    public string? Collation { get; init; }
    public bool IsRowGuid { get; init; }
    public bool IsSparse { get; init; }
    /// <summary>e.g. AS_ROW_START / AS_ROW_END for system-versioned temporal tables.</summary>
    public string? GeneratedAlwaysType { get; init; }
    public string? Description { get; set; }
    public Dictionary<string, string?> ExtendedProperties { get; init; } = [];
    public DataClassificationInfo? DataClassification { get; set; }

    /// <summary>True for LOB / unbounded types that cannot be compared or aggregated cheaply.</summary>
    public bool IsLargeObject =>
        MaxLength == -1 || Category is TypeCategory.Xml or TypeCategory.Json or TypeCategory.Spatial
        || BaseType is "text" or "ntext" or "image";
}

public sealed class DataClassificationInfo
{
    public string? Label { get; init; }
    public string? InformationType { get; init; }
    public string? Rank { get; init; }
}

public sealed class KeyConstraintInfo
{
    public required string Name { get; init; }
    public List<string> Columns { get; init; } = [];
    public bool? IsClustered { get; init; }
    public string? Description { get; set; }
}

public sealed class ForeignKeyInfo
{
    public required string ObjectId { get; init; }
    public required string Name { get; init; }
    public required string Schema { get; init; }
    public required string Table { get; init; }
    public List<string> Columns { get; init; } = [];
    public required string ReferencedSchema { get; init; }
    public required string ReferencedTable { get; init; }
    public List<string> ReferencedColumns { get; init; } = [];
    public string OnDelete { get; init; } = "NO_ACTION";
    public string OnUpdate { get; init; } = "NO_ACTION";
    public bool IsDisabled { get; init; }
    public bool IsNotTrusted { get; init; }
    public string? Description { get; set; }
}

public sealed class IndexInfo
{
    public required string Name { get; init; }
    public required string Type { get; init; }
    public bool IsUnique { get; init; }
    public bool IsPrimaryKey { get; init; }
    public bool IsUniqueConstraint { get; init; }
    public bool IsDisabled { get; init; }
    public string? FilterDefinition { get; init; }
    public string? Definition { get; init; }
    public List<IndexColumnInfo> KeyColumns { get; init; } = [];
    public List<string> IncludedColumns { get; init; } = [];
    public string? Description { get; set; }
}

public sealed record IndexColumnInfo(string Name, bool IsDescending);

public sealed class CheckConstraintInfo
{
    public required string Name { get; init; }
    public required string Definition { get; init; }
    public string? Column { get; init; }
    public bool IsDisabled { get; init; }
    public bool IsNotTrusted { get; init; }
    public string? Description { get; set; }
}

public sealed class TriggerInfo
{
    public required string Name { get; init; }
    /// <summary>AFTER, INSTEAD OF or BEFORE.</summary>
    public required string Timing { get; init; }
    public List<string> Events { get; init; } = [];
    public string? Level { get; init; }
    public bool IsDisabled { get; init; }
    public string? Definition { get; init; }
    public string? Description { get; set; }
}

public sealed class DependentObjectInfo
{
    public required string Schema { get; init; }
    public required string Name { get; init; }
    public required string Type { get; init; }
    public List<string> ReferencedColumns { get; init; } = [];
}

public sealed class ModuleInfo
{
    public required string Schema { get; init; }
    public required string Name { get; init; }
    /// <summary>VIEW, PROCEDURE, FUNCTION, ...</summary>
    public required string Type { get; init; }
    public DateTime? CreateDate { get; init; }
    public DateTime? ModifyDate { get; init; }
    public string? Description { get; set; }
}

// ---- Sampling ----

public enum SamplingStrategy
{
    RecentByDateColumn,
    RecentByRowVersion,
    RecentByIdentityKey,
    EvenlySpacedByKey,
    OrderedByKey,
    OrderedByAllColumns,
    Unordered
}

public sealed record OrderColumn(string Column, bool Descending);

public sealed class SamplingPlan
{
    public required SamplingStrategy Strategy { get; init; }
    public List<OrderColumn> OrderBy { get; init; } = [];
    public string? DateColumn { get; init; }
    /// <summary>Row step for evenly-spaced sampling (1 = consecutive rows).</summary>
    public long Step { get; init; } = 1;
    public int MaxRows { get; init; }
    public bool Deterministic => Strategy != SamplingStrategy.Unordered;
}

public sealed class SampleResult
{
    public List<string> ColumnNames { get; init; } = [];
    public List<object?[]> Rows { get; init; } = [];
}

/// <summary>Full-table aggregate statistics for one column.</summary>
public sealed class ColumnAggregate
{
    public long NullCount { get; set; }
    public long? DistinctCount { get; set; }
    public object? Min { get; set; }
    public object? Max { get; set; }
    public long? MinLength { get; set; }
    public long? MaxLength { get; set; }
    public double? AvgLength { get; set; }
}

/// <summary>Column selection passed to providers for sampling / profiling.</summary>
public sealed record ColumnRequest(ColumnInfo Column, bool AllowValueStatistics);
