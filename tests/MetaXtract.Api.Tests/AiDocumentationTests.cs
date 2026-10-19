using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Controllers;
using MetaXtract.Api.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using MetaXtract.Api.Documentation;
using Xunit;

namespace MetaXtract.Api.Tests;

public sealed class AiDocumentationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "metaxtract-aidocs-" + Guid.NewGuid().ToString("N"));

    private AiDocumentation NewService(string contentRoot, string catalog = "data/catalog", string? database = null,
        Func<GenerateDocsRun, bool>? isProcessGone = null) => new(
        Microsoft.Extensions.Options.Options.Create(new DocumentationOptions { CatalogDirectory = catalog }),
        Microsoft.Extensions.Options.Options.Create(new DatabaseOptions
        {
            ConnectionStrings = { ["SqlServer"] = database is null ? "Server=localhost" : $"Server=localhost;Database={database}" },
        }),
        new TestEnvironment(contentRoot),
        isProcessGone: isProcessGone);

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

    [Fact]
    public void Expected_catalog_files_follow_the_prompt_naming_rule()
    {
        var files = AiDocumentation.ExpectedCatalogFiles(["dbo.Orders", "sales.Customers", "crm.CUSTOMERS"]);

        Assert.Equal(
            [
                "database.json", "relationships.json", "business-areas.json", "database-overview.md", "relationships.md", "business-areas.md",
                "tables/orders.json", "tables/sales.customers.json", "tables/crm.customers.json",
                "documentation/orders.md", "documentation/sales.customers.md", "documentation/crm.customers.md",
            ],
            files);
    }

    [Fact]
    public void Last_run_is_read_from_the_status_file_next_to_the_catalog()
    {
        var app = Dir("run1");
        Dir("run1", "data", "catalog");
        Assert.Null(NewService(app).ReadLastRun());

        File.WriteAllText(Path.Combine(_root, "run1", "data", AiDocumentation.RunStatusFileName),
            """{ "status": "failed", "startedUtc": "2026-10-19T09:00:00Z", "finishedUtc": "2026-10-19T09:05:00Z", "problems": 3, "agent": "claude", "checkOnly": false, "pid": 4242 }""");
        var run = NewService(app).ReadLastRun();

        Assert.NotNull(run);
        Assert.Equal("failed", run.Status);
        Assert.Equal(3, run.Problems);
        Assert.Equal("claude", run.Agent);
        Assert.Equal(new DateTime(2026, 10, 19, 9, 5, 0, DateTimeKind.Utc), run.FinishedUtc?.ToUniversalTime());
    }

    [Theory]
    [InlineData(false, 0, "running")]   // process alive, just started
    [InlineData(true, 0, "stopped")]    // window closed
    [InlineData(false, 7, "stopped")]   // still "running" after the timeout
    public void A_running_run_whose_process_is_gone_or_too_old_is_stopped(bool processGone, int hoursAgo, string expected)
    {
        var app = Dir("run2-" + processGone + hoursAgo);
        Dir("run2-" + processGone + hoursAgo, "data", "catalog");
        var started = DateTime.UtcNow.AddHours(-hoursAgo).AddMinutes(-1).ToString("o");
        File.WriteAllText(Path.Combine(app, "data", AiDocumentation.RunStatusFileName),
            $$"""{ "status": "running", "startedUtc": "{{started}}", "finishedUtc": null, "problems": null, "agent": "claude", "checkOnly": false, "pid": 4242 }""");

        Assert.Equal(expected, NewService(app, isProcessGone: _ => processGone).ReadLastRun()?.Status);
    }

    [Fact]
    public void Damaged_status_file_is_ignored()
    {
        var app = Dir("run3");
        Dir("run3", "data", "catalog");
        File.WriteAllText(Path.Combine(app, "data", AiDocumentation.RunStatusFileName), "{ not json");

        Assert.Null(NewService(app).ReadLastRun());
    }

    [Fact]
    public async Task Status_reports_the_catalog_complete_only_when_every_expected_file_is_newer_than_the_snapshot()
    {
        var app = Dir("status");
        var extracted = Dir("status", "data", "extracted");
        var catalog = Dir("status", "data", "catalog");
        File.WriteAllText(Path.Combine(extracted, "database.json"), """
            { "meta": { "generatedAtUtc": "2020-01-01T00:00:00Z" },
              "tables": [ { "schema": "dbo", "name": "Orders", "fullName": "dbo.Orders", "mermaidEntity": "dbo_Orders",
                  "files": { "schema": "dbo.Orders.json", "data": "dbo.Orders.data.json" }, "dataFileStatus": "written" } ] }
            """);
        var store = new DocumentStore(Microsoft.Extensions.Options.Options.Create(new DocumentationOptions { OutputDirectory = "data/extracted" }),
            Microsoft.Extensions.Options.Options.Create(new DatabaseOptions()), new TestEnvironment(app), NullLogger<DocumentStore>.Instance);
        var service = NewService(app);
        var expected = AiDocumentation.ExpectedCatalogFiles(["dbo.Orders"]);

        async Task<System.Text.Json.JsonElement> Status()
        {
            var result = Assert.IsType<OkObjectResult>(await new AiDocsController(service, store).Status(CancellationToken.None));
            return System.Text.Json.JsonSerializer.SerializeToElement(result.Value, JsonDefaults.Options);
        }

        // One file written: not complete, no run yet.
        Write(expected[0]);
        var status = await Status();
        Assert.False(status.GetProperty("catalog").GetProperty("complete").GetBoolean());
        Assert.Equal(1, status.GetProperty("catalog").GetProperty("presentFiles").GetInt32());
        Assert.Equal(8, status.GetProperty("catalog").GetProperty("expectedFiles").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, status.GetProperty("run").ValueKind);

        // All files, but one older than the snapshot: still not complete.
        foreach (var f in expected) Write(f);
        File.SetLastWriteTimeUtc(Path.Combine(catalog, expected[^1]), new DateTime(2019, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.False((await Status()).GetProperty("catalog").GetProperty("complete").GetBoolean());

        Write(expected[^1]);
        File.WriteAllText(Path.Combine(app, "data", AiDocumentation.RunStatusFileName),
            """{ "status": "passed", "startedUtc": "2026-10-19T09:00:00Z", "finishedUtc": "2026-10-19T09:05:00Z", "problems": 0, "agent": "claude", "checkOnly": false }""");
        status = await Status();
        Assert.True(status.GetProperty("catalog").GetProperty("complete").GetBoolean());
        Assert.Equal("passed", status.GetProperty("run").GetProperty("status").GetString());

        void Write(string path)
        {
            var full = Path.Combine(catalog, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, path.EndsWith(".json") ? "{}" : "#");
        }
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
