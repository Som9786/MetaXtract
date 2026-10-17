using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;

namespace MetaXtract.Api.Sanitization;

public enum SensitivityCategory
{
    None,
    Credential,
    PersonName,
    ContactEmail,
    ContactPhone,
    PostalAddress,
    DateOfBirth,
    GovernmentId,
    Financial,
    NetworkIdentifier,
    Location,
    Classified,
    Configured
}

public enum ColumnAction
{
    /// <summary>Values are included (free-text scrubbing still applies to strings).</summary>
    Include,
    /// <summary>Values are replaced by a keyed hash token; nulls stay null.</summary>
    Mask,
    /// <summary>The column is never read from the database.</summary>
    Exclude
}

public sealed record ColumnSensitivity(SensitivityCategory Category, ColumnAction Action, string Source, string? Reason)
{
    public static readonly ColumnSensitivity NotSensitive = new(SensitivityCategory.None, ColumnAction.Include, "none", null);
    public bool IsSensitive => Category != SensitivityCategory.None;
}

/// <summary>
/// Classifies columns as sensitive using (in priority order) configuration, SQL Server data
/// classification, and column-name heuristics. Errs on the side of masking.
/// </summary>
public sealed partial class SensitiveColumnClassifier(IOptions<SanitizationOptions> options)
{
    private readonly SanitizationOptions _options = options.Value;

    [GeneratedRegex(@"[A-Z]+(?=[A-Z][a-z])|[A-Z]?[a-z]+|[A-Z]+|\d+", RegexOptions.CultureInvariant)]
    private static partial Regex WordRegex();

    private static readonly HashSet<string> PersonTableWords =
    [
        "customer", "customers", "employee", "employees", "person", "persons", "people", "user", "users", "contact", "contacts",
        "member", "members", "client", "clients", "patient", "patients", "student", "students", "staff", "account", "accounts",
        "applicant", "applicants", "guest", "guests", "driver", "drivers", "owner", "owners", "subscriber", "subscribers"
    ];

    private static readonly HashSet<string> PersonNameQualifiers =
    [
        "first", "last", "middle", "full", "given", "family", "sur", "maiden", "nick", "display", "legal", "preferred",
        "customer", "contact", "employee", "person", "user", "member", "client", "patient", "student", "owner", "manager",
        "guardian", "parent", "spouse", "recipient", "sender", "holder", "cardholder", "beneficiary", "applicant", "driver",
        "father", "mother", "emergency", "account", "login", "signer", "buyer", "seller", "subscriber", "billing", "shipping"
    ];

    /// <summary>Trailing words that indicate metadata about a value rather than the value itself (e.g. EmailVerified, PhoneType).</summary>
    private static readonly HashSet<string> MetadataSuffixes =
    [
        "type", "types", "status", "count", "flag", "verified", "confirmed", "enabled", "format", "length", "expiry",
        "expires", "expiration", "attempts", "changed", "at", "date", "time", "on", "utc", "required", "allowed", "opt", "optin",
        "optout", "policy", "hint", "kind", "category", "provider", "algorithm", "version", "valid", "validated"
    ];

    public ColumnSensitivity Classify(TableInfo table, ColumnInfo column)
    {
        var path = $"{table.Schema}.{table.Name}.{column.Name}";

        if (Matches(_options.ExcludeColumns, path))
            return new(SensitivityCategory.Configured, ColumnAction.Exclude, "configuration", "Matched Sanitization:ExcludeColumns");
        if (Matches(_options.MaskColumns, path))
            return new(SensitivityCategory.Configured, ColumnAction.Mask, "configuration", "Matched Sanitization:MaskColumns");

        if (column.DataClassification is { } dc && !IsPublic(dc))
        {
            var credentials = $"{dc.InformationType} {dc.Label}".Contains("credential", StringComparison.OrdinalIgnoreCase)
                              || $"{dc.InformationType}".Contains("password", StringComparison.OrdinalIgnoreCase);
            return new(credentials ? SensitivityCategory.Credential : SensitivityCategory.Classified,
                credentials ? ColumnAction.Exclude : ColumnAction.Mask, "sql-data-classification",
                $"Label='{dc.Label}', InformationType='{dc.InformationType}', Rank='{dc.Rank}'");
        }

        var heuristic = ClassifyByName(table, column);
        if (heuristic.Category == SensitivityCategory.Credential)
            return heuristic; // credentials can never be allow-listed

        if (heuristic.IsSensitive && Matches(_options.AllowColumns, path))
            return ColumnSensitivity.NotSensitive with { Source = "configuration", Reason = "Matched Sanitization:AllowColumns" };

        return heuristic;
    }

    private static bool IsPublic(DataClassificationInfo dc) =>
        string.Equals(dc.Label, "Public", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(dc.InformationType);

    private static ColumnSensitivity ClassifyByName(TableInfo table, ColumnInfo column)
    {
        if (column.Category is TypeCategory.Boolean or TypeCategory.RowVersion)
            return ColumnSensitivity.NotSensitive;

        var words = Words(column.Name);
        if (words.Count == 0)
            return ColumnSensitivity.NotSensitive;
        var compact = string.Concat(words);
        var last = words[^1];
        var isTemporal = column.Category is TypeCategory.Date or TypeCategory.DateTime or TypeCategory.Time;

        // Dates are only sensitive as dates of birth.
        if (isTemporal)
        {
            return compact.Contains("birth") || words.Contains("dob") || compact.Contains("dateofbirth")
                ? Sensitive(SensitivityCategory.DateOfBirth, ColumnAction.Mask, "date of birth")
                : ColumnSensitivity.NotSensitive;
        }

        // "EmailVerified", "PhoneType", "AddressId" (non-string) describe a value but are not the value.
        if (MetadataSuffixes.Contains(last) && words.Count > 1)
            return ColumnSensitivity.NotSensitive;
        if (last is "id" or "guid" or "key" && column.Category != TypeCategory.String && !IsCredentialCompact(compact))
            return ColumnSensitivity.NotSensitive;

        if (IsCredentialCompact(compact) || words.Any(w => w is "pwd" or "passwd" or "pin" or "otp" or "cvv" or "cvc" or "salt" or "token" or "tokens"))
            return Sensitive(SensitivityCategory.Credential, ColumnAction.Exclude, "credential / secret");

        if (compact.Contains("email") || (words.Contains("mail") && words.Contains("e")))
            return Sensitive(SensitivityCategory.ContactEmail, ColumnAction.Mask, "email address");

        if (words.Any(w => w is "phone" or "telephone" or "mobile" or "cell" or "fax" or "tel" or "msisdn" or "whatsapp") || compact.Contains("phonenumber"))
            return Sensitive(SensitivityCategory.ContactPhone, ColumnAction.Mask, "phone number");

        if (words.Any(w => w is "ssn" or "sin" or "nin" or "passport" or "aadhaar" or "aadhar" or "pan" or "nric")
            || compact.Contains("socialsecurity") || compact.Contains("nationalid") || compact.Contains("taxid")
            || compact.Contains("taxnumber") || compact.Contains("driverlicen") || compact.Contains("driverslicen")
            || compact.Contains("drivinglicen") || compact.Contains("licensenumber") || compact.Contains("governmentid"))
            return Sensitive(SensitivityCategory.GovernmentId, ColumnAction.Mask, "government / national identifier");

        if (compact.Contains("creditcard") || compact.Contains("cardnumber") || compact.Contains("ccnumber")
            || words.Contains("iban") || words.Contains("swift") || compact.Contains("accountnumber")
            || compact.Contains("routingnumber") || compact.Contains("bankaccount") || compact.Contains("sortcode")
            || compact.Contains("cardholder"))
            return Sensitive(SensitivityCategory.Financial, ColumnAction.Mask, "financial account identifier");

        if (words.Contains("ip") || compact.Contains("ipaddress") || compact.Contains("macaddress") || words.Contains("imei")
            || compact.Contains("deviceid") || compact.Contains("useragent"))
            return Sensitive(SensitivityCategory.NetworkIdentifier, ColumnAction.Mask, "network / device identifier");

        if (words.Any(w => w is "street" or "address" or "addr" or "zip" or "zipcode" or "postcode")
            || compact.Contains("addressline") || compact.Contains("postalcode") || compact.Contains("housenumber"))
            return Sensitive(SensitivityCategory.PostalAddress, ColumnAction.Mask, "postal address");

        if (words.Any(w => w is "latitude" or "longitude" or "lat" or "lng" or "lon" or "gps" or "geolocation" or "coordinates")
            || column.Category == TypeCategory.Spatial)
            return Sensitive(SensitivityCategory.Location, ColumnAction.Mask, "geographic location");

        if (IsPersonName(table, words))
            return Sensitive(SensitivityCategory.PersonName, ColumnAction.Mask, "person name");

        if (compact is "username" or "userlogin" or "loginname" or "login" or "signinname" or "upn" or "userprincipalname")
            return Sensitive(SensitivityCategory.PersonName, ColumnAction.Mask, "user login name");

        return ColumnSensitivity.NotSensitive;
    }

    private static bool IsCredentialCompact(string compact) =>
        compact.Contains("password") || compact.Contains("passcode") || compact.Contains("passphrase")
        || compact.Contains("secret") || compact.Contains("apikey") || compact.Contains("accesskey")
        || compact.Contains("privatekey") || compact.Contains("signingkey") || compact.Contains("encryptionkey")
        || compact.Contains("accesstoken") || compact.Contains("refreshtoken") || compact.Contains("authtoken")
        || compact.Contains("bearertoken") || compact.Contains("sessiontoken") || compact.Contains("securitystamp")
        || compact.Contains("securityanswer") || compact.Contains("connectionstring") || compact.Contains("credential")
        || compact.Contains("licensekey") || compact.Contains("totp") || compact.Contains("mfasecret");

    private static bool IsPersonName(TableInfo table, List<string> words)
    {
        var nameIndex = words.FindLastIndex(w => w is "name" or "names" or "surname" or "forename" or "firstname" or "lastname");
        if (nameIndex < 0)
            return false;
        if (words[nameIndex] is "surname" or "forename" or "firstname" or "lastname")
            return true;
        if (nameIndex > 0 && PersonNameQualifiers.Contains(words[nameIndex - 1]))
            return true;
        // A bare "Name"/"FullName" column in a table that holds people.
        return words.Count == 1 && Words(table.Name).Any(PersonTableWords.Contains);
    }

    private static ColumnSensitivity Sensitive(SensitivityCategory category, ColumnAction action, string reason) =>
        new(category, action, "name-heuristic", $"Column name suggests {reason}");

    internal static List<string> Words(string identifier) =>
        WordRegex().Matches(identifier).Select(m => m.Value.ToLowerInvariant()).ToList();

    /// <summary>Patterns are "schema.table.column" with '*' wildcards; a pattern without dots matches the column name only.</summary>
    internal static bool Matches(IEnumerable<string> patterns, string path)
    {
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrWhiteSpace(pattern)) continue;
            var target = pattern.Contains('.') ? path : path[(path.LastIndexOf('.') + 1)..];
            var regex = "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*") + "$";
            if (Regex.IsMatch(target, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return true;
        }
        return false;
    }
}
