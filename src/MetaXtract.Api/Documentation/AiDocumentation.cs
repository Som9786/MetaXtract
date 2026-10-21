using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Documentation;

/// <summary>An AI coding agent that Generate-Docs knows how to run (keep in sync with scripts/Generate-Docs.ps1).</summary>
public sealed record AiAgent(string Command, string Name, bool Supported, bool Tested);

public sealed record CatalogStatus(bool Exists, int FileCount, DateTime? UpdatedUtc, string? DatabaseName, int? TableCount = null);

/// <summary>
/// The last Generate-Docs run, from the status file it writes next to the catalog: Status is "running", "passed",
/// "failed" (the checks found Problems) or "stopped" (ended early: Ctrl+C, an error, its window closed, or
/// "running" for longer than <see cref="AiDocumentation.RunTimeout"/>). CheckOnly is a -CheckOnly run, which checks
/// without generating. Pid is the Generate-Docs process.
/// </summary>
public sealed record GenerateDocsRun(string Status, DateTime? StartedUtc, DateTime? FinishedUtc, int? Problems, string? Agent, bool CheckOnly, int? Pid = null);

/// <summary>
/// Read-only view of the AI documentation workflow: where the catalog, prompt and Generate-Docs script are,
/// and which AI agents are installed on this machine. It never runs an agent.
/// </summary>
public sealed class AiDocumentation(
    IOptions<DocumentationOptions> options, IOptions<DatabaseOptions> database, IHostEnvironment environment, TimeProvider? time = null,
    Func<GenerateDocsRun, bool>? isProcessGone = null)
{
    public const string PromptFileName = "prompt.md";

    /// <summary>Written by Generate-Docs in the folder that contains the catalog (data\{database}\).</summary>
    public const string RunStatusFileName = "generate-docs-status.json";

    /// <summary>A run still "running" after this long was ended without updating the status file (window closed).</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromHours(6);

    /// <summary>Database-level files every catalog has (the prompt's output list).</summary>
    public static readonly IReadOnlyList<string> DatabaseLevelFiles =
        ["database.json", "relationships.json", "business-areas.json", "database-overview.md", "relationships.md", "business-areas.md"];

    /// <summary>How long the PATH scan of <see cref="FindInstalledAgents"/> is reused (the UI polls the status).</summary>
    public static readonly TimeSpan AgentCacheDuration = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private AgentCache? _agentCache;

    private sealed record AgentCache(string Key, long Timestamp, IReadOnlyList<AiAgent> Agents);

    public static readonly IReadOnlyList<AiAgent> KnownAgents =
    [
        new("claude", "Claude Code", Supported: true, Tested: true),
        new("codex", "Codex CLI", Supported: true, Tested: false),
        new("gemini", "Gemini CLI", Supported: true, Tested: false),
        new("qwen", "Qwen Code", Supported: true, Tested: false),
        new("copilot", "GitHub Copilot CLI", Supported: true, Tested: false),
        new("cursor-agent", "Cursor", Supported: true, Tested: false),
        new("opencode", "OpenCode", Supported: true, Tested: false),
        new("agy", "Antigravity", false, false), new("alquimia", "Alquimia AI", false, false), new("amp", "Amp", false, false),
        new("auggie", "Auggie CLI", false, false), new("bob", "IBM Bob", false, false), new("cline", "Cline", false, false),
        new("codebuddy", "CodeBuddy", false, false), new("command-code", "Command Code", false, false),
        new("devin", "Devin for Terminal", false, false), new("droid", "Factory Droid", false, false),
        new("firebender", "Firebender", false, false), new("forge", "Forge", false, false), new("goose", "Goose", false, false),
        new("grok", "Grok Build", false, false), new("hermes", "Hermes Agent", false, false), new("junie", "Junie", false, false),
        new("kilocode", "Kilo Code", false, false), new("kimi", "Kimi Code", false, false), new("kiro-cli", "Kiro CLI", false, false),
        new("lingma", "Lingma", false, false), new("omp", "Oh My Pi", false, false), new("aider", "Aider", false, false),
    ];

    // Options are bound once (IOptions, not reloaded), so these are computed once instead of on every request.

    /// <summary>The configured database as a folder name: what "{database}" in the folder settings becomes, and Generate-Docs -Database.</summary>
    public string DatabaseFolder { get; } = DocumentationOptions.DatabaseFolderName(Database.ConnectionDescription.Describe(database.Value).Database);

    public string CatalogPath { get; } = DocumentationOptions.ResolveDirectory(options.Value.CatalogDirectory, environment.ContentRootPath,
        Database.ConnectionDescription.Describe(database.Value).Database);

    /// <summary>The prompt next to the app (package) or in the repository root (development).</summary>
    public string? PromptPath => FindUp(PromptFileName);

    /// <summary>scripts\Generate-Docs.bat in the package folder or in the repository (development).</summary>
    public string? ScriptPath => FindUp(Path.Combine("scripts", "Generate-Docs.bat"));

    public CatalogStatus GetCatalogStatus()
    {
        var root = CatalogPath;
        if (!Directory.Exists(root))
            return new CatalogStatus(false, 0, null, null, null);
        var files = new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        if (files.Count == 0)
            return new CatalogStatus(false, 0, null, null, null);
        var (name, tableCount) = ReadDatabaseInfo(Path.Combine(root, "database.json"));
        return new CatalogStatus(true, files.Count, files.Max(f => f.LastWriteTimeUtc), name, tableCount);
    }

    /// <summary>
    /// Files in the catalog ('/'-separated paths): Markdown documents first, then JSON files, alphabetically.
    /// Kind is "aiDocument" (Markdown) or "uiData" (JSON files); hidden and other files are not listed.
    /// </summary>
    public IReadOnlyList<GeneratedFileInfo> ListCatalogFiles()
    {
        var root = CatalogPath;
        if (!Directory.Exists(root))
            return [];
        return new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories)
            .Select(f => (File: f, Path: System.IO.Path.GetRelativePath(root, f.FullName).Replace('\\', '/')))
            .Where(x => !x.Path.Split('/').Any(s => s.StartsWith('.')) && GetCatalogFilePath(x.Path) is not null)
            .Select(x => new GeneratedFileInfo(x.Path, KindOf(x.Path)!, x.File.Length, x.File.LastWriteTimeUtc))
            .OrderBy(f => f.Kind == "aiDocument" ? 0 : 1)
            .ThenBy(f => f.Path.Count(c => c == '/'))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The catalog files the prompt asks for, for these tables (schema.table): the database-level files plus
    /// tables/{name}.json and documentation/{name}.md per table. {name} is the table name in lowercase, or the
    /// lowercase schema.table when two schemas have a table with that name (as in Generate-Docs).
    /// </summary>
    public static IReadOnlyList<string> ExpectedCatalogFiles(IEnumerable<string> tableFullNames)
    {
        var ids = tableFullNames.ToList();
        static string TableOf(string id) => id[(id.IndexOf('.') + 1)..];
        var clashes = ids.GroupBy(TableOf, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = ids.Select(id => (clashes.Contains(TableOf(id)) ? id : TableOf(id)).ToLowerInvariant()).ToList();
        return [.. DatabaseLevelFiles, .. names.Select(n => $"tables/{n}.json"), .. names.Select(n => $"documentation/{n}.md")];
    }

    /// <summary>The last Generate-Docs run for this database, or null when it never ran or the file is unreadable.</summary>
    public GenerateDocsRun? ReadLastRun()
    {
        var folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(CatalogPath));
        if (folder is null)
            return null;
        try
        {
            using var stream = DocumentStore.OpenShared(Path.Combine(folder, RunStatusFileName));
            var run = System.Text.Json.JsonSerializer.Deserialize<GenerateDocsRun>(stream, JsonDefaults.Options);
            if (run?.Status is null)
                return null;
            // A closed window never writes the end of the run.
            var ended = run.Status == "running"
                && ((run.StartedUtc is { } started && _time.GetUtcNow().UtcDateTime - started > RunTimeout) || (isProcessGone ?? IsProcessGone)(run));
            return ended ? run with { Status = "stopped" } : run;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// True when the run's Generate-Docs process no longer exists. A process with that id that started after the run
    /// is another process reusing the id. Unknown (no id, or not allowed to look) counts as still running.
    /// </summary>
    private static bool IsProcessGone(GenerateDocsRun run)
    {
        if (run.Pid is not { } pid)
            return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return run.StartedUtc is { } started && process.StartTime.ToUniversalTime() > started;
        }
        catch (ArgumentException)
        {
            return true; // not running
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes every listed catalog file (Markdown and JSON; hidden and other files stay), then empty subfolders.
    /// The caller checks that Generate-Docs is not running.
    /// </summary>
    public DeleteFilesResult DeleteCatalogFiles(ILogger logger) =>
        DocumentStore.DeleteFilesUnder(CatalogPath, ListCatalogFiles().Select(f => f.Path), logger);

    /// <summary>Full path of a listed catalog file (Markdown or JSON only), or null; traversal is rejected.</summary>
    public string? GetCatalogFilePath(string relativePath) =>
        KindOf(relativePath) is null ? null : DocumentStore.ResolveFileUnder(CatalogPath, relativePath);

    private static string? KindOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".md" => "aiDocument",
        ".json" => "uiData",
        _ => null,
    };

    /// <summary>Agents found on the PATH, in <see cref="KnownAgents"/> order.</summary>
    /// <remarks>
    /// The scan probes every PATH folder for every agent, so its result is reused for <see cref="AgentCacheDuration"/>
    /// while PATH and PATHEXT stay the same; an agent installed meanwhile shows up within that time.
    /// </remarks>
    public IReadOnlyList<AiAgent> FindInstalledAgents(string? pathVariable = null, string? pathExtensions = null)
    {
        var path = pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "";
        var pathExt = pathExtensions ?? Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD";
        var key = path + "\0" + pathExt;
        var now = _time.GetTimestamp();
        if (Volatile.Read(ref _agentCache) is { } cached && cached.Key == key && _time.GetElapsedTime(cached.Timestamp, now) < AgentCacheDuration)
            return cached.Agents;

        var agents = ScanPath(path, pathExt);
        Volatile.Write(ref _agentCache, new AgentCache(key, now, agents));
        return agents;
    }

    private static List<AiAgent> ScanPath(string pathVariable, string pathExtensions)
    {
        var dirs = pathVariable
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(d => d.IndexOfAny(Path.GetInvalidPathChars()) < 0)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Where(Directory.Exists)
            .ToList();
        var extensions = OperatingSystem.IsWindows()
            ? pathExtensions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(".ps1").ToList()
            : [""];
        return KnownAgents
            .Where(a => dirs.Any(d => extensions.Any(e => File.Exists(Path.Combine(d, a.Command + e)))))
            .ToList();
    }

    private string? FindUp(string relativePath)
    {
        var dir = new DirectoryInfo(environment.ContentRootPath);
        for (var level = 0; dir is not null && level <= 3; level++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>Database name and number of documented tables from the catalog's database.json (nulls if unreadable).</summary>
    private static (string? Name, int? TableCount) ReadDatabaseInfo(string path)
    {
        try
        {
            using var stream = DocumentStore.OpenShared(path);
            using var doc = System.Text.Json.JsonDocument.Parse(stream);
            var root = doc.RootElement;
            var name = root.TryGetProperty("database", out var db) && db.TryGetProperty("name", out var n) && n.ValueKind == System.Text.Json.JsonValueKind.String
                ? n.GetString() : null;
            int? tables = root.TryGetProperty("tables", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Array ? t.GetArrayLength() : null;
            return (name, tables);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }
}
