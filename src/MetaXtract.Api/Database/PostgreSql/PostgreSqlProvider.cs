using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Npgsql;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Database.PostgreSql;

/// <summary>PostgreSQL adapter built on pg_catalog (PostgreSQL 12+).</summary>
public sealed partial class PostgreSqlProvider(
    IOptions<DatabaseOptions> options,
    IOptions<SamplingOptions> sampling,
    IOptions<DocumentationOptions> documentation,
    ILogger<PostgreSqlProvider> logger)
    : RelationalDatabaseProvider(options.Value, sampling.Value, logger)
{
    /// <summary>Below this estimated size an exact COUNT(*) replaces the planner estimate.</summary>
    private const long ExactCountBelowEstimate = 100_000;

    public override DatabaseProviderType ProviderType => DatabaseProviderType.PostgreSql;

    protected override DbConnection CreateConnection()
    {
        var builder = new NpgsqlConnectionStringBuilder(Options.GetConnectionString())
        {
            ApplicationName = "MetaXtract",
            // Server-enforced: every transaction on this session is READ ONLY.
            Options = "-c default_transaction_read_only=on",
        };
        if (!string.IsNullOrEmpty(Options.Username)) builder.Username = Options.Username;
        if (!string.IsNullOrEmpty(Options.Password)) builder.Password = Options.Password;
        return new NpgsqlConnection(builder.ConnectionString);
    }

    protected override string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    protected override string TotalCountExpression => "COUNT(*)";
    protected override string NullCountExpression(string e) => $"COUNT(*) FILTER (WHERE {e} IS NULL)";
    protected override string LengthExpression(string e) => $"char_length({e})";

    protected override string SampleExpression(ColumnInfo c, string alias)
    {
        var q = $"{alias}.{Quote(c.Name)}";
        return c.Category switch
        {
            TypeCategory.Binary => $"octet_length({q})",
            TypeCategory.String when c.IsLargeObject => $"left({q}::text, @maxLen)",
            TypeCategory.Xml or TypeCategory.Json or TypeCategory.Spatial or TypeCategory.Other => $"left({q}::text, @maxLen)",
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
            return $"WITH s AS (SELECT {select}, row_number() OVER (ORDER BY {OrderByClause(plan, "t", " NULLS LAST")}) AS __rn FROM {from}) " +
                   $"SELECT {outer} FROM s WHERE (s.__rn - 1) % @step = 0 ORDER BY s.__rn LIMIT @maxRows";
        }

        var order = plan.OrderBy.Count > 0 ? $" ORDER BY {OrderByClause(plan, "t", " NULLS LAST")}" : "";
        return $"SELECT {select} FROM {from}{order} LIMIT @maxRows";
    }

    /// <summary>
    /// Row count and its source from pg_class.reltuples. A negative value (-1: never vacuumed or analyzed,
    /// PostgreSQL 14+) means the size is unknown, not empty.
    /// </summary>
    public static (long RowCount, string Source) FromReltuples(long reltuples) =>
        reltuples < 0 ? (0, TableInfo.UnknownRowCountSource) : (reltuples, "estimate:pg_class.reltuples");

    /// <summary>
    /// Whether a table gets an exact COUNT(*): only when <paramref name="countRows"/> (a generation run), and then
    /// when Database:ExactRowCounts is set, the size is unknown, or the estimate is small enough to count cheaply.
    /// </summary>
    public static bool NeedsExactCount(TableInfo table, bool countRows, bool exactRowCounts) =>
        countRows && (exactRowCounts || !table.RowCountKnown || table.RowCount < ExactCountBelowEstimate);

    public override async Task<CatalogSnapshot> ReadCatalogAsync(bool countRows, CancellationToken ct)
    {
        return await WithReadOnlyConnectionAsync(async (conn, tx) =>
        {
            var warnings = new List<string>
            {
                "PostgreSQL does not track dependencies of non-SQL-standard function bodies; 'dependencies' lists views and SQL-standard routines only."
            };

            var database = (await QueryAsync(conn, tx, Sql.Database, r => new DatabaseInfo
            {
                Name = r.Str("name"),
                Provider = "PostgreSql",
                Server = r.StrOrNull("server"),
                ProductVersion = r.StrOrNull("product_version"),
                Edition = r.StrOrNull("edition"),
                Collation = r.StrOrNull("collation_name"),
                Description = r.StrOrNull("description"),
            }, ct)).Single();

            var schemas = await QueryAsync(conn, tx, Sql.Schemas, r => new SchemaInfo
            {
                Name = r.Str("name"),
                Owner = r.StrOrNull("owner"),
                Description = r.StrOrNull("description"),
            }, ct);

            // Tables this login cannot SELECT from (no USAGE on the schema or no SELECT on the table): the catalog
            // still describes them, but COUNT(*) would fail and abort the transaction, so they keep the estimate.
            var unreadable = new HashSet<string>();
            var tables = await QueryAsync(conn, tx, Sql.Tables, r =>
            {
                if (!r.Bool("can_select")) unreadable.Add(r.Str("oid"));
                var (rowCount, rowCountSource) = FromReltuples(r.Long("row_estimate"));
                return new TableInfo
                {
                    ObjectId = r.Str("oid"),
                    Schema = r.Str("schema_name"),
                    Name = r.Str("name"),
                    RowCount = rowCount,
                    RowCountSource = rowCountSource,
                    IsPartitioned = r.Str("relkind") == "p",
                    Description = r.StrOrNull("description"),
                };
            }, ct);
            var byId = tables.ToDictionary(t => t.ObjectId);

            foreach (var (tableId, column) in await QueryAsync(conn, tx, Sql.Columns, r => (r.Str("table_oid"), MapColumn(r)), ct))
                if (byId.TryGetValue(tableId, out var table)) table.Columns.Add(column);

            foreach (var con in await QueryAsync(conn, tx, Sql.Constraints, r => new
            {
                Oid = r.Str("oid"),
                TableId = r.Str("table_oid"),
                Name = r.Str("name"),
                Type = r.Str("contype"),
                Definition = r.StrOrNull("definition"),
                Columns = r.StrArray("columns"),
                RefSchema = r.StrOrNull("ref_schema"),
                RefTable = r.StrOrNull("ref_table"),
                RefColumns = r.StrArray("ref_columns"),
                OnDelete = r.StrOrNull("confdeltype"),
                OnUpdate = r.StrOrNull("confupdtype"),
                Validated = r.Bool("convalidated"),
                Description = r.StrOrNull("description"),
            }, ct))
            {
                if (!byId.TryGetValue(con.TableId, out var table)) continue;
                switch (con.Type)
                {
                    case "p":
                        table.PrimaryKey = new KeyConstraintInfo { Name = con.Name, Columns = [.. con.Columns], Description = con.Description };
                        break;
                    case "u":
                        table.UniqueConstraints.Add(new KeyConstraintInfo { Name = con.Name, Columns = [.. con.Columns], Description = con.Description });
                        break;
                    case "f":
                        table.ForeignKeys.Add(new ForeignKeyInfo
                        {
                            ObjectId = con.Oid,
                            Name = con.Name,
                            Schema = table.Schema,
                            Table = table.Name,
                            Columns = [.. con.Columns],
                            ReferencedSchema = con.RefSchema ?? "",
                            ReferencedTable = con.RefTable ?? "",
                            ReferencedColumns = [.. con.RefColumns],
                            OnDelete = MapAction(con.OnDelete),
                            OnUpdate = MapAction(con.OnUpdate),
                            IsNotTrusted = !con.Validated,
                            Description = con.Description,
                        });
                        break;
                    case "c":
                        table.CheckConstraints.Add(new CheckConstraintInfo
                        {
                            Name = con.Name,
                            Definition = con.Definition ?? "",
                            Column = con.Columns.Length == 1 ? con.Columns[0] : null,
                            IsNotTrusted = !con.Validated,
                            Description = con.Description,
                        });
                        break;
                }
            }

            foreach (var (tableId, index) in await QueryAsync(conn, tx, Sql.Indexes, r =>
                     {
                         var keys = r.StrArray("key_columns");
                         var desc = r["key_desc"] is bool[] d ? d : [];
                         return (r.Str("table_oid"), new IndexInfo
                         {
                             Name = r.Str("name"),
                             Type = r.Str("method").ToUpperInvariant(),
                             IsUnique = r.Bool("is_unique"),
                             IsPrimaryKey = r.Bool("is_primary"),
                             IsUniqueConstraint = r.Bool("is_unique_constraint"),
                             IsDisabled = !r.Bool("is_valid"),
                             FilterDefinition = r.StrOrNull("predicate"),
                             Definition = r.StrOrNull("definition"),
                             KeyColumns = keys.Select((k, i) => new IndexColumnInfo(k, i < desc.Length && desc[i])).ToList(),
                             IncludedColumns = [.. r.StrArray("included_columns")],
                             Description = r.StrOrNull("description"),
                         });
                     }, ct))
            {
                if (byId.TryGetValue(tableId, out var table)) table.Indexes.Add(index);
            }

            var triggerSql = Sql.Triggers.Replace("{definition}", documentation.Value.IncludeModuleDefinitions
                ? "pg_get_triggerdef(tg.oid, true) || E'\\n\\n' || pg_get_functiondef(tg.tgfoid)" : "pg_get_triggerdef(tg.oid, true)");
            foreach (var (tableId, trigger) in await QueryAsync(conn, tx, triggerSql, r =>
                     {
                         var type = r.Int("tgtype");
                         var events = new List<string>();
                         if ((type & 4) != 0) events.Add("INSERT");
                         if ((type & 16) != 0) events.Add("UPDATE");
                         if ((type & 8) != 0) events.Add("DELETE");
                         if ((type & 32) != 0) events.Add("TRUNCATE");
                         return (r.Str("table_oid"), new TriggerInfo
                         {
                             Name = r.Str("name"),
                             Timing = (type & 64) != 0 ? "INSTEAD OF" : (type & 2) != 0 ? "BEFORE" : "AFTER",
                             Level = (type & 1) != 0 ? "ROW" : "STATEMENT",
                             Events = events,
                             IsDisabled = r.Str("tgenabled") == "D",
                             Definition = r.StrOrNull("definition"),
                             Description = r.StrOrNull("description"),
                         });
                     }, ct))
            {
                if (byId.TryGetValue(tableId, out var table)) table.Triggers.Add(trigger);
            }

            foreach (var dep in await TryQueryAsync(conn, tx, Sql.Dependencies, r => new
                     {
                         TableId = r.Str("table_oid"),
                         Schema = r.Str("schema_name"),
                         Name = r.Str("name"),
                         Type = r.Str("type"),
                         Columns = r.StrArray("columns"),
                     }, warnings, "Object dependencies (pg_depend)", ct))
            {
                if (byId.TryGetValue(dep.TableId, out var table))
                    table.DependentObjects.Add(new DependentObjectInfo
                    {
                        Schema = dep.Schema, Name = dep.Name, Type = dep.Type,
                        ReferencedColumns = dep.Columns.Distinct().Order().ToList(),
                    });
            }

            var modules = await QueryAsync(conn, tx, Sql.Modules, r => new ModuleInfo
            {
                Schema = r.Str("schema_name"),
                Name = r.Str("name"),
                Type = r.Str("type"),
                Description = r.StrOrNull("description"),
            }, ct);

            if (unreadable.Count > 0)
                warnings.Add($"No SELECT permission on {unreadable.Count} table(s) (" +
                    string.Join(", ", tables.Where(t => unreadable.Contains(t.ObjectId)).Select(t => t.FullName).Take(10)) +
                    (unreadable.Count > 10 ? ", ..." : "") +
                    "); their row counts are catalog estimates and their sample data cannot be read.");

            foreach (var table in tables.Where(t => !unreadable.Contains(t.ObjectId) && NeedsExactCount(t, countRows, Options.ExactRowCounts)))
            {
                table.RowCount = await CountRowsAsync(conn, tx, table, ct);
                table.RowCountSource = "exact:COUNT(*)";
            }

            foreach (var table in tables)
                table.Columns.Sort((a, b) => a.Ordinal.CompareTo(b.Ordinal));

            return new CatalogSnapshot { Database = database, Schemas = schemas, Tables = tables, Modules = modules, Warnings = warnings };
        }, ct);
    }

    [GeneratedRegex(@"\((\d+)(?:,(\d+))?\)")]
    private static partial Regex TypeModifierRegex();

    private static ColumnInfo MapColumn(DbDataReader r)
    {
        var full = r.Str("full_type");
        var declared = r.Str("type_name");
        var baseType = r.Str("base_type");
        var category = Categorize(baseType, r.Str("type_category"));
        var mod = TypeModifierRegex().Match(full);
        int? first = mod.Success ? int.Parse(mod.Groups[1].Value) : null;
        int? second = mod.Success && mod.Groups[2].Success ? int.Parse(mod.Groups[2].Value) : null;
        var identity = r.Str("attidentity");
        var generated = r.Str("attgenerated");
        var defaultExpr = r.StrOrNull("default_definition");
        var isSerial = defaultExpr?.StartsWith("nextval(", StringComparison.Ordinal) == true;

        return new ColumnInfo
        {
            Ordinal = r.Int("ordinal"),
            Name = r.Str("name"),
            DataType = declared,
            BaseType = baseType,
            FullDataType = full,
            Category = category,
            MaxLength = category switch
            {
                TypeCategory.String => first ?? -1,
                TypeCategory.Binary => -1,
                _ => null
            },
            Precision = baseType == "numeric" ? first : null,
            Scale = baseType == "numeric" ? second ?? (first is null ? null : 0) : null,
            IsNullable = !r.Bool("attnotnull"),
            IsIdentity = identity is "a" or "d" || isSerial,
            IdentityIncrement = identity is "a" or "d" || isSerial ? "1" : null,
            IsComputed = generated == "s",
            ComputedDefinition = generated == "s" ? defaultExpr : null,
            IsPersisted = generated == "s",
            DefaultDefinition = generated == "s" ? null : defaultExpr,
            Collation = r.StrOrNull("collation_name"),
            GeneratedAlwaysType = identity == "a" ? "IDENTITY_ALWAYS" : null,
            Description = r.StrOrNull("description"),
        };
    }

    private static TypeCategory Categorize(string baseType, string typCategory) => baseType switch
    {
        "int2" or "int4" or "int8" => TypeCategory.Integer,
        "numeric" or "money" => TypeCategory.Decimal,
        "float4" or "float8" => TypeCategory.Float,
        "bool" => TypeCategory.Boolean,
        "text" or "varchar" or "bpchar" or "char" or "name" or "citext" => TypeCategory.String,
        "date" => TypeCategory.Date,
        "timestamp" or "timestamptz" => TypeCategory.DateTime,
        "time" or "timetz" => TypeCategory.Time,
        "uuid" => TypeCategory.Guid,
        "bytea" => TypeCategory.Binary,
        "xml" => TypeCategory.Xml,
        "json" or "jsonb" => TypeCategory.Json,
        "geometry" or "geography" or "point" or "polygon" or "line" or "lseg" or "box" or "path" or "circle" => TypeCategory.Spatial,
        // Enums are safe to return as strings.
        _ when typCategory == "E" => TypeCategory.String,
        _ => TypeCategory.Other
    };

    private static string MapAction(string? code) => code switch
    {
        "r" => "RESTRICT",
        "c" => "CASCADE",
        "n" => "SET_NULL",
        "d" => "SET_DEFAULT",
        _ => "NO_ACTION"
    };

    private static class Sql
    {
        private const string UserSchemaFilter = """
            n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')
            AND n.nspname NOT LIKE 'pg\_temp\_%' AND n.nspname NOT LIKE 'pg\_toast\_temp\_%'
            AND NOT EXISTS (SELECT 1 FROM pg_depend ext WHERE ext.objid = c.oid AND ext.deptype = 'e')
            """;

        private const string TableFilter = $"""
            c.relkind IN ('r', 'p') AND NOT c.relispartition AND {UserSchemaFilter}
            """;

        public const string Database = """
            SELECT current_database() AS name,
                   COALESCE(inet_server_addr()::text, 'local') AS server,
                   current_setting('server_version') AS product_version,
                   version() AS edition,
                   d.datcollate AS collation_name,
                   shobj_description(d.oid, 'pg_database') AS description
            FROM pg_database d
            WHERE d.datname = current_database()
            """;

        public const string Schemas = """
            SELECT n.nspname AS name, pg_get_userbyid(n.nspowner) AS owner, obj_description(n.oid, 'pg_namespace') AS description
            FROM pg_namespace n
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')
              AND n.nspname NOT LIKE 'pg\_%'
            ORDER BY n.nspname
            """;

        public const string Tables = $"""
            SELECT c.oid::bigint::text AS oid, n.nspname AS schema_name, c.relname AS name,
                   c.reltuples::bigint AS row_estimate, c.relkind::text AS relkind,
                   obj_description(c.oid, 'pg_class') AS description,
                   has_schema_privilege(n.oid, 'USAGE') AND has_table_privilege(c.oid, 'SELECT') AS can_select
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE {TableFilter}
            ORDER BY n.nspname, c.relname
            """;

        public const string Columns = $"""
            SELECT c.oid::bigint::text AS table_oid, a.attnum::int AS ordinal, a.attname AS name,
                   format_type(a.atttypid, a.atttypmod) AS full_type,
                   ty.typname AS type_name,
                   CASE WHEN ty.typtype = 'd' THEN bt.typname ELSE ty.typname END AS base_type,
                   CASE WHEN ty.typtype = 'd' THEN bt.typcategory ELSE ty.typcategory END::text AS type_category,
                   a.attnotnull, a.attidentity::text AS attidentity, a.attgenerated::text AS attgenerated,
                   pg_get_expr(ad.adbin, ad.adrelid) AS default_definition,
                   CASE WHEN a.attcollation <> ty.typcollation THEN co.collname END AS collation_name,
                   col_description(a.attrelid, a.attnum) AS description
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            JOIN pg_type ty ON ty.oid = a.atttypid
            LEFT JOIN pg_type bt ON bt.oid = ty.typbasetype
            LEFT JOIN pg_attrdef ad ON ad.adrelid = a.attrelid AND ad.adnum = a.attnum
            LEFT JOIN pg_collation co ON co.oid = a.attcollation
            WHERE a.attnum > 0 AND NOT a.attisdropped AND {TableFilter}
            ORDER BY c.oid, a.attnum
            """;

        public const string Constraints = $"""
            SELECT con.oid::bigint::text AS oid, c.oid::bigint::text AS table_oid, con.conname AS name, con.contype::text AS contype,
                   pg_get_constraintdef(con.oid, true) AS definition,
                   ARRAY(SELECT att.attname::text FROM unnest(con.conkey) WITH ORDINALITY k(attnum, ord)
                         JOIN pg_attribute att ON att.attrelid = con.conrelid AND att.attnum = k.attnum ORDER BY k.ord) AS columns,
                   fn.nspname AS ref_schema, fc.relname AS ref_table,
                   ARRAY(SELECT att.attname::text FROM unnest(con.confkey) WITH ORDINALITY k(attnum, ord)
                         JOIN pg_attribute att ON att.attrelid = con.confrelid AND att.attnum = k.attnum ORDER BY k.ord) AS ref_columns,
                   con.confdeltype::text AS confdeltype, con.confupdtype::text AS confupdtype, con.convalidated,
                   obj_description(con.oid, 'pg_constraint') AS description
            FROM pg_constraint con
            JOIN pg_class c ON c.oid = con.conrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_class fc ON fc.oid = con.confrelid
            LEFT JOIN pg_namespace fn ON fn.oid = fc.relnamespace
            WHERE con.contype IN ('p', 'u', 'f', 'c') AND {TableFilter}
            ORDER BY c.oid, con.conname
            """;

        public const string Indexes = $"""
            SELECT c.oid::bigint::text AS table_oid, ic.relname AS name, am.amname AS method,
                   i.indisunique AS is_unique, i.indisprimary AS is_primary, i.indisvalid AS is_valid,
                   EXISTS (SELECT 1 FROM pg_constraint uc WHERE uc.conindid = i.indexrelid AND uc.contype = 'u') AS is_unique_constraint,
                   pg_get_expr(i.indpred, i.indrelid) AS predicate,
                   pg_get_indexdef(i.indexrelid) AS definition,
                   ARRAY(SELECT pg_get_indexdef(i.indexrelid, k, true) FROM generate_series(1, i.indnkeyatts::int) k ORDER BY k) AS key_columns,
                   ARRAY(SELECT (i.indoption[k - 1] & 1) = 1 FROM generate_series(1, i.indnkeyatts::int) k ORDER BY k) AS key_desc,
                   ARRAY(SELECT pg_get_indexdef(i.indexrelid, k, true) FROM generate_series(i.indnkeyatts::int + 1, i.indnatts::int) k ORDER BY k) AS included_columns,
                   obj_description(i.indexrelid, 'pg_class') AS description
            FROM pg_index i
            JOIN pg_class ic ON ic.oid = i.indexrelid
            JOIN pg_am am ON am.oid = ic.relam
            JOIN pg_class c ON c.oid = i.indrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE {TableFilter}
            ORDER BY c.oid, ic.relname
            """;

        public const string Triggers = $"""
            SELECT c.oid::bigint::text AS table_oid, tg.tgname AS name, tg.tgtype::int AS tgtype, tg.tgenabled::text AS tgenabled,
                   {"{definition}"} AS definition,
                   obj_description(tg.oid, 'pg_trigger') AS description
            FROM pg_trigger tg
            JOIN pg_class c ON c.oid = tg.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE NOT tg.tgisinternal AND {TableFilter}
            ORDER BY c.oid, tg.tgname
            """;

        // Views/materialized views (via rewrite rules) and SQL-standard routine bodies (PG14+) that depend on a table.
        public const string Dependencies = """
            SELECT d.refobjid::bigint::text AS table_oid, vn.nspname AS schema_name, v.relname AS name,
                   CASE v.relkind WHEN 'm' THEN 'MATERIALIZED_VIEW' ELSE 'VIEW' END AS type,
                   ARRAY_REMOVE(ARRAY_AGG(att.attname::text), NULL) AS columns
            FROM pg_depend d
            JOIN pg_rewrite rw ON rw.oid = d.objid
            JOIN pg_class v ON v.oid = rw.ev_class
            JOIN pg_namespace vn ON vn.oid = v.relnamespace
            LEFT JOIN pg_attribute att ON att.attrelid = d.refobjid AND att.attnum = d.refobjsubid AND d.refobjsubid > 0
            WHERE d.classid = 'pg_rewrite'::regclass AND d.refclassid = 'pg_class'::regclass AND v.oid <> d.refobjid
            GROUP BY d.refobjid, vn.nspname, v.relname, v.relkind
            UNION ALL
            SELECT d.refobjid::bigint::text, pn.nspname, p.proname,
                   CASE p.prokind WHEN 'p' THEN 'PROCEDURE' ELSE 'FUNCTION' END,
                   ARRAY_REMOVE(ARRAY_AGG(att.attname::text), NULL)
            FROM pg_depend d
            JOIN pg_proc p ON p.oid = d.objid
            JOIN pg_namespace pn ON pn.oid = p.pronamespace
            LEFT JOIN pg_attribute att ON att.attrelid = d.refobjid AND att.attnum = d.refobjsubid AND d.refobjsubid > 0
            WHERE d.classid = 'pg_proc'::regclass AND d.refclassid = 'pg_class'::regclass
            GROUP BY d.refobjid, pn.nspname, p.proname, p.prokind
            """;

        public const string Modules = """
            SELECT n.nspname AS schema_name, c.relname AS name,
                   CASE c.relkind WHEN 'm' THEN 'MATERIALIZED_VIEW' ELSE 'VIEW' END AS type,
                   obj_description(c.oid, 'pg_class') AS description
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('v', 'm') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
              AND NOT EXISTS (SELECT 1 FROM pg_depend ext WHERE ext.objid = c.oid AND ext.deptype = 'e')
            UNION ALL
            SELECT n.nspname, p.proname, CASE p.prokind WHEN 'p' THEN 'PROCEDURE' ELSE 'FUNCTION' END,
                   obj_description(p.oid, 'pg_proc')
            FROM pg_proc p
            JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE p.prokind IN ('f', 'p') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
              AND NOT EXISTS (SELECT 1 FROM pg_depend ext WHERE ext.objid = p.oid AND ext.deptype = 'e')
            ORDER BY 1, 2
            """;
    }
}
