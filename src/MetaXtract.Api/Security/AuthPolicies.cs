namespace MetaXtract.Api.Security;

public static class AuthPolicies
{
    public const string Generate = "MetaXtract.Generate";
    public const string ReadData = "MetaXtract.ReadData";
    public const string ReadMetadata = "MetaXtract.ReadMetadata";

    public const string GeneratorRole = "MetaXtract.Generator";
    public const string DataReaderRole = "MetaXtract.DataReader";

    /// <summary>The configured account can do everything.</summary>
    public static readonly IReadOnlyList<string> AccountRoles = [GeneratorRole, DataReaderRole];

    /// <summary>Claim that ties a session to the configured user name and password; changing either signs everyone out.</summary>
    public const string SecurityStampClaim = "metaxtract:stamp";
}
