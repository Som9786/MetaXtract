using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Documentation;

/// <summary>An AI coding agent that Generate-Docs knows how to run (keep in sync with scripts/Generate-Docs.ps1).</summary>
public sealed record AiAgent(string Command, string Name, bool Supported, bool Tested);

public sealed record CatalogStatus(bool Exists, int FileCount, DateTime? UpdatedUtc, string? DatabaseName, int? TableCount = null);

/// <summary>
/// Read-only view of the AI documentation workflow: where the catalog, prompt and Generate-Docs script are,
/// and which AI agents are installed on this machine. It never runs an agent.
/// </summary>
public sealed class AiDocumentation(IOptions<DocumentationOptions> options, IHostEnvironment environment)
{
    public const string PromptFileName = "AI-DOCUMENTATION-PROMPT.md";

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

    public string CatalogPath => Path.GetFullPath(Path.Combine(environment.ContentRootPath, options.Value.CatalogDirectory));

    /// <summary>The prompt next to the app (package) or in the repository root (development).</summary>
    public string? PromptPath => FindUp(PromptFileName);

    /// <summary>Generate-Docs.bat next to the app (package) or in the repository's scripts folder (development).</summary>
    public string? ScriptPath => FindUp("Generate-Docs.bat") ?? FindUp(Path.Combine("scripts", "Generate-Docs.bat"));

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
    /// Files in the catalog ('/'-separated paths): Markdown documents first, then UI data, alphabetically.
    /// Kind is "aiDocument" (Markdown) or "uiData" (JSON); hidden and other files are not listed.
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
    public IReadOnlyList<AiAgent> FindInstalledAgents(string? pathVariable = null, string? pathExtensions = null)
    {
        var dirs = (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(d => d.IndexOfAny(Path.GetInvalidPathChars()) < 0)
            .ToList();
        var extensions = OperatingSystem.IsWindows()
            ? (pathExtensions ?? Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Append(".ps1").ToList()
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
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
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
