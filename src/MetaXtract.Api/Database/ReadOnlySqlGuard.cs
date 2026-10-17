using System.Text.RegularExpressions;

namespace MetaXtract.Api.Database;

/// <summary>
/// Defence-in-depth check that every statement sent to the database is a single read-only query.
/// Quoted identifiers and string literals are stripped before keyword checks so that object names
/// such as [Update] do not cause false positives.
/// </summary>
public static partial class ReadOnlySqlGuard
{
    [GeneratedRegex(@"\[[^\]]*\]|""[^""]*""|'(?:[^']|'')*'", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedRegex();

    [GeneratedRegex(@"--[^\r\n]*|/\*.*?\*/", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"\b(INSERT|UPDATE|DELETE|MERGE|UPSERT|DROP|ALTER|CREATE|TRUNCATE|EXEC|EXECUTE|CALL|GRANT|REVOKE|DENY|INTO|BACKUP|RESTORE|DBCC|KILL|SHUTDOWN|COPY|VACUUM|REINDEX|CLUSTER|LOCK|COMMENT|SECURITY|OPENROWSET|OPENQUERY|OPENDATASOURCE|BULK)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenRegex();

    public static void EnsureReadOnly(string sql)
    {
        var stripped = QuotedRegex().Replace(CommentRegex().Replace(sql, " "), " ").Trim();

        if (!(stripped.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
              || stripped.StartsWith("WITH", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Only SELECT statements may be executed.");

        if (stripped.TrimEnd(';', ' ', '\r', '\n', '\t').Contains(';'))
            throw new InvalidOperationException("Multiple statements are not allowed.");

        var match = ForbiddenRegex().Match(stripped);
        if (match.Success)
            throw new InvalidOperationException($"Statement contains forbidden keyword '{match.Value}'.");
    }
}
