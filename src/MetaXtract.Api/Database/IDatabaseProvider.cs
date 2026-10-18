using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Database;

/// <summary>
/// Adapter for one database engine. Implementations must only issue read-only, parameterized
/// queries against catalog views and user tables.
/// </summary>
public interface IDatabaseProvider
{
    DatabaseProviderType ProviderType { get; }

    /// <summary>Reads schemas, tables, columns, keys, indexes, constraints, triggers and dependencies.</summary>
    /// <param name="countRows">
    /// True for a generation run: exact COUNT(*) where the provider uses it (Database:ExactRowCounts, small or
    /// never-analyzed PostgreSQL tables). False for a quick table list: catalog counts / estimates only.
    /// </param>
    /// <param name="cancellationToken">Cancels the catalog read.</param>
    Task<CatalogSnapshot> ReadCatalogAsync(bool countRows, CancellationToken cancellationToken);

    /// <summary>Reads up to <see cref="SamplingPlan.MaxRows"/> rows of the given columns.</summary>
    Task<SampleResult> ReadSampleAsync(TableInfo table, SamplingPlan plan, IReadOnlyList<ColumnInfo> columns, CancellationToken cancellationToken);

    /// <summary>Computes full-table aggregate statistics for the given columns.</summary>
    Task<Dictionary<string, ColumnAggregate>> ReadProfileAsync(TableInfo table, IReadOnlyList<ColumnRequest> columns, CancellationToken cancellationToken);
}

public interface IDatabaseProviderFactory
{
    IDatabaseProvider Create();
}

public sealed class DatabaseProviderFactory(IServiceProvider services, Microsoft.Extensions.Options.IOptions<DatabaseOptions> options)
    : IDatabaseProviderFactory
{
    public IDatabaseProvider Create() => options.Value.Provider switch
    {
        DatabaseProviderType.SqlServer => ActivatorUtilities.CreateInstance<SqlServer.SqlServerProvider>(services),
        DatabaseProviderType.PostgreSql => ActivatorUtilities.CreateInstance<PostgreSql.PostgreSqlProvider>(services),
        var other => throw new NotSupportedException($"Database provider '{other}' is not supported.")
    };
}
