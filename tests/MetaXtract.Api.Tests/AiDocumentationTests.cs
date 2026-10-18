using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Documentation;
using Xunit;

namespace MetaXtract.Api.Tests;

public sealed class AiDocumentationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "metaxtract-aidocs-" + Guid.NewGuid().ToString("N"));

    private AiDocumentation NewService(string contentRoot, string catalog = "data/catalog", string? database = null) => new(
        Microsoft.Extensions.Options.Options.Create(new DocumentationOptions { CatalogDirectory = catalog }),
        Microsoft.Extensions.Options.Options.Create(new DatabaseOptions
        {
            ConnectionStrings = { ["SqlServer"] = database is null ? "Server=localhost" : $"Server=localhost;Database={database}" },
        }),
        new TestEnvironment(contentRoot));

    private string Dir(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Installed_agents_are_found_on_the_path_in_known_order()
    {
        var bin1 = Dir("bin1");
        var bin2 = Dir("bin2");
        File.WriteAllText(Path.Combine(bin1, "codex.exe"), "");
        File.WriteAllText(Path.Combine(bin2, OperatingSystem.IsWindows() ? "claude.cmd" : "claude"), "");
        File.WriteAllText(Path.Combine(bin2, OperatingSystem.IsWindows() ? "goose.exe" : "goose"), "");
        File.WriteAllText(Path.Combine(bin2, OperatingSystem.IsWindows() ? "unrelated.exe" : "unrelated"), "");

        var found = NewService(_root).FindInstalledAgents(string.Join(Path.PathSeparator, bin1, bin2), ".EXE;.CMD");

        Assert.Equal(["claude", "codex", "goose"], found.Select(a => a.Command));
        Assert.True(found[0].Supported && found[0].Tested);
        Assert.False(found.Single(a => a.Command == "goose").Supported);
    }

    [Fact]
    public void No_agents_on_an_empty_path() =>
        Assert.Empty(NewService(_root).FindInstalledAgents(Dir("empty"), ".EXE"));

    [Fact]
    public void Prompt_and_script_are_found_in_the_repository_layout()
    {
        var repo = Dir("repo");
        var api = Dir("repo", "src", "MetaXtract.Api");
        File.WriteAllText(Path.Combine(repo, AiDocumentation.PromptFileName), "# prompt");
        File.WriteAllText(Path.Combine(Dir("repo", "scripts"), "Generate-Docs.bat"), "");

        var service = NewService(api, "../../data/{database}/catalog", "Sales");

        Assert.Equal(Path.Combine(repo, AiDocumentation.PromptFileName), service.PromptPath);
        Assert.Equal(Path.Combine(repo, "scripts", "Generate-Docs.bat"), service.ScriptPath);
        Assert.Equal(Path.Combine(repo, "data", "Sales", "catalog"), service.CatalogPath);
        Assert.Equal("Sales", service.DatabaseFolder);
    }

    [Theory]
    [InlineData("Sales", "Sales")]
    [InlineData("Sales/2024:Q1", "Sales_2024_Q1")]
    [InlineData("..", "default")]
    [InlineData(" ", "default")]
    [InlineData(null, "default")]
    public void Database_name_becomes_one_safe_folder(string? database, string expected) =>
        Assert.Equal(expected, DocumentationOptions.DatabaseFolderName(database));

    [Fact]
    public void Each_database_gets_its_own_folders()
    {
        var app = Dir("multi");
        var sales = DocumentationOptions.ResolveDirectory("data/{database}/extracted", app, "Sales");
        var hr = DocumentationOptions.ResolveDirectory("data/{database}/extracted", app, "HR");

        Assert.Equal(Path.Combine(app, "data", "Sales", "extracted"), sales);
        Assert.Equal(Path.Combine(app, "data", "HR", "extracted"), hr);
        Assert.Equal(Path.Combine(app, "out"), DocumentationOptions.ResolveDirectory("out", app, "Sales"));
    }

    [Fact]
    public void Prompt_and_script_are_found_in_the_package_layout()
    {
        var package = Dir("package");
        File.WriteAllText(Path.Combine(package, AiDocumentation.PromptFileName), "# prompt");
        File.WriteAllText(Path.Combine(Dir("package", "scripts"), "Generate-Docs.bat"), "");

        var service = NewService(package);

        Assert.Equal(Path.Combine(package, "scripts", "Generate-Docs.bat"), service.ScriptPath);
        Assert.Equal(Path.Combine(package, AiDocumentation.PromptFileName), service.PromptPath);
    }

    [Fact]
    public void Missing_prompt_and_script_are_reported_as_null()
    {
        var service = NewService(Dir("bare"));
        Assert.Null(service.PromptPath);
        Assert.Null(service.ScriptPath);
    }

    [Fact]
    public void Catalog_status_reports_files_time_and_database_name()
    {
        var app = Dir("app");
        Assert.False(NewService(app).GetCatalogStatus().Exists);

        var catalog = Dir("app", "data", "catalog", "tables");
        File.WriteAllText(Path.Combine(_root, "app", "data", "catalog", "database.json"), """{ "database": { "name": "Sales" }, "tables": [ {}, {}, {} ] }""");
        File.WriteAllText(Path.Combine(catalog, "orders.json"), "{}");

        var status = NewService(app).GetCatalogStatus();

        Assert.True(status.Exists);
        Assert.Equal(2, status.FileCount);
        Assert.Equal("Sales", status.DatabaseName);
        Assert.Equal(3, status.TableCount);
        Assert.NotNull(status.UpdatedUtc);
    }

    [Fact]
    public void Damaged_catalog_database_json_does_not_break_the_status()
    {
        var app = Dir("app2");
        Dir("app2", "data", "catalog");
        File.WriteAllText(Path.Combine(_root, "app2", "data", "catalog", "database.json"), "{ not json");

        var status = NewService(app).GetCatalogStatus();

        Assert.True(status.Exists);
        Assert.Null(status.DatabaseName);
        Assert.Null(status.TableCount);
    }

    [Fact]
    public void Catalog_files_list_markdown_first_and_only_md_and_json()
    {
        var app = Dir("app3");
        var catalog = Dir("app3", "data", "catalog");
        Dir("app3", "data", "catalog", "documentation");
        Dir("app3", "data", "catalog", "tables");
        Dir("app3", "data", "catalog", ".hidden");
        File.WriteAllText(Path.Combine(catalog, "database.json"), "{}");
        File.WriteAllText(Path.Combine(catalog, "database-overview.md"), "#");
        File.WriteAllText(Path.Combine(catalog, "documentation", "orders.md"), "#");
        File.WriteAllText(Path.Combine(catalog, "tables", "orders.json"), "{}");
        File.WriteAllText(Path.Combine(catalog, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(catalog, ".hidden", "secret.json"), "{}");

        var files = NewService(app).ListCatalogFiles();

        Assert.Equal(["database-overview.md", "documentation/orders.md", "database.json", "tables/orders.json"], files.Select(f => f.Path));
        Assert.Equal(["aiDocument", "aiDocument", "uiData", "uiData"], files.Select(f => f.Kind));
    }

    [Theory]
    [InlineData("../extracted/database.json")]
    [InlineData("..\\..\\appsettings.json")]
    [InlineData(".hidden/secret.json")]
    [InlineData("notes.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("missing.md")]
    public void Catalog_file_access_rejects_traversal_and_other_types(string path)
    {
        var app = Dir("app4");
        var catalog = Dir("app4", "data", "catalog");
        Dir("app4", "data", "catalog", ".hidden");
        File.WriteAllText(Path.Combine(catalog, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(catalog, ".hidden", "secret.json"), "{}");
        File.WriteAllText(Path.Combine(Dir("app4", "data", "extracted"), "database.json"), "{}");

        Assert.Null(NewService(app).GetCatalogFilePath(path));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "MetaXtract.Api";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
