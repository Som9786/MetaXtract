namespace MetaXtract.Api.Configuration;

public enum DatabaseProviderType
{
    SqlServer,
    PostgreSql
}

/// <summary>Bound from the "Database" section.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public DatabaseProviderType Provider { get; set; } = DatabaseProviderType.SqlServer;

    /// <summary>Connection strings keyed by provider name. Keep secrets out of appsettings.json.</summary>
    public Dictionary<string, string> ConnectionStrings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional credentials merged into the connection string at runtime (user-secrets / environment variables).</summary>
    public string? Username { get; set; }
    public string? Password { get; set; }

    public int CommandTimeoutSeconds { get; set; } = 60;

    /// <summary>When non-empty, only these schemas are documented.</summary>
    public List<string> IncludeSchemas { get; set; } = [];
    public List<string> ExcludeSchemas { get; set; } = [];

    /// <summary>Use COUNT(*) instead of catalog row counts. Slower on large tables.</summary>
    public bool ExactRowCounts { get; set; }

    public string GetConnectionString() =>
        ConnectionStrings.TryGetValue(Provider.ToString(), out var cs) && !string.IsNullOrWhiteSpace(cs)
            ? cs
            : throw new InvalidOperationException($"No connection string configured at 'Database:ConnectionStrings:{Provider}'.");
}

/// <summary>Bound from the "Documentation" section.</summary>
public sealed class DocumentationOptions
{
    public const string SectionName = "Documentation";

    /// <summary>Output folder. Relative paths are resolved against the application content root.</summary>
    public string OutputDirectory { get; set; } = "data/extracted";

    /// <summary>
    /// Folder of the AI documentation written by Generate-Docs (read-only for the app). Relative paths are
    /// resolved against the application content root.
    /// </summary>
    public string CatalogDirectory { get; set; } = "data/catalog";

    /// <summary>Include trigger source code in table JSON.</summary>
    public bool IncludeModuleDefinitions { get; set; } = true;

    /// <summary>Delete files of tables that no longer exist (only after a fully successful run).</summary>
    public bool RemoveStaleFiles { get; set; } = true;
}

/// <summary>Bound from the "Sampling" section.</summary>
public sealed class SamplingOptions
{
    public const string SectionName = "Sampling";

    public int MaxRowsPerTable { get; set; } = 100;

    /// <summary>Longer string values are truncated (in the query, before leaving the server for LOB types).</summary>
    public int MaxStringLength { get; set; } = 500;

    /// <summary>Full-table profile statistics are only computed for tables up to this many rows.</summary>
    public long FullProfileMaxRows { get; set; } = 1_000_000;

    /// <summary>Evenly-spaced sampling (window function) is only used up to this many rows.</summary>
    public long EvenlySpacedMaxRows { get; set; } = 5_000_000;

    /// <summary>Columns with at most this many distinct values in the sample get a top-values list.</summary>
    public int TopValuesMaxDistinct { get; set; } = 10;
}

/// <summary>Bound from the "Sanitization" section.</summary>
public sealed class SanitizationOptions
{
    public const string SectionName = "Sanitization";

    /// <summary>
    /// Secret key for deterministic HMAC mask tokens. Store in user-secrets / environment variables.
    /// When empty, a random key is generated per process (tokens are then not stable across runs).
    /// </summary>
    public string? MaskingKey { get; set; }

    /// <summary>Column patterns ("schema.table.column", '*' wildcards) that are never read.</summary>
    public List<string> ExcludeColumns { get; set; } = [];

    /// <summary>Column patterns that are always masked.</summary>
    public List<string> MaskColumns { get; set; } = [];

    /// <summary>Column patterns exempt from name-based PII detection. Credentials and SQL data classifications cannot be overridden.</summary>
    public List<string> AllowColumns { get; set; } = [];

    /// <summary>Redact emails, phone numbers, card numbers, national IDs and IPs found inside unmasked text values.</summary>
    public bool ScrubFreeText { get; set; } = true;
}

/// <summary>Bound from the "Security" section.</summary>
public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>The single sign-in account.</summary>
    public string UserName { get; set; } = "admin";

    /// <summary>
    /// Password for <see cref="UserName"/>. Empty disables sign-in. Set it on each machine
    /// (appsettings.json next to the exe, user-secrets or Security__Password); never commit a real one.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Optional text shown on the sign-in page to anyone who opens it, before sign-in. Empty = no hint.
    /// Whatever is set here is public to everyone who can reach the page.
    /// </summary>
    public string? PasswordHint { get; set; }

    /// <summary>Sign-in lifetime; each request within this window extends it.</summary>
    public int SessionHours { get; set; } = 8;
}
