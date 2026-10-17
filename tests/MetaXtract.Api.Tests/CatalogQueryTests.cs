using System.Reflection;
using MetaXtract.Api.Database;
using MetaXtract.Api.Database.PostgreSql;
using MetaXtract.Api.Database.SqlServer;

namespace MetaXtract.Api.Tests;

public class CatalogQueryTests
{
    public static TheoryData<string, string> CatalogQueries()
    {
        var data = new TheoryData<string, string>();
        foreach (var provider in new[] { typeof(SqlServerProvider), typeof(PostgreSqlProvider) })
        {
            var sql = provider.GetNestedType("Sql", BindingFlags.NonPublic)!;
            foreach (var field in sql.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral))
                data.Add($"{provider.Name}.{field.Name}", ((string)field.GetRawConstantValue()!).Replace("{definition}", "NULL"));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CatalogQueries))]
    public void Every_catalog_query_passes_the_read_only_guard(string name, string sql)
    {
        Assert.False(string.IsNullOrWhiteSpace(sql), name);
        ReadOnlySqlGuard.EnsureReadOnly(sql);
    }
}
