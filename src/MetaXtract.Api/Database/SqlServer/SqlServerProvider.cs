using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Database.SqlServer;

/// <summary>SQL Server adapter built on the sys.* catalog views (SQL Server 2016+ / Azure SQL).</summary>
public sealed class SqlServerProvider(
    IOptions<DatabaseOptions> options,
    IOptions<SamplingOptions> sampling,
    IOptions<DocumentationOptions> documentation,
    ILogger<SqlServerProvider> logger)
    : RelationalDatabaseProvider(options.Value, sampling.Value, logger)
{
    private const string DescriptionProperty = "MS_Description";

    public override DatabaseProviderType ProviderType => DatabaseProviderType.SqlServer;

    protected override DbConnection CreateConnection()
    {
        var builder = new SqlConnectionStringBuilder(Options.GetConnectionString())
        {
            // Routes to a readable secondary when available; harmless otherwise.
            ApplicationIntent = ApplicationIntent.ReadOnly,
        };
        if (string.IsNullOrEmpty(builder.ApplicationName) || builder.ApplicationName == "Core Microsoft SqlClient Data Provider")
            builder.ApplicationName = "MetaXtract";
        if (!builder.IntegratedSecurity && !string.IsNullOrEmpty(Options.Username))
        {
            builder.UserID = Options.Username;
            builder.Password = Options.Password ?? "";
        }
        return new SqlConnection(builder.ConnectionString);
    }

    protected override string Quote(string identifier) => "[" + identifier.Replace("]", "]]") + "]";

    protected override string TotalCountExpression => "COUNT_BIG(*)";
    protected override string NullCountExpression(string e) => $"SUM(CASE WHEN {e} IS NULL THEN CAST(1 AS bigint) ELSE CAST(0 AS bigint) END)";
    protected override string LengthExpression(string e) => $"LEN({e})";

    protected override string SampleExpression(ColumnInfo c, string alias)
    {
        var q = $"{alias}.{Quote(c.Name)}";
        return c.Category switch
        {
            TypeCategory.Binary => $"DATALENGTH({q})",
            TypeCategory.RowVersion => $"CONVERT(varchar(20), CAST({q} AS bigint))",
            TypeCategory.Spatial => $"LEFT({q}.ToString(), @maxLen)",
            TypeCategory.Other when c.BaseType == "hierarchyid" => $"{q}.ToString()",
            TypeCategory.Other => $"LEFT(CAST({q} AS nvarchar(4000)), @maxLen)",
            TypeCategory.Xml => $"LEFT(CAST({q} AS nvarchar(max)), @maxLen)",
            TypeCategory.String when c.IsLargeObject => $"LEFT(CAST({q} AS nvarchar(max)), @maxLen)",
            _ => q
        };
    }

    protected override string BuildSampleSql(TableInfo table, SamplingPlan plan, IReadOnlyList<ColumnInfo> columns)
    {
        var select = string.Join(", ", columns.Select(c => $"{SampleExpression(c, "t")} AS {Quote(c.Name)}"));
        var from = $"{QualifiedName(table)} AS t";

        if (plan.Strategy == SamplingStrategy.EvenlySpacedByKey)
        {
            var outer = string.Join(", ", columns.Select(c => $"s.{Quote(c.Name)}"));
            return $"WITH s AS (SELECT {select}, ROW_NUMBER() OVER (ORDER BY {OrderByClause(plan, "t")}) AS [__rn] FROM {from}) " +
                   $"SELECT TOP (@maxRows) {outer} FROM s WHERE (s.[__rn] - 1) % @step = 0 ORDER BY s.[__rn]";
        }

        var order = plan.OrderBy.Count > 0 ? $" ORDER BY {OrderByClause(plan, "t")}" : "";
        return $"SELECT TOP (@maxRows) {select} FROM {from}{order}";
    }

    public override async Task<CatalogSnapshot> ReadCatalogAsync(bool countRows, CancellationToken ct)
    {
        return await WithReadOnlyConnectionAsync(async (conn, tx) =>
        {
            var warnings = new List<string>();

            // Extended properties: (class, major_id, minor_id) -> name -> value
            var props = new Dictionary<(int, long, int), Dictionary<string, string?>>();
            foreach (var p in await QueryAsync(conn, tx, Sql.ExtendedProperties,
                         r => (Key: (r.Int("class"), r.Long("major_id"), r.Int("minor_id")), Name: r.Str("name"), Value: r.StrOrNull("value")), ct))
            {
                if (!props.TryGetValue(p.Key, out var bag))
                    props[p.Key] = bag = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                bag[p.Name] = p.Value;
            }
            Dictionary<string, string?> Props(int cls, string major, int minor = 0) =>
                props.TryGetValue((cls, long.Parse(major), minor), out var bag) ? bag : new();
            string? Desc(int cls, string major, int minor = 0) => Props(cls, major, minor).GetValueOrDefault(DescriptionProperty);
            Dictionary<string, string?> Others(int cls, string major, int minor = 0) =>
                Props(cls, major, minor).Where(kv => kv.Key != DescriptionProperty).ToDictionary(kv => kv.Key, kv => kv.Value);

            var dbProps = Props(0, "0");
            var database = (await QueryAsync(conn, tx, Sql.Database, r => new DatabaseInfo
            {
                Name = r.Str("name"),
                Provider = "SqlServer",
                Server = r.StrOrNull("server_name"),
                ProductVersion = r.StrOrNull("product_version"),
                Edition = r.StrOrNull("edition"),
                Collation = r.StrOrNull("collation_name"),
                CompatibilityLevel = r.IntOrNull("compatibility_level"),
                CreateDate = r.DateOrNull("create_date"),
                Description = dbProps.GetValueOrDefault(DescriptionProperty),
                ExtendedProperties = dbProps.Where(kv => kv.Key != DescriptionProperty).ToDictionary(kv => kv.Key, kv => kv.Value),
            }, ct)).Single();

            var schemas = await QueryAsync(conn, tx, Sql.Schemas, r => new SchemaInfo
            {
                Name = r.Str("name"),
                Owner = r.StrOrNull("owner"),
                Description = Desc(3, r.Str("schema_id")),
            }, ct);

            var tables = await QueryAsync(conn, tx, Sql.Tables, r => new TableInfo
            {
                ObjectId = r.Str("object_id"),
                Schema = r.Str("schema_name"),
                Name = r.Str("name"),
                CreateDate = r.DateOrNull("create_date"),
                ModifyDate = r.DateOrNull("modify_date"),
                RowCount = r.Long("row_count"),
                RowCountSource = "catalog:sys.partitions",
                TemporalType = r.StrOrNull("temporal_type_desc") is { } tt && tt != "NON_TEMPORAL_TABLE" ? tt : null,
                IsPartitioned = r.Int("partition_count") > 1,
                Description = Desc(1, r.Str("object_id")),
                ExtendedProperties = Others(1, r.Str("object_id")),
            }, ct);
            var byId = tables.ToDictionary(t => t.ObjectId);

            foreach (var (tableId, column) in await QueryAsync(conn, tx, Sql.Columns, r => (r.Str("object_id"), MapColumn(r)), ct))
            {
                if (!byId.TryGetValue(tableId, out var table)) continue;
                column.Description = Desc(1, tableId, column.Ordinal);
                foreach (var kv in Others(1, tableId, column.Ordinal)) column.ExtendedProperties[kv.Key] = kv.Value;
                table.Columns.Add(column);
            }

            // Indexes (+ PK / unique constraints, which are backed by indexes)
            var indexColumns = (await QueryAsync(conn, tx, Sql.IndexColumns, r => new
            {
                Key = (r.Str("object_id"), r.Int("index_id")),
                Name = r.Str("column_name"),
                Desc = r.Bool("is_descending_key"),
                Included = r.Bool("is_included_column"),
            }, ct)).ToLookup(x => x.Key);

            foreach (var ix in await QueryAsync(conn, tx, Sql.Indexes, r => new
            {
                TableId = r.Str("object_id"),
                IndexId = r.Int("index_id"),
                Name = r.Str("name"),
                Type = r.Str("type_desc"),
                IsUnique = r.Bool("is_unique"),
                IsPk = r.Bool("is_primary_key"),
                IsUc = r.Bool("is_unique_constraint"),
                IsDisabled = r.Bool("is_disabled"),
                Filter = r.StrOrNull("filter_definition"),
                ConstraintId = r.StrOrNull("constraint_id"),
            }, ct))
            {
                if (!byId.TryGetValue(ix.TableId, out var table)) continue;
                var cols = indexColumns[(ix.TableId, ix.IndexId)].ToList();
                var info = new IndexInfo
                {
                    Name = ix.Name,
                    Type = ix.Type,
                    IsUnique = ix.IsUnique,
                    IsPrimaryKey = ix.IsPk,
                    IsUniqueConstraint = ix.IsUc,
                    IsDisabled = ix.IsDisabled,
                    FilterDefinition = ix.Filter,
                    KeyColumns = cols.Where(c => !c.Included).Select(c => new IndexColumnInfo(c.Name, c.Desc)).ToList(),
                    IncludedColumns = cols.Where(c => c.Included).Select(c => c.Name).ToList(),
                    Description = Desc(7, ix.TableId, ix.IndexId),
                };
                table.Indexes.Add(info);

                if (ix.IsPk || ix.IsUc)
                {
                    var key = new KeyConstraintInfo
                    {
                        Name = ix.Name,
                        Columns = info.KeyColumns.Select(c => c.Name).ToList(),
                        IsClustered = ix.Type == "CLUSTERED",
                        Description = ix.ConstraintId is null ? null : Desc(1, ix.ConstraintId),
                    };
                    if (ix.IsPk) table.PrimaryKey = key;
                    else table.UniqueConstraints.Add(key);
                }
            }

            // Foreign keys
            var fkColumns = (await QueryAsync(conn, tx, Sql.ForeignKeyColumns, r => new
            {
                FkId = r.Str("constraint_object_id"),
                Column = r.Str("column_name"),
                RefColumn = r.Str("referenced_column_name"),
            }, ct)).ToLookup(x => x.FkId);

            foreach (var (tableId, fk) in await QueryAsync(conn, tx, Sql.ForeignKeys, r =>
                     {
                         var id = r.Str("object_id");
                         return (r.Str("parent_object_id"), new ForeignKeyInfo
                         {
                             ObjectId = id,
                             Name = r.Str("name"),
                             Schema = r.Str("schema_name"),
                             Table = r.Str("table_name"),
                             ReferencedSchema = r.Str("referenced_schema"),
                             ReferencedTable = r.Str("referenced_table"),
                             OnDelete = r.Str("delete_referential_action_desc"),
                             OnUpdate = r.Str("update_referential_action_desc"),
                             IsDisabled = r.Bool("is_disabled"),
                             IsNotTrusted = r.Bool("is_not_trusted"),
                             Description = Desc(1, id),
                         });
                     }, ct))
            {
                fk.Columns.AddRange(fkColumns[fk.ObjectId].Select(c => c.Column));
                fk.ReferencedColumns.AddRange(fkColumns[fk.ObjectId].Select(c => c.RefColumn));
                if (byId.TryGetValue(tableId, out var table)) table.ForeignKeys.Add(fk);
            }

            foreach (var (tableId, check) in await QueryAsync(conn, tx, Sql.CheckConstraints, r => (r.Str("parent_object_id"), new CheckConstraintInfo
                     {
                         Name = r.Str("name"),
                         Definition = r.Str("definition"),
                         Column = r.StrOrNull("column_name"),
                         IsDisabled = r.Bool("is_disabled"),
                         IsNotTrusted = r.Bool("is_not_trusted"),
                         Description = Desc(1, r.Str("object_id")),
                     }), ct))
            {
                if (byId.TryGetValue(tableId, out var table)) table.CheckConstraints.Add(check);
            }

            var triggerSql = Sql.Triggers.Replace("{definition}", documentation.Value.IncludeModuleDefinitions
                ? "OBJECT_DEFINITION(tr.object_id)" : "CAST(NULL AS nvarchar(max))");
            foreach (var (tableId, trigger) in await QueryAsync(conn, tx, triggerSql, r => (r.Str("table_id"), new TriggerInfo
                     {
                         Name = r.Str("name"),
                         Timing = r.Bool("is_instead_of_trigger") ? "INSTEAD OF" : "AFTER",
                         Level = "STATEMENT",
                         Events = (r.StrOrNull("events") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(),
                         IsDisabled = r.Bool("is_disabled"),
                         Definition = r.StrOrNull("definition"),
                         Description = Desc(1, r.Str("object_id")),
                     }), ct))
            {
                if (byId.TryGetValue(tableId, out var table)) table.Triggers.Add(trigger);
            }

            // Objects (views, procedures, functions, triggers) that reference each table
            var dependencies = await TryQueryAsync(conn, tx, Sql.Dependencies, r => new
            {
                TableId = r.StrOrNull("table_id"),
                Schema = r.Str("schema_name"),
                Name = r.Str("name"),
                Type = NormalizeObjectType(r.Str("type_desc")),
                Column = r.StrOrNull("column_name"),
            }, warnings, "Object dependencies (sys.sql_expression_dependencies)", ct);
            foreach (var group in dependencies.Where(d => d.TableId is not null).GroupBy(d => (d.TableId!, d.Schema, d.Name, d.Type)))
            {
                if (!byId.TryGetValue(group.Key.Item1, out var table)) continue;
                if (group.Key.Schema == table.Schema && group.Key.Name == table.Name) continue;
                table.DependentObjects.Add(new DependentObjectInfo
                {
                    Schema = group.Key.Schema,
                    Name = group.Key.Name,
                    Type = group.Key.Type,
                    ReferencedColumns = group.Select(g => g.Column).OfType<string>().Distinct().Order().ToList(),
                });
            }

            // SQL Server 2019+ data classification (used by the sanitizer)
            foreach (var dc in await TryQueryAsync(conn, tx, Sql.SensitivityClassifications, r => new
            {
                TableId = r.Str("object_id"),
                ColumnId = r.Int("minor_id"),
                Info = new DataClassificationInfo
                {
                    Label = r.StrOrNull("label"),
                    InformationType = r.StrOrNull("information_type"),
                    Rank = r.StrOrNull("rank_desc"),
                },
            }, warnings, "Data classification (sys.sensitivity_classifications)", ct))
            {
                if (byId.TryGetValue(dc.TableId, out var table) && table.Columns.FirstOrDefault(c => c.Ordinal == dc.ColumnId) is { } col)
                    col.DataClassification = dc.Info;
            }

            var modules = await QueryAsync(conn, tx, Sql.Modules, r => new ModuleInfo
            {
                Schema = r.Str("schema_name"),
                Name = r.Str("name"),
                Type = NormalizeObjectType(r.Str("type_desc")),
                CreateDate = r.DateOrNull("create_date"),
                ModifyDate = r.DateOrNull("modify_date"),
                Description = Desc(1, r.Str("object_id")),
            }, ct);

            if (countRows && Options.ExactRowCounts)
            {
                foreach (var table in tables)
                {
                    table.RowCount = await CountRowsAsync(conn, tx, table, ct);
                    table.RowCountSource = "exact:COUNT_BIG(*)";
                }
            }

            foreach (var table in tables)
                table.Columns.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));

            return new CatalogSnapshot
            {
                Database = database,
                Schemas = schemas,
                Tables = tables,
                Modules = modules,
                Warnings = warnings,
            };
        }, ct);
    }

    private static ColumnInfo MapColumn(DbDataReader r)
    {
        var isAssembly = r.Bool("is_assembly_type");
        var declared = r.Str("type_name");
        var baseType = isAssembly ? declared : r.Str("system_type_name");
        var maxBytes = r.Int("max_length");
        var precision = r.Int("precision");
        var scale = r.Int("scale");

        int? maxLength = baseType switch
        {
            "nchar" or "nvarchar" => maxBytes == -1 ? -1 : maxBytes / 2,
            "char" or "varchar" or "binary" or "varbinary" => maxBytes,
            "text" or "ntext" or "image" or "xml" => -1,
            _ => null
        };

        var full = baseType switch
        {
            "nchar" or "nvarchar" or "char" or "varchar" or "binary" or "varbinary" =>
                $"{baseType}({(maxLength == -1 ? "max" : maxLength)})",
            "decimal" or "numeric" => $"{baseType}({precision},{scale})",
            "datetime2" or "time" or "datetimeoffset" => $"{baseType}({scale})",
            _ => baseType
        };
        if (!string.Equals(declared, baseType, StringComparison.OrdinalIgnoreCase))
            full = $"{declared} ({full})";

        return new ColumnInfo
        {
            Ordinal = r.Int("column_id"),
            Name = r.Str("name"),
            DataType = declared,
            BaseType = baseType,
            FullDataType = full,
            Category = Categorize(baseType),
            MaxLength = maxLength,
            Precision = baseType is "decimal" or "numeric" ? precision : null,
            Scale = baseType is "decimal" or "numeric" or "datetime2" or "time" or "datetimeoffset" ? scale : null,
            IsNullable = r.Bool("is_nullable"),
            IsIdentity = r.Bool("is_identity"),
            IdentitySeed = r.StrOrNull("seed_value"),
            IdentityIncrement = r.StrOrNull("increment_value"),
            IsComputed = r.Bool("is_computed"),
            ComputedDefinition = r.StrOrNull("computed_definition"),
            IsPersisted = r.Bool("is_persisted"),
            DefaultConstraintName = r.StrOrNull("default_name"),
            DefaultDefinition = r.StrOrNull("default_definition"),
            Collation = r.StrOrNull("collation_name"),
            IsRowGuid = r.Bool("is_rowguidcol"),
            IsSparse = r.Bool("is_sparse"),
            GeneratedAlwaysType = r.StrOrNull("generated_always_type_desc") is { } g && g != "NOT_APPLICABLE" ? g : null,
        };
    }

    private static TypeCategory Categorize(string baseType) => baseType switch
    {
        "int" or "bigint" or "smallint" or "tinyint" => TypeCategory.Integer,
        "decimal" or "numeric" or "money" or "smallmoney" => TypeCategory.Decimal,
        "float" or "real" => TypeCategory.Float,
        "bit" => TypeCategory.Boolean,
        "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "sysname" => TypeCategory.String,
        "date" => TypeCategory.Date,
        "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" => TypeCategory.DateTime,
        "time" => TypeCategory.Time,
        "uniqueidentifier" => TypeCategory.Guid,
        "binary" or "varbinary" or "image" => TypeCategory.Binary,
        "timestamp" or "rowversion" => TypeCategory.RowVersion,
        "xml" => TypeCategory.Xml,
        "geography" or "geometry" => TypeCategory.Spatial,
        _ => TypeCategory.Other
    };

    private static string NormalizeObjectType(string typeDesc) => typeDesc switch
    {
        "USER_TABLE" => "TABLE",
        "VIEW" => "VIEW",
        "SQL_STORED_PROCEDURE" or "CLR_STORED_PROCEDURE" or "EXTENDED_STORED_PROCEDURE" => "PROCEDURE",
        "SQL_TRIGGER" or "CLR_TRIGGER" => "TRIGGER",
        "SQL_SCALAR_FUNCTION" or "CLR_SCALAR_FUNCTION" => "SCALAR_FUNCTION",
        "SQL_INLINE_TABLE_VALUED_FUNCTION" or "SQL_TABLE_VALUED_FUNCTION" or "CLR_TABLE_VALUED_FUNCTION" => "TABLE_VALUED_FUNCTION",
        _ => typeDesc
    };

    /// <summary>Catalog queries. All are static SELECTs over sys.* views; no user input is concatenated.</summary>
    private static class Sql
    {
        // User tables, excluding designer support tables such as dbo.sysdiagrams.
        private const string UserTableFilter = """
            t.is_ms_shipped = 0
            AND NOT EXISTS (SELECT 1 FROM sys.extended_properties x
                            WHERE x.class = 1 AND x.major_id = t.object_id AND x.minor_id = 0
                              AND x.name = N'microsoft_database_tools_support')
            """;

        public const string ExtendedProperties = """
            SELECT ep.class, ep.major_id, ep.minor_id, ep.name, CAST(ep.value AS nvarchar(4000)) AS value
            FROM sys.extended_properties ep
            WHERE ep.class IN (0, 1, 3, 7)
            """;

        public const string Database = """
            SELECT DB_NAME() AS name,
                   CAST(SERVERPROPERTY('ServerName') AS nvarchar(256)) AS server_name,
                   CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(128)) AS product_version,
                   CAST(SERVERPROPERTY('Edition') AS nvarchar(128)) AS edition,
                   d.collation_name, d.compatibility_level, d.create_date
            FROM sys.databases d
            WHERE d.database_id = DB_ID()
            """;

        public const string Schemas = """
            SELECT CAST(s.schema_id AS varchar(20)) AS schema_id, s.name, p.name AS owner
            FROM sys.schemas s
            LEFT JOIN sys.database_principals p ON p.principal_id = s.principal_id
            WHERE s.schema_id < 16384 AND s.name NOT IN (N'sys', N'INFORMATION_SCHEMA', N'guest')
            ORDER BY s.name
            """;

        public const string Tables = $"""
            SELECT CAST(t.object_id AS varchar(20)) AS object_id, s.name AS schema_name, t.name,
                   t.create_date, t.modify_date, t.temporal_type_desc,
                   (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)) AS row_count,
                   (SELECT COUNT(*) FROM sys.partitions p WHERE p.object_id = t.object_id AND p.index_id IN (0, 1)) AS partition_count
            FROM sys.tables t
            JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE {UserTableFilter}
            ORDER BY s.name, t.name
            """;

        public const string Columns = $"""
            SELECT CAST(c.object_id AS varchar(20)) AS object_id, c.column_id, c.name,
                   ty.name AS type_name, TYPE_NAME(c.system_type_id) AS system_type_name, ty.is_assembly_type,
                   c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity,
                   CAST(ic.seed_value AS nvarchar(50)) AS seed_value, CAST(ic.increment_value AS nvarchar(50)) AS increment_value,
                   c.is_computed, cc.definition AS computed_definition, ISNULL(cc.is_persisted, 0) AS is_persisted,
                   dc.name AS default_name, dc.definition AS default_definition,
                   c.collation_name, c.is_rowguidcol, c.is_sparse, c.generated_always_type_desc
            FROM sys.columns c
            JOIN sys.tables t ON t.object_id = c.object_id
            JOIN sys.types ty ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.identity_columns ic ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            LEFT JOIN sys.computed_columns cc ON cc.object_id = c.object_id AND cc.column_id = c.column_id
            LEFT JOIN sys.default_constraints dc ON dc.parent_object_id = c.object_id AND dc.parent_column_id = c.column_id
            WHERE {UserTableFilter}
            ORDER BY c.object_id, c.column_id
            """;

        public const string Indexes = $"""
            SELECT CAST(i.object_id AS varchar(20)) AS object_id, i.index_id, i.name, i.type_desc,
                   i.is_unique, i.is_primary_key, i.is_unique_constraint, i.is_disabled, i.filter_definition,
                   CAST(kc.object_id AS varchar(20)) AS constraint_id
            FROM sys.indexes i
            JOIN sys.tables t ON t.object_id = i.object_id
            LEFT JOIN sys.key_constraints kc ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
            WHERE i.type > 0 AND i.is_hypothetical = 0 AND {UserTableFilter}
            ORDER BY i.object_id, i.index_id
            """;

        public const string IndexColumns = $"""
            SELECT CAST(ic.object_id AS varchar(20)) AS object_id, ic.index_id, c.name AS column_name,
                   ic.is_descending_key, ic.is_included_column
            FROM sys.index_columns ic
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            JOIN sys.tables t ON t.object_id = ic.object_id
            WHERE {UserTableFilter}
            ORDER BY ic.object_id, ic.index_id, CASE WHEN ic.key_ordinal = 0 THEN 1 ELSE 0 END, ic.key_ordinal, ic.index_column_id
            """;

        public const string ForeignKeys = """
            SELECT CAST(fk.object_id AS varchar(20)) AS object_id, fk.name,
                   CAST(fk.parent_object_id AS varchar(20)) AS parent_object_id,
                   ps.name AS schema_name, pt.name AS table_name,
                   rs.name AS referenced_schema, rt.name AS referenced_table,
                   fk.delete_referential_action_desc, fk.update_referential_action_desc,
                   fk.is_disabled, fk.is_not_trusted
            FROM sys.foreign_keys fk
            JOIN sys.objects pt ON pt.object_id = fk.parent_object_id
            JOIN sys.schemas ps ON ps.schema_id = pt.schema_id
            JOIN sys.objects rt ON rt.object_id = fk.referenced_object_id
            JOIN sys.schemas rs ON rs.schema_id = rt.schema_id
            WHERE pt.is_ms_shipped = 0
            ORDER BY ps.name, pt.name, fk.name
            """;

        public const string ForeignKeyColumns = """
            SELECT CAST(fkc.constraint_object_id AS varchar(20)) AS constraint_object_id,
                   pc.name AS column_name, rc.name AS referenced_column_name
            FROM sys.foreign_key_columns fkc
            JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
            JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            ORDER BY fkc.constraint_object_id, fkc.constraint_column_id
            """;

        public const string CheckConstraints = """
            SELECT CAST(cc.object_id AS varchar(20)) AS object_id, CAST(cc.parent_object_id AS varchar(20)) AS parent_object_id,
                   cc.name, cc.definition, c.name AS column_name, cc.is_disabled, cc.is_not_trusted
            FROM sys.check_constraints cc
            LEFT JOIN sys.columns c ON c.object_id = cc.parent_object_id AND c.column_id = cc.parent_column_id
            WHERE cc.is_ms_shipped = 0
            ORDER BY cc.parent_object_id, cc.name
            """;

        public const string Triggers = """
            SELECT CAST(tr.object_id AS varchar(20)) AS object_id, CAST(tr.parent_id AS varchar(20)) AS table_id,
                   tr.name, tr.is_disabled, tr.is_instead_of_trigger,
                   STUFF((SELECT N',' + te.type_desc FROM sys.trigger_events te
                          WHERE te.object_id = tr.object_id ORDER BY te.type FOR XML PATH('')), 1, 1, N'') AS events,
                   {definition} AS definition
            FROM sys.triggers tr
            WHERE tr.parent_class = 1 AND tr.is_ms_shipped = 0
            ORDER BY tr.parent_id, tr.name
            """;

        // Resolves unbound (deferred name resolution) references via OBJECT_ID as well.
        public const string Dependencies = """
            SELECT CAST(COALESCE(d.referenced_id,
                       OBJECT_ID(QUOTENAME(COALESCE(d.referenced_schema_name, SCHEMA_NAME(o.schema_id))) + N'.' + QUOTENAME(d.referenced_entity_name)))
                   AS varchar(20)) AS table_id,
                   SCHEMA_NAME(o.schema_id) AS schema_name, o.name, o.type_desc,
                   CASE WHEN d.referenced_minor_id > 0 THEN COL_NAME(d.referenced_id, d.referenced_minor_id) END AS column_name
            FROM sys.sql_expression_dependencies d
            JOIN sys.objects o ON o.object_id = d.referencing_id
            WHERE d.referenced_class = 1 AND d.referenced_server_name IS NULL AND d.referenced_database_name IS NULL
              AND o.is_ms_shipped = 0
            """;

        public const string SensitivityClassifications = """
            SELECT CAST(sc.major_id AS varchar(20)) AS object_id, sc.minor_id,
                   CAST(sc.label AS nvarchar(128)) AS label, CAST(sc.information_type AS nvarchar(128)) AS information_type,
                   sc.rank_desc
            FROM sys.sensitivity_classifications sc
            WHERE sc.class = 1
            """;

        public const string Modules = """
            SELECT CAST(o.object_id AS varchar(20)) AS object_id, SCHEMA_NAME(o.schema_id) AS schema_name, o.name,
                   o.type_desc, o.create_date, o.modify_date
            FROM sys.objects o
            WHERE o.is_ms_shipped = 0 AND o.type IN ('V', 'P', 'PC', 'FN', 'IF', 'TF', 'FS', 'FT')
            ORDER BY SCHEMA_NAME(o.schema_id), o.name
            """;
    }
}
