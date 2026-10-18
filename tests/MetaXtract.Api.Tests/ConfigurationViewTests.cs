using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Storage;
using Xunit;

namespace MetaXtract.Api.Tests;

public class ConnectionDescriptionTests
{
    private static DatabaseOptions Options(DatabaseProviderType provider, string connectionString) => new()
    {
        Provider = provider,
        ConnectionStrings = { [provider.ToString()] = connectionString },
    };

    [Fact]
    public void Sql_server_windows_auth_is_described()
    {
        var d = ConnectionDescription.Describe(Options(DatabaseProviderType.SqlServer,
            "Server=db01\\SQLEXPRESS;Database=Sales;Integrated Security=True;Encrypt=True;TrustServerCertificate=True"));

        Assert.Equal("db01\\SQLEXPRESS", d.Server);
        Assert.Equal("Sales", d.Database);
        Assert.Equal("Windows (integrated security)", d.Authentication);
        Assert.Null(d.UserName);
        Assert.Equal("Required", d.Encryption);
        Assert.True(d.TrustServerCertificate);
        Assert.True(d.ReadOnly);
        Assert.Equal("MetaXtract", d.ApplicationName);
        Assert.Null(d.Error);
    }

    [Theory]
    [InlineData(DatabaseProviderType.SqlServer, "Server=db;Database=Sales;User ID=reader;Password=Sup3rS3cret")]
    [InlineData(DatabaseProviderType.PostgreSql, "Host=db;Port=5433;Database=sales;Username=reader;Password=Sup3rS3cret")]
    public void Password_is_never_part_of_the_description(DatabaseProviderType provider, string connectionString)
    {
        var d = ConnectionDescription.Describe(Options(provider, connectionString));

        Assert.Equal("reader", d.UserName);
        Assert.DoesNotContain("Sup3rS3cret", JsonSerializer.Serialize(d));
    }

    [Fact]
    public void Password_from_options_is_never_part_of_the_description()
    {
        var options = Options(DatabaseProviderType.SqlServer, "Server=db;Database=Sales");
        options.Username = "reader";
        options.Password = "Sup3rS3cret";

        var d = ConnectionDescription.Describe(options);

        Assert.Equal("SQL Server login", d.Authentication);
        Assert.Equal("reader", d.UserName);
        Assert.DoesNotContain("Sup3rS3cret", JsonSerializer.Serialize(d));
    }

    [Fact]
    public void Postgres_host_port_and_ssl_are_described()
    {
        var d = ConnectionDescription.Describe(Options(DatabaseProviderType.PostgreSql,
            "Host=pg01;Port=5433;Database=sales;Username=reader;SSL Mode=Require"));

        Assert.Equal("pg01", d.Server);
        Assert.Equal(5433, d.Port);
        Assert.Equal("sales", d.Database);
        Assert.Equal("Require", d.Encryption);
    }

    [Theory]
    [InlineData("Server=db;Password=Sup3rS3cret;NotAKeyword=1")]
    [InlineData("")]
    public void Invalid_connection_string_reports_an_error_without_secrets(string connectionString)
    {
        var d = ConnectionDescription.Describe(Options(DatabaseProviderType.SqlServer, connectionString));

        Assert.NotNull(d.Error);
        Assert.Null(d.Server);
        Assert.DoesNotContain("Sup3rS3cret", JsonSerializer.Serialize(d));
    }
}

public sealed class DocumentStoreFileAccessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "metaxtract-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DocumentStore _store;

    public DocumentStoreFileAccessTests()
    {
        var output = Path.Combine(_root, "db");
        Directory.CreateDirectory(Path.Combine(output, "generated", "tables"));
        Directory.CreateDirectory(Path.Combine(output, ".hidden"));
        File.WriteAllText(Path.Combine(output, "database.json"), "{}");
        File.WriteAllText(Path.Combine(output, "generated", "tables", "dbo.Orders.md"), "# Orders");
        File.WriteAllText(Path.Combine(output, ".hidden", "secret.json"), "{}");
        File.WriteAllText(Path.Combine(output, ".dbo.Orders.json.tmp"), "{}");
        File.WriteAllText(Path.Combine(_root, "outside.json"), "{}");
        Directory.CreateDirectory(Path.Combine(_root, "db2"));
        File.WriteAllText(Path.Combine(_root, "db2", "sibling.json"), "{}");

        _store = new DocumentStore(Microsoft.Extensions.Options.Options.Create(new DocumentationOptions { OutputDirectory = "db" }),
            Microsoft.Extensions.Options.Options.Create(new DatabaseOptions()),
            new TestEnvironment(_root), NullLogger<DocumentStore>.Instance);
    }

    [Theory]
    [InlineData("database.json")]
    [InlineData("generated/tables/dbo.Orders.md")]
    public void Listed_files_resolve(string path)
    {
        Assert.NotNull(_store.GetListedFilePath(path));
        Assert.Contains(_store.ListFiles(), f => f.Path == path);
    }

    [Theory]
    [InlineData("../outside.json")]
    [InlineData("generated/../../outside.json")]
    [InlineData("..\\outside.json")]
    [InlineData("../db2/sibling.json")]
    [InlineData(".hidden/secret.json")]
    [InlineData(".dbo.Orders.json.tmp")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData("generated//tables/dbo.Orders.md")]
    [InlineData("missing.json")]
    [InlineData("")]
    public void Paths_outside_the_listing_are_rejected(string path) => Assert.Null(_store.GetListedFilePath(path));

    [Fact]
    public void Hidden_and_temp_files_are_not_listed() =>
        Assert.DoesNotContain(_store.ListFiles(), f => f.Path.Contains("secret") || f.Path.EndsWith(".tmp"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "MetaXtract.Api";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
