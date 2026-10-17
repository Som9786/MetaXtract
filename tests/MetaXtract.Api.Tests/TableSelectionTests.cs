using MetaXtract.Api.Database;
using MetaXtract.Api.Documentation;
using Xunit;

namespace MetaXtract.Api.Tests;

public class TableSelectionTests
{
    private static readonly List<TableInfo> Available =
    [
        new() { ObjectId = "1", Schema = "dbo", Name = "Customers" },
        new() { ObjectId = "2", Schema = "dbo", Name = "Orders" },
        new() { ObjectId = "3", Schema = "sales", Name = "Orders" },
        new() { ObjectId = "4", Schema = "sales", Name = "Invoices" },
    ];

    private static List<string> Resolve(params string[] names) =>
        DocumentationGenerator.ResolveSelection(Available, names).Select(t => t.FullName).ToList();

    [Fact]
    public void Full_names_match_case_insensitively() =>
        Assert.Equal(["dbo.Customers", "sales.Orders"], Resolve("DBO.customers", "sales.orders"));

    [Fact]
    public void A_bare_table_name_matches_when_only_one_schema_has_it() =>
        Assert.Equal(["sales.Invoices", "dbo.Customers"], Resolve("Invoices", "customers"));

    [Theory]
    [InlineData("[dbo].[Orders]")]
    [InlineData("\"dbo\".\"Orders\"")]
    [InlineData("  dbo.Orders  ")]
    public void Bracketed_quoted_and_padded_names_are_accepted(string name) =>
        Assert.Equal(["dbo.Orders"], Resolve(name));

    [Fact]
    public void Duplicates_and_blanks_are_ignored() =>
        Assert.Equal(["dbo.Customers"], Resolve("dbo.Customers", "", "  ", "DBO.CUSTOMERS", "Customers"));

    [Fact]
    public void Ambiguous_and_unknown_names_are_all_reported_and_nothing_is_returned()
    {
        var ex = Assert.Throws<TableSelectionException>(() => Resolve("Orders", "dbo.Missing", "dbo.Customers"));

        Assert.Equal(2, ex.Problems.Count);
        Assert.Contains(ex.Problems, p => p.Contains("'Orders' is ambiguous") && p.Contains("dbo.Orders") && p.Contains("sales.Orders"));
        Assert.Contains(ex.Problems, p => p.Contains("'dbo.Missing' was not found"));
    }

    [Fact]
    public void Tables_outside_the_available_set_are_unknown() =>
        Assert.Throws<TableSelectionException>(() => DocumentationGenerator.ResolveSelection(Available.Take(1), ["dbo.Orders"]));
}
