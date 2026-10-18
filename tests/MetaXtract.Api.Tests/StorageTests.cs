using System.IO.Compression;
using MetaXtract.Api.Controllers;
using MetaXtract.Api.Database;
using MetaXtract.Api.Database.PostgreSql;
using MetaXtract.Api.Storage;

namespace MetaXtract.Api.Tests;

public sealed class FileArchiveTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "metaxtract-zip-" + Guid.NewGuid().ToString("N"))).FullName;

    private string Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task Zip_contains_included_files_and_counts_the_skipped_ones()
    {
        var schema = Write("dbo.Orders.json", "{\"schema\":1}");
        var data = Write("dbo.Orders.data.json", "{\"rows\":[]}");

        var (zip, skipped) = await FileArchive.CreateAsync(
            [("dbo.Orders.json", schema), ("dbo.Orders.data.json", data), ("missing.json", null)],
            path => !path.EndsWith(".data.json", StringComparison.Ordinal), CancellationToken.None);

        await using (zip)
        {
            Assert.Equal(1, skipped);
            Assert.Equal(0, zip.Position);
            using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("dbo.Orders.json", entry.FullName);
            using var reader = new StreamReader(entry.Open());
            Assert.Equal("{\"schema\":1}", await reader.ReadToEndAsync());
        }
    }

    [Fact]
    public async Task Zip_is_a_temporary_file_removed_when_the_stream_is_closed()
    {
        var (zip, _) = await FileArchive.CreateAsync([("a.json", Write("a.json", "{}"))], _ => true, CancellationToken.None);
        var path = Assert.IsType<FileStream>(zip).Name;
        Assert.True(File.Exists(path));

        await zip.DisposeAsync();

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Files_open_for_download_can_still_be_replaced()
    {
        var target = Write("database.json", "old");
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddHours(-1));
        var replacement = Write(".database.json.tmp", "new");
        var written = File.GetLastWriteTimeUtc(replacement);

        await using (var reading = DocumentStore.OpenShared(target))
            await DocumentStore.ReplaceAsync(replacement, target, CancellationToken.None);

        Assert.Equal("new", File.ReadAllText(target));
        // The index cache keys on the write time, so the replaced file must carry the new one.
        Assert.Equal(written, File.GetLastWriteTimeUtc(target));
    }

    [Fact]
    public async Task Replace_retries_while_the_target_is_locked()
    {
        var target = Write("locked.json", "old");
        var replacement = Write(".locked.json.tmp", "new");

        // A reader without FileShare.Delete blocks the rename on Windows; release it shortly after.
        var locker = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Delay(120).ContinueWith(_ => locker.Dispose());

        await DocumentStore.ReplaceAsync(replacement, target, CancellationToken.None);
        await release;

        Assert.Equal("new", File.ReadAllText(target));
    }

    [Fact]
    public async Task Replace_gives_up_after_the_last_attempt()
    {
        if (!OperatingSystem.IsWindows())
            return; // Other systems allow renaming over an open file.

        var target = Write("held.json", "old");
        var replacement = Write(".held.json.tmp", "new");
        using var locker = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);

        await Assert.ThrowsAnyAsync<Exception>(() => DocumentStore.ReplaceAsync(replacement, target, CancellationToken.None, attempts: 2));
        Assert.True(File.Exists(replacement));
    }

    [Fact]
    public void Ai_catalog_entries_sit_in_a_catalog_folder() =>
        Assert.Equal("catalog/tables/dbo.Orders.json", AiDocsController.CatalogEntryName("tables/dbo.Orders.json"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }
}

public class PostgreSqlRowCountTests
{
    private static TableInfo Table(long reltuples)
    {
        var (count, source) = PostgreSqlProvider.FromReltuples(reltuples);
        return new TableInfo { ObjectId = "1", Schema = "public", Name = "orders", RowCount = count, RowCountSource = source };
    }

    [Fact]
    public void Never_analyzed_tables_have_an_unknown_size()
    {
        var table = Table(-1);
        Assert.False(table.RowCountKnown);
        Assert.Equal(0, table.RowCount);
        Assert.Equal(TableInfo.UnknownRowCountSource, table.RowCountSource);
    }

    [Fact]
    public void Analyzed_tables_keep_the_estimate()
    {
        var table = Table(2_500_000);
        Assert.True(table.RowCountKnown);
        Assert.Equal(2_500_000, table.RowCount);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(10, false)]
    [InlineData(5_000_000, false)]
    public void Table_list_never_counts_rows(long reltuples, bool exactRowCounts) =>
        Assert.False(PostgreSqlProvider.NeedsExactCount(Table(reltuples), countRows: false, exactRowCounts));

    [Fact]
    public void Table_list_does_not_count_even_with_exact_row_counts() =>
        Assert.False(PostgreSqlProvider.NeedsExactCount(Table(-1), countRows: false, exactRowCounts: true));

    [Theory]
    [InlineData(-1, false, true)]
    [InlineData(10, false, true)]
    [InlineData(5_000_000, false, false)]
    [InlineData(5_000_000, true, true)]
    public void Generation_counts_unknown_small_or_all_when_configured(long reltuples, bool exactRowCounts, bool expected) =>
        Assert.Equal(expected, PostgreSqlProvider.NeedsExactCount(Table(reltuples), countRows: true, exactRowCounts));
}
