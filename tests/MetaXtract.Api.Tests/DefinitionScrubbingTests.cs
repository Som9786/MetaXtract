using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Documentation;
using MetaXtract.Api.Sanitization;

namespace MetaXtract.Api.Tests;

/// <summary>Descriptions and SQL text read from the catalog are scrubbed before they reach the table JSON.</summary>
public class DefinitionScrubbingTests
{
    private static readonly ValueSanitizer Sanitizer =
        new(Options.Create(new SanitizationOptions { MaskingKey = "test-key" }), NullLogger<ValueSanitizer>.Instance);

    private static TableDocument Build(TableInfo table, Func<string, string>? scrub)
    {
        var classifier = new SensitiveColumnClassifier(Options.Create(new SanitizationOptions()));
        var snapshot = new CatalogSnapshot { Database = new DatabaseInfo { Name = "Sales", Provider = "SqlServer" }, Tables = [table] };
        var meta = new DocumentMeta
        {
            DocumentType = DocumentTypes.Table,
            GeneratedAtUtc = DateTime.UtcNow,
            GenerationRunId = "test",
            Generator = new GeneratorInfo("MetaXtract", "1.0.0"),
            Source = new SourceInfo("SqlServer", null, "Sales", null),
        };
        return DocumentBuilder.BuildTable(meta, snapshot, table, new Dictionary<string, TableInfo> { [table.FullName] = table }, [],
            table.Columns.ToDictionary(c => c.Name, c => classifier.Classify(table, c), StringComparer.OrdinalIgnoreCase), scrub);
    }

    private static TableInfo Orders() => new()
    {
        ObjectId = "1",
        Schema = "dbo",
        Name = "Orders",
        Description = "Owner: jane.doe@example.com",
        ExtendedProperties = { ["Contact"] = "support@example.com" },
        Columns =
        [
            new ColumnInfo
            {
                Ordinal = 1, Name = "ContactEmail", DataType = "nvarchar", BaseType = "nvarchar", FullDataType = "nvarchar(200)",
                Category = TypeCategory.String, DefaultConstraintName = "DF_Orders_Contact",
                DefaultDefinition = "('orders@example.com')", Description = "Falls back to orders@example.com",
            },
            new ColumnInfo
            {
                Ordinal = 2, Name = "Token", DataType = "nvarchar", BaseType = "nvarchar", FullDataType = "nvarchar(100)",
                Category = TypeCategory.String, IsComputed = true, ComputedDefinition = "(concat('api_key=sk_live_123456', [Id]))",
            },
        ],
        CheckConstraints = [new CheckConstraintInfo { Name = "CK_Orders_Email", Definition = "([ContactEmail]<>'blocked@example.com')" }],
        Triggers =
        [
            new TriggerInfo
            {
                Name = "TR_Orders_Audit", Timing = "AFTER",
                Definition = "CREATE TRIGGER TR_Orders_Audit ON dbo.Orders AFTER INSERT AS EXEC dbo.Notify 'ops@example.com', 'password=Hunter2!'",
            },
        ],
    };

    [Fact]
    public void Default_computed_check_and_trigger_text_is_scrubbed()
    {
        var doc = Build(Orders(), text => Sanitizer.Scrub(text, out _));

        var contact = doc.Columns.Single(c => c.Name == "ContactEmail");
        Assert.Equal("('[REDACTED:Email]')", contact.Default!.Definition);
        Assert.Equal("Falls back to [REDACTED:Email]", contact.Description);
        Assert.Equal("('[REDACTED:Email]')", doc.DefaultConstraints.Single().Definition);
        Assert.Contains("api_key=[REDACTED:Secret]", doc.Columns.Single(c => c.Name == "Token").ComputedDefinition);
        Assert.Equal("([ContactEmail]<>'[REDACTED:Email]')", doc.CheckConstraints.Single().Definition);

        var trigger = doc.Triggers.Single().Definition!;
        Assert.DoesNotContain("ops@example.com", trigger);
        Assert.DoesNotContain("Hunter2", trigger);
        Assert.Contains("[REDACTED:Email]", trigger);
        Assert.Contains("password=[REDACTED:Secret]", trigger);
    }

    [Fact]
    public void Descriptions_and_extended_properties_are_scrubbed()
    {
        var doc = Build(Orders(), text => Sanitizer.Scrub(text, out _));

        Assert.Equal("Owner: [REDACTED:Email]", doc.Table.Description);
        Assert.Equal("[REDACTED:Email]", doc.Table.ExtendedProperties["Contact"]);
    }

    [Fact]
    public void Without_a_scrubber_the_text_is_kept_as_read() =>
        Assert.Equal("('orders@example.com')", Build(Orders(), null).Columns[0].Default!.Definition);
}
