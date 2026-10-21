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

        // The structure file says the same as the data file, and the table index carries the flag per table.
        var schemaColumn = ReadJson("dbo.Customers.json").GetProperty("columns").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Email");
        Assert.Equal("notMasked", schemaColumn.GetProperty("sensitivity").GetProperty("sampleHandling").GetString());
        Assert.False(ReadJson("database.json").GetProperty("tables")[0].GetProperty("sanitized").GetBoolean());
    }

    [Fact]
    public async Task Tables_kept_by_a_partial_run_keep_their_own_sanitized_flag()
    {
        await Generator(sanitize: false).GenerateAsync(CancellationToken.None);
        await Generator().GenerateAsync(["dbo.Orders"], CancellationToken.None);

        var database = ReadJson("database.json");
        Assert.True(database.GetProperty("generation").GetProperty("settings").GetProperty("sanitized").GetBoolean());
        var tables = database.GetProperty("tables").EnumerateArray().ToDictionary(t => t.GetProperty("fullName").GetString()!);
        Assert.False(tables["dbo.Customers"].GetProperty("sanitized").GetBoolean());
        Assert.True(tables["dbo.Orders"].GetProperty("sanitized").GetBoolean());
    }

    [Fact]
    public async Task Summary_row_figures_are_null_when_a_listed_table_has_no_row_count()
    {
        await Generator().GenerateAsync(CancellationToken.None);
        await Generator(schemaOnly: true).GenerateAsync(["dbo.Orders"], CancellationToken.None);
        Assert.Equal(JsonValueKind.Null, ReadJson("database.json").GetProperty("summary").GetProperty("totalRows").ValueKind);

        // And the other way round: a full partial run while another table is still from a schema-only run.
        await Generator().GenerateAsync(["dbo.Customers"], CancellationToken.None);
        Assert.Equal(JsonValueKind.Null, ReadJson("database.json").GetProperty("summary").GetProperty("totalRows").ValueKind);

        await Generator().GenerateAsync(CancellationToken.None);
        Assert.Equal(2, ReadJson("database.json").GetProperty("summary").GetProperty("totalRows").GetInt64());
    }

    [Fact]
    public async Task Schema_only_run_keeps_the_data_file_when_the_schema_file_cannot_be_written()
    {
        await Generator().GenerateAsync(CancellationToken.None);
        // A folder in place of the schema file makes writing it fail.
        File.Delete(Path.Combine(Output, "dbo.Customers.json"));
        Directory.CreateDirectory(Path.Combine(Output, "dbo.Customers.json"));

        var result = await Generator(schemaOnly: true).GenerateAsync(CancellationToken.None);

        Assert.Contains(result.Errors, e => e.Table == "dbo.Customers" && e.Stage == "schema");
        Assert.True(File.Exists(Path.Combine(Output, "dbo.Customers.data.json")));
        Assert.False(File.Exists(Path.Combine(Output, "dbo.Orders.data.json")));
    }

    [Fact]
    public async Task Delete_all_removes_listed_files_and_empty_folders_but_keeps_hidden_and_temp_files()
    {
        await Generator().GenerateAsync(CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(Output, "generated", "tables"));
        File.WriteAllText(Path.Combine(Output, "generated", "tables", "notes.md"), "# notes");
        Directory.CreateDirectory(Path.Combine(Output, ".hidden"));
        File.WriteAllText(Path.Combine(Output, ".hidden", "keep.json"), "{}");
        File.WriteAllText(Path.Combine(Output, ".dbo.Orders.json.tmp"), "{}");

        var result = await Generator().DeleteAllFilesAsync(CancellationToken.None);

        Assert.Equal(6, result.Deleted); // database.json, 2 schema files, 2 data files, notes.md
        Assert.Empty(result.Failed);
        Assert.False(File.Exists(Path.Combine(Output, "database.json")));
        Assert.False(Directory.Exists(Path.Combine(Output, "generated")));
        Assert.True(File.Exists(Path.Combine(Output, ".hidden", "keep.json")));
        Assert.True(File.Exists(Path.Combine(Output, ".dbo.Orders.json.tmp")));
        Assert.True(Directory.Exists(Output));
    }

    [Fact]
    public void Delete_files_under_ignores_paths_outside_the_folder()
    {
        Directory.CreateDirectory(Output);
        var outside = Path.Combine(_root, "outside.json");
        File.WriteAllText(outside, "{}");

        var result = DocumentStore.DeleteFilesUnder(Output, ["../outside.json", outside, ".hidden/x.json"], NullLogger.Instance);

        Assert.Equal(0, result.Deleted);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public async Task Schema_only_run_always_scrubs_free_text()
    {
        var result = await Generator(schemaOnly: true, sanitize: false).GenerateAsync(CancellationToken.None);

        Assert.True(result.Sanitized);
        Assert.DoesNotContain(Email, ReadJson("dbo.Customers.json").GetProperty("table").GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, ReadJson("database.json").GetProperty("tables")[0].GetProperty("sanitized").ValueKind);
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
        Assert.Equal(2, result.SchemaFilesWritten);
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
        Assert.Equal(2, result.DataFilesWritten);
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
            // The description is free text written even by a schema-only run.
            var table = new TableInfo { ObjectId = "1", Schema = "dbo", Name = "Customers", RowCount = 1, RowCountSource = "catalog:test", Description = Notes };
            var orders = new TableInfo { ObjectId = "2", Schema = "dbo", Name = "Orders", RowCount = 1, RowCountSource = "catalog:test" };
            orders.Columns.Add(new ColumnInfo { Ordinal = 1, Name = "Id", DataType = "int", BaseType = "int", FullDataType = "int", Category = TypeCategory.Integer });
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
                Tables = [table, orders],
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
