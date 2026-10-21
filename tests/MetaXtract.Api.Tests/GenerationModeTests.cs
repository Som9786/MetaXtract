using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Documentation;
using MetaXtract.Api.Sanitization;
using MetaXtract.Api.Storage;
using Xunit;

namespace MetaXtract.Api.Tests;

/// <summary>Schema-only and sanitization switches (configured and per-run), run end to end against a fake database.</summary>
public sealed class GenerationModeTests : IDisposable
{
    private const string Email = "jane.doe@example.com";
    private const string Notes = "Call back on jane.doe@example.com";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "metaxtract-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeProvider _provider = new();

    private string Output => Path.Combine(_root, "out");

    private DocumentationGenerator Generator(bool schemaOnly = false, bool sanitize = true)
    {
        var database = Options.Create(new DatabaseOptions
        {
            ConnectionStrings = new(StringComparer.OrdinalIgnoreCase) { ["SqlServer"] = "Server=test;Database=TestDb" },
        });
        var documentation = Options.Create(new DocumentationOptions { OutputDirectory = Output, SchemaOnly = schemaOnly });
        var sanitization = Options.Create(new SanitizationOptions { Enabled = sanitize, MaskingKey = "test-key" });
        var store = new DocumentStore(documentation, database, new TestEnvironment(_root), NullLogger<DocumentStore>.Instance);
        return new DocumentationGenerator(new FakeFactory(_provider), store, new SensitiveColumnClassifier(sanitization),
            new ValueSanitizer(sanitization, NullLogger<ValueSanitizer>.Instance), database, Options.Create(new SamplingOptions()),
            documentation, sanitization, NullLogger<DocumentationGenerator>.Instance);
    }

    private JsonElement ReadJson(string file) => JsonDocument.Parse(File.ReadAllText(Path.Combine(Output, file))).RootElement;

    private static JsonElement Column(JsonElement dataDoc, string name) =>
        dataDoc.GetProperty("sanitization").GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("column").GetString() == name);

    [Fact]
    public async Task Default_run_masks_sensitive_columns_and_scrubs_free_text()
    {
        var result = await Generator().GenerateAsync(CancellationToken.None);

        Assert.False(result.SchemaOnly);
        Assert.True(result.Sanitized);
        var data = ReadJson("dbo.Customers.data.json");
        var row = data.GetProperty("rows")[0];
        Assert.StartsWith("[MASKED:ContactEmail:", row.GetProperty("Email").GetString());
        Assert.DoesNotContain(Email, row.GetProperty("Notes").GetString());
        Assert.True(data.GetProperty("sanitization").GetProperty("enabled").GetBoolean());
        Assert.Equal("masked", Column(data, "Email").GetProperty("action").GetString());
    }

    [Fact]
    public async Task Unsanitized_run_writes_values_as_read_but_still_flags_sensitive_columns()
    {
        var result = await Generator(sanitize: false).GenerateAsync(CancellationToken.None);

        Assert.False(result.Sanitized);
        var data = ReadJson("dbo.Customers.data.json");
        var row = data.GetProperty("rows")[0];
        Assert.Equal(Email, row.GetProperty("Email").GetString());
        Assert.Equal(Notes, row.GetProperty("Notes").GetString());
        Assert.False(data.GetProperty("sanitization").GetProperty("enabled").GetBoolean());

        var email = Column(data, "Email");
        Assert.Equal("notMasked", email.GetProperty("action").GetString());
        Assert.Equal("ContactEmail", email.GetProperty("category").GetString());

        // Credential columns are still never read.
        Assert.Equal("excluded", Column(data, "Password").GetProperty("action").GetString());
        Assert.False(row.TryGetProperty("Password", out _));
        Assert.DoesNotContain(_provider.SampledColumns, c => c == "Password");

        Assert.False(ReadJson("database.json").GetProperty("generation").GetProperty("settings").GetProperty("sanitized").GetBoolean());
    }

    [Fact]
    public async Task Schema_only_run_reads_no_table_data_and_omits_row_counts()
    {
        // A data file from an earlier full run must not survive next to the new schema file.
        await Generator().GenerateAsync(CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(Output, "dbo.Customers.data.json")));
        _provider.Reset();

        var result = await Generator(schemaOnly: true).GenerateAsync(CancellationToken.None);

        Assert.True(result.SchemaOnly);
        Assert.Equal(1, result.SchemaFilesWritten);
        Assert.Equal(0, result.DataFilesWritten);
        Assert.Equal(0, _provider.SampleCalls);
        Assert.Equal(0, _provider.ProfileCalls);
        Assert.False(_provider.CountRowsRequested);
        Assert.False(File.Exists(Path.Combine(Output, "dbo.Customers.data.json")));

        var table = ReadJson("dbo.Customers.json").GetProperty("table");
        Assert.Equal(JsonValueKind.Null, table.GetProperty("rowCount").ValueKind);
        Assert.Equal(TableInfo.OmittedRowCountSource, table.GetProperty("rowCountSource").GetString());

        var database = ReadJson("database.json");
        var entry = database.GetProperty("tables")[0];
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("rowCount").ValueKind);
        Assert.Equal("notExtracted", entry.GetProperty("dataFileStatus").GetString());
        Assert.Equal(JsonValueKind.Null, database.GetProperty("summary").GetProperty("totalRows").ValueKind);
        Assert.Equal(JsonValueKind.Null, database.GetProperty("summary").GetProperty("largestTables").ValueKind);
        Assert.True(database.GetProperty("generation").GetProperty("settings").GetProperty("schemaOnly").GetBoolean());
    }

    [Fact]
    public async Task Run_options_override_the_configuration()
    {
        var result = await Generator(schemaOnly: true, sanitize: true)
            .GenerateAsync(null, new GenerationRunOptions(SchemaOnly: false, Sanitize: false), CancellationToken.None);

        Assert.False(result.SchemaOnly);
        Assert.False(result.Sanitized);
        Assert.Equal(1, result.DataFilesWritten);
        Assert.Equal(Email, ReadJson("dbo.Customers.data.json").GetProperty("rows")[0].GetProperty("Email").GetString());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static ColumnInfo StringColumn(int ordinal, string name) => new()
    {
        Ordinal = ordinal, Name = name, DataType = "nvarchar", BaseType = "nvarchar", FullDataType = "nvarchar(200)",
        Category = TypeCategory.String, MaxLength = 200, IsNullable = true,
    };

    private sealed class FakeProvider : IDatabaseProvider
    {
        public DatabaseProviderType ProviderType => DatabaseProviderType.SqlServer;
        public int SampleCalls { get; private set; }
        public int ProfileCalls { get; private set; }
        public bool CountRowsRequested { get; private set; }
        public List<string> SampledColumns { get; } = [];

        public void Reset()
        {
            SampleCalls = ProfileCalls = 0;
            CountRowsRequested = false;
            SampledColumns.Clear();
        }

        public Task<CatalogSnapshot> ReadCatalogAsync(bool countRows, CancellationToken cancellationToken)
        {
            CountRowsRequested |= countRows;
            var table = new TableInfo { ObjectId = "1", Schema = "dbo", Name = "Customers", RowCount = 1, RowCountSource = "catalog:test" };
            table.Columns.AddRange([
                new ColumnInfo { Ordinal = 1, Name = "Id", DataType = "int", BaseType = "int", FullDataType = "int", Category = TypeCategory.Integer },
                StringColumn(2, "Email"),
                StringColumn(3, "Notes"),
                StringColumn(4, "Password"),
            ]);
            return Task.FromResult(new CatalogSnapshot
            {
                Database = new DatabaseInfo { Name = "TestDb", Provider = "SqlServer" },
                Schemas = [new SchemaInfo { Name = "dbo" }],
                Tables = [table],
            });
        }

        public Task<SampleResult> ReadSampleAsync(TableInfo table, SamplingPlan plan, IReadOnlyList<ColumnInfo> columns, CancellationToken cancellationToken)
        {
            SampleCalls++;
            SampledColumns.AddRange(columns.Select(c => c.Name));
            var values = new Dictionary<string, object?> { ["Id"] = 1, ["Email"] = Email, ["Notes"] = Notes, ["Password"] = "hunter2" };
            return Task.FromResult(new SampleResult
            {
                ColumnNames = columns.Select(c => c.Name).ToList(),
                Rows = [columns.Select(c => values[c.Name]).ToArray()],
            });
        }

        public Task<Dictionary<string, ColumnAggregate>> ReadProfileAsync(TableInfo table, IReadOnlyList<ColumnRequest> columns, CancellationToken cancellationToken)
        {
            ProfileCalls++;
            return Task.FromResult(new Dictionary<string, ColumnAggregate>());
        }
    }

    private sealed class FakeFactory(IDatabaseProvider provider) : IDatabaseProviderFactory
    {
        public IDatabaseProvider Create() => provider;
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "MetaXtract.Api";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
