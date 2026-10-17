using Microsoft.Data.SqlClient;
using Npgsql;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Database;

/// <summary>
/// Display-safe view of the configured connection: allow-listed fields only, never the password or
/// the raw connection string. Reflects what the providers enforce when they open a connection.
/// </summary>
public sealed record ConnectionDescription(
    string Provider,
    string? Server,
    int? Port,
    string? Database,
    string Authentication,
    string? UserName,
    string? Encryption,
    bool? TrustServerCertificate,
    bool ReadOnly,
    string ApplicationName,
    string? Error)
{
    private const string AppName = "MetaXtract";

    public static ConnectionDescription Describe(DatabaseOptions options)
    {
        var provider = options.Provider.ToString();
        try
        {
            return options.Provider switch
            {
                DatabaseProviderType.SqlServer => DescribeSqlServer(options),
                DatabaseProviderType.PostgreSql => DescribePostgreSql(options),
                _ => Unreadable(provider, $"Database provider '{provider}' is not supported."),
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            // The exception text never contains the connection string itself.
            return Unreadable(provider, ex.Message);
        }
    }

    private static ConnectionDescription DescribeSqlServer(DatabaseOptions options)
    {
        var b = new SqlConnectionStringBuilder(options.GetConnectionString());
        var user = !b.IntegratedSecurity && !string.IsNullOrEmpty(options.Username) ? options.Username : NullIfEmpty(b.UserID);
        var authentication =
            b.IntegratedSecurity ? "Windows (integrated security)"
            : b.Authentication != SqlAuthenticationMethod.NotSpecified ? b.Authentication.ToString()
            : user is not null ? "SQL Server login"
            : "Not specified";
        var appName = string.IsNullOrEmpty(b.ApplicationName) || b.ApplicationName == "Core Microsoft SqlClient Data Provider"
            ? AppName : b.ApplicationName;
        // Data Source keeps instance and port as written (for example "host\SQLEXPRESS" or "tcp:host,1433").
        return new ConnectionDescription("SqlServer", NullIfEmpty(b.DataSource), null, NullIfEmpty(b.InitialCatalog),
            authentication, b.IntegratedSecurity ? null : user, EncryptLabel(b.Encrypt), b.TrustServerCertificate,
            ReadOnly: true, appName, null);
    }

    private static ConnectionDescription DescribePostgreSql(DatabaseOptions options)
    {
        var b = new NpgsqlConnectionStringBuilder(options.GetConnectionString());
        var user = !string.IsNullOrEmpty(options.Username) ? options.Username : NullIfEmpty(b.Username);
        var authentication = user is not null ? "Password" : "Integrated (Kerberos/SSPI)";
        return new ConnectionDescription("PostgreSql", NullIfEmpty(b.Host), b.Port, NullIfEmpty(b.Database),
            authentication, user, b.SslMode.ToString(), null, ReadOnly: true, AppName, null);
    }

    // SqlConnectionEncryptOption prints as "True"/"False"/"Strict".
    private static string EncryptLabel(SqlConnectionEncryptOption option) =>
        option == SqlConnectionEncryptOption.Strict ? "Strict"
        : option == SqlConnectionEncryptOption.Mandatory ? "Required"
        : "Not required";

    private static ConnectionDescription Unreadable(string provider, string error) =>
        new(provider, null, null, null, "Unknown", null, null, null, ReadOnly: true, AppName, error);

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
