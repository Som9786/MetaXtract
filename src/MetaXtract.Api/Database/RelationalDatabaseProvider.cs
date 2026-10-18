using System.Data;
using System.Data.Common;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Database;

/// <summary>
/// Shared ADO.NET plumbing: every unit of work runs on its own connection inside a transaction
/// that is always rolled back, and every statement passes through <see cref="ReadOnlySqlGuard"/>.
/// </summary>
public abstract class RelationalDatabaseProvider(DatabaseOptions options, SamplingOptions sampling, ILogger logger) : IDatabaseProvider
{
    protected DatabaseOptions Options { get; } = options;
    protected ILogger Logger { get; } = logger;

    public abstract DatabaseProviderType ProviderType { get; }

    protected abstract DbConnection CreateConnection();
    protected abstract string Quote(string identifier);

    /// <summary>Expression used to read a column for sampling (truncates LOBs, summarizes binary, stringifies exotic types).</summary>
    protected abstract string SampleExpression(ColumnInfo column, string tableAlias);
    protected abstract string BuildSampleSql(TableInfo table, SamplingPlan plan, IReadOnlyList<ColumnInfo> columns);
    protected abstract string NullCountExpression(string expression);
    protected abstract string LengthExpression(string expression);
    protected abstract string TotalCountExpression { get; }

    public abstract Task<CatalogSnapshot> ReadCatalogAsync(bool countRows, CancellationToken cancellationToken);

    protected string QualifiedName(TableInfo table) => $"{Quote(table.Schema)}.{Quote(table.Name)}";

    protected string OrderByClause(SamplingPlan plan, string tableAlias, string descSuffix = "") =>
        string.Join(", ", plan.OrderBy.Select(o =>
            $"{tableAlias}.{Quote(o.Column)} {(o.Descending ? "DESC" + descSuffix : "ASC")}"));

    public async Task<SampleResult> ReadSampleAsync(TableInfo table, SamplingPlan plan, IReadOnlyList<ColumnInfo> columns, CancellationToken cancellationToken)
    {
        if (columns.Count == 0)
            return new SampleResult();

        var sql = BuildSampleSql(table, plan, columns);
        return await WithReadOnlyConnectionAsync(async (conn, tx) =>
        {
            var result = new SampleResult { ColumnNames = columns.Select(c => c.Name).ToList() };
            await using var cmd = CreateCommand(conn, tx, sql,
                ("@maxRows", plan.MaxRows), ("@step", plan.Step), ("@maxLen", MaxStringLength + 256));
            await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new object?[columns.Count];
                for (var i = 0; i < columns.Count; i++)
                    row[i] = await reader.IsDBNullAsync(i, cancellationToken) ? null : reader.GetValue(i);
                result.Rows.Add(row);
            }
            return result;
        }, cancellationToken);
    }

    public async Task<Dictionary<string, ColumnAggregate>> ReadProfileAsync(TableInfo table, IReadOnlyList<ColumnRequest> columns, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, ColumnAggregate>(StringComparer.OrdinalIgnoreCase);
        if (columns.Count == 0)
            return result;

        // One aggregate query per table; aliases are positional (p{i}_x) so column names never matter.
        var parts = new List<string> { $"{TotalCountExpression} AS p_total" };
        for (var i = 0; i < columns.Count; i++)
        {
            var (col, allowValues) = (columns[i].Column, columns[i].AllowValueStatistics);
            var q = $"t.{Quote(col.Name)}";
            parts.Add($"{NullCountExpression(q)} AS p{i}_n");
            if (!col.IsLargeObject && col.Category is not (TypeCategory.Binary or TypeCategory.RowVersion or TypeCategory.Boolean or TypeCategory.Other))
                parts.Add($"COUNT(DISTINCT {q}) AS p{i}_d");
            if (allowValues && col.Category is TypeCategory.Integer or TypeCategory.Decimal or TypeCategory.Float
                    or TypeCategory.Date or TypeCategory.DateTime or TypeCategory.Time)
            {
                parts.Add($"MIN({q}) AS p{i}_min");
                parts.Add($"MAX({q}) AS p{i}_max");
            }
            if (allowValues && col.Category == TypeCategory.String && !col.IsLargeObject)
            {
                parts.Add($"MIN({LengthExpression(q)}) AS p{i}_lmin");
                parts.Add($"MAX({LengthExpression(q)}) AS p{i}_lmax");
                parts.Add($"AVG(CAST({LengthExpression(q)} AS float)) AS p{i}_lavg");
            }
        }

        var sql = $"SELECT {string.Join(", ", parts)} FROM {QualifiedName(table)} AS t";
        return await WithReadOnlyConnectionAsync(async (conn, tx) =>
        {
            await using var cmd = CreateCommand(conn, tx, sql);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                return result;

            var ordinals = Enumerable.Range(0, reader.FieldCount)
                .ToDictionary(reader.GetName, i => i, StringComparer.OrdinalIgnoreCase);
            object? Get(string alias) => ordinals.TryGetValue(alias, out var o) && !reader.IsDBNull(o) ? reader.GetValue(o) : null;

            for (var i = 0; i < columns.Count; i++)
            {
                result[columns[i].Column.Name] = new ColumnAggregate
                {
                    NullCount = Convert.ToInt64(Get($"p{i}_n") ?? 0L),
                    DistinctCount = Get($"p{i}_d") is { } d ? Convert.ToInt64(d) : null,
                    Min = Get($"p{i}_min"),
                    Max = Get($"p{i}_max"),
                    MinLength = Get($"p{i}_lmin") is { } lmin ? Convert.ToInt64(lmin) : null,
                    MaxLength = Get($"p{i}_lmax") is { } lmax ? Convert.ToInt64(lmax) : null,
                    AvgLength = Get($"p{i}_lavg") is { } lavg ? Math.Round(Convert.ToDouble(lavg), 2) : null,
                };
            }
            return result;
        }, cancellationToken);
    }

    protected int MaxStringLength => Math.Max(16, sampling.MaxStringLength);

    protected async Task<long> CountRowsAsync(DbConnection conn, DbTransaction tx, TableInfo table, CancellationToken ct)
    {
        await using var cmd = CreateCommand(conn, tx, $"SELECT {TotalCountExpression} FROM {QualifiedName(table)} AS t");
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    protected async Task<T> WithReadOnlyConnectionAsync<T>(Func<DbConnection, DbTransaction, Task<T>> work, CancellationToken ct)
    {
        await using var conn = CreateConnection();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            return await work(conn, tx);
        }
        finally
        {
            // Nothing is ever written, but rolling back guarantees no change can persist.
            try { await tx.RollbackAsync(CancellationToken.None); }
            catch (Exception ex) { Logger.LogDebug(ex, "Rollback of read-only transaction failed"); }
        }
    }

    protected DbCommand CreateCommand(DbConnection conn, DbTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        ReadOnlySqlGuard.EnsureReadOnly(sql);
        var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.CommandTimeout = Options.CommandTimeoutSeconds;
        foreach (var (name, value) in parameters)
        {
            if (!sql.Contains(name, StringComparison.Ordinal))
                continue;
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
        return cmd;
    }

    protected async Task<List<T>> QueryAsync<T>(DbConnection conn, DbTransaction tx, string sql, Func<DbDataReader, T> map,
        CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var cmd = CreateCommand(conn, tx, sql, parameters);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await reader.ReadAsync(ct))
            list.Add(map(reader));
        return list;
    }

    /// <summary>Runs an optional catalog query; failures (e.g. feature missing on older versions) become warnings.</summary>
    protected async Task<List<T>> TryQueryAsync<T>(DbConnection conn, DbTransaction tx, string sql, Func<DbDataReader, T> map,
        List<string> warnings, string feature, CancellationToken ct)
    {
        try
        {
            return await QueryAsync(conn, tx, sql, map, ct);
        }
        catch (DbException ex)
        {
            Logger.LogWarning(ex, "Optional catalog query for {Feature} failed", feature);
            warnings.Add($"{feature} unavailable: {ex.Message}");
            return [];
        }
    }
}

internal static class DataReaderExtensions
{
    public static string Str(this DbDataReader r, string name) => Convert.ToString(r[name]) ?? "";
    public static string? StrOrNull(this DbDataReader r, string name) => r[name] is DBNull ? null : Convert.ToString(r[name]);
    public static int Int(this DbDataReader r, string name) => Convert.ToInt32(r[name]);
    public static int? IntOrNull(this DbDataReader r, string name) => r[name] is DBNull ? null : Convert.ToInt32(r[name]);
    public static long Long(this DbDataReader r, string name) => r[name] is DBNull ? 0 : Convert.ToInt64(r[name]);
    public static bool Bool(this DbDataReader r, string name) => r[name] is not DBNull && Convert.ToBoolean(r[name]);
    public static DateTime? DateOrNull(this DbDataReader r, string name) => r[name] is DBNull ? null : Convert.ToDateTime(r[name]);
    public static string[] StrArray(this DbDataReader r, string name) => r[name] is string[] a ? a : [];
}
