using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Sanitization;

namespace MetaXtract.Api.Tests;

public class SensitiveColumnClassifierTests
{
    private static ColumnSensitivity Classify(string column, TypeCategory category = TypeCategory.String,
        string table = "Orders", SanitizationOptions? options = null)
    {
        var classifier = new SensitiveColumnClassifier(Options.Create(options ?? new SanitizationOptions()));
        var t = new TableInfo { ObjectId = "1", Schema = "dbo", Name = table };
        var c = new ColumnInfo { Ordinal = 1, Name = column, DataType = "x", BaseType = "x", FullDataType = "x", Category = category };
        return classifier.Classify(t, c);
    }

    [Theory]
    [InlineData("PasswordHash")]
    [InlineData("password_salt")]
    [InlineData("ApiKey")]
    [InlineData("RefreshToken")]
    [InlineData("SecurityStamp")]
    [InlineData("ClientSecret")]
    public void Credentials_are_excluded(string column)
    {
        var s = Classify(column);
        Assert.Equal(SensitivityCategory.Credential, s.Category);
        Assert.Equal(ColumnAction.Exclude, s.Action);
    }

    [Theory]
    [InlineData("Email", SensitivityCategory.ContactEmail)]
    [InlineData("EMailAddress", SensitivityCategory.ContactEmail)]
    [InlineData("MobilePhone", SensitivityCategory.ContactPhone)]
    [InlineData("FirstName", SensitivityCategory.PersonName)]
    [InlineData("CustomerName", SensitivityCategory.PersonName)]
    [InlineData("SSN", SensitivityCategory.GovernmentId)]
    [InlineData("CreditCardNumber", SensitivityCategory.Financial)]
    [InlineData("AddressLine1", SensitivityCategory.PostalAddress)]
    [InlineData("IPAddress", SensitivityCategory.NetworkIdentifier)]
    public void Pii_is_masked(string column, SensitivityCategory expected)
    {
        var s = Classify(column);
        Assert.Equal(expected, s.Category);
        Assert.Equal(ColumnAction.Mask, s.Action);
    }

    [Theory]
    [InlineData("ProductName", TypeCategory.String)]
    [InlineData("City", TypeCategory.String)]
    [InlineData("OrderStatus", TypeCategory.String)]
    [InlineData("EmailVerified", TypeCategory.String)]
    [InlineData("AddressId", TypeCategory.Integer)]
    [InlineData("CreatedDate", TypeCategory.DateTime)]
    [InlineData("IsPhoneConfirmed", TypeCategory.Boolean)]
    public void Ordinary_columns_are_included(string column, TypeCategory category) =>
        Assert.Equal(ColumnAction.Include, Classify(column, category).Action);

    [Fact]
    public void Date_of_birth_is_masked() =>
        Assert.Equal(SensitivityCategory.DateOfBirth, Classify("BirthDate", TypeCategory.Date).Category);

    [Fact]
    public void Bare_name_is_person_name_only_in_person_tables()
    {
        Assert.Equal(ColumnAction.Mask, Classify("Name", table: "Employees").Action);
        Assert.Equal(ColumnAction.Include, Classify("Name", table: "Products").Action);
    }

    [Fact]
    public void Allow_list_cannot_unmask_credentials()
    {
        var options = new SanitizationOptions { AllowColumns = ["*"] };
        Assert.Equal(ColumnAction.Exclude, Classify("PasswordHash", options: options).Action);
        Assert.Equal(ColumnAction.Include, Classify("Email", options: options).Action);
    }

    [Fact]
    public void Configured_patterns_take_precedence()
    {
        var options = new SanitizationOptions { ExcludeColumns = ["dbo.Orders.Notes"], MaskColumns = ["*.Comment*"] };
        Assert.Equal(ColumnAction.Exclude, Classify("Notes", options: options).Action);
        Assert.Equal(ColumnAction.Mask, Classify("CommentText", options: options).Action);
    }
}

public class ValueSanitizerTests
{
    private static ValueSanitizer Create(string? key = "test-key") =>
        new(Options.Create(new SanitizationOptions { MaskingKey = key }), NullLogger<ValueSanitizer>.Instance);

    [Fact]
    public void Mask_is_deterministic_and_hides_value()
    {
        var sanitizer = Create();
        var a = sanitizer.Mask(SensitivityCategory.ContactEmail, "john@example.com");
        var b = sanitizer.Mask(SensitivityCategory.ContactEmail, "JOHN@example.com ");
        Assert.Equal(a, b);
        Assert.DoesNotContain("john", a, StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith("[MASKED:ContactEmail:", a);
        Assert.NotEqual(a, Create("other-key").Mask(SensitivityCategory.ContactEmail, "john@example.com"));
    }

    [Theory]
    [InlineData("Contact jane.doe@corp.com today", "jane.doe@corp.com")]
    [InlineData("Call +91 98765 43210 please", "98765")]
    [InlineData("Call (555) 123-4567", "123-4567")]
    [InlineData("Card 4111 1111 1111 1111 used", "4111")]
    [InlineData("SSN 123-45-6789", "123-45-6789")]
    [InlineData("from 192.168.10.20", "192.168.10.20")]
    [InlineData("Server=x;Password=Sup3rS3cret;", "Sup3rS3cret")]
    public void Scrub_redacts_embedded_pii(string input, string leaked)
    {
        var result = Create().Scrub(input, out var count);
        Assert.DoesNotContain(leaked, result);
        Assert.True(count > 0);
    }

    [Theory]
    [InlineData("Order shipped on 2026-10-17")]
    [InlineData("SKU ABC-12345 qty 4")]
    [InlineData("Total 1,234.56")]
    public void Scrub_keeps_ordinary_text(string input) =>
        Assert.Equal(input, Create().Scrub(input, out _));

    [Fact]
    public void Normalize_makes_values_json_safe()
    {
        Assert.Equal("NaN", ValueSanitizer.Normalize(double.NaN));
        Assert.Equal("[BINARY:3 bytes]", ValueSanitizer.Normalize(new byte[3]));
        Assert.Null(ValueSanitizer.Normalize(DBNull.Value));
    }
}

public class ReadOnlySqlGuardTests
{
    [Theory]
    [InlineData("SELECT [Update], [Delete] FROM dbo.[Insert] AS t")]
    [InlineData("WITH s AS (SELECT 1 AS x) SELECT x FROM s")]
    [InlineData("SELECT OBJECTPROPERTY(1, 'ExecIsUpdateTrigger') FROM sys.objects; ")]
    public void Allows_read_only_queries(string sql) => ReadOnlySqlGuard.EnsureReadOnly(sql);

    [Theory]
    [InlineData("DELETE FROM dbo.Orders")]
    [InlineData("SELECT 1; DROP TABLE dbo.Orders")]
    [InlineData("SELECT * INTO dbo.Copy FROM dbo.Orders")]
    [InlineData("WITH x AS (SELECT 1 AS a) UPDATE dbo.T SET a = 1")]
    [InlineData("SELECT 1 /* */ ; EXEC sp_who")]
    public void Rejects_writes(string sql) =>
        Assert.Throws<InvalidOperationException>(() => ReadOnlySqlGuard.EnsureReadOnly(sql));
}
