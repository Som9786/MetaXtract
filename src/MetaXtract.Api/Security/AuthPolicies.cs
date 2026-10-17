namespace MetaXtract.Api.Security;

public static class AuthPolicies
{
    public const string Generate = "MetaXtract.Generate";
    public const string ReadData = "MetaXtract.ReadData";
    public const string ReadMetadata = "MetaXtract.ReadMetadata";
    public const string ManageUsers = "MetaXtract.ManageUsers";

    /// <summary>Manage accounts. The first account always gets every role.</summary>
    public const string AdminRole = "MetaXtract.Admin";
    public const string GeneratorRole = "MetaXtract.Generator";
    public const string DataReaderRole = "MetaXtract.DataReader";

    public static readonly IReadOnlyList<string> AllRoles = [AdminRole, GeneratorRole, DataReaderRole];

    /// <summary>Claim that ties a session to the account's current password; changing it signs out other sessions.</summary>
    public const string SecurityStampClaim = "metaxtract:stamp";
}
