using System.Text.Encodings.Web;
using Microsoft.Data.Sqlite;
using Organizer.Application.Configuration;

namespace Organizer.Application.Tests.Services;

public sealed class OrganizerCliTests : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("organizer-cli-");
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromMinutes(1));
    private string DatabasePath => Path.Combine(_temp.FullName, "index #1.db");
    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString();

    [Fact]
    public async Task Index_UsesPositionalDirectoriesAndDoesNotFixDates()
    {
        var configured = _temp.CreateSubdirectory("configured");
        var first = _temp.CreateSubdirectory("first");
        var second = _temp.CreateSubdirectory("second");
        var ignored = WritePhoto(configured, "ignored.jpg");
        var photo1 = WritePhoto(first, "one.jpg");
        var photo2 = WritePhoto(second, "two.jpg");
        var timestamps = GetTimestamps(photo1);

        var result = await RunAsync("index", first.FullName, second.FullName,
            $"--{OrganizerOptions.Key}:DirectoriesToProcess:0={configured.FullName}",
            $"--{OrganizerOptions.Key}:WriteBatchSize=2");

        AssertSuccess(result);
        Assert.Contains("2 new, 0 updated", result.Output);
        Assert.Contains("Indexing progress: 2 files processed", result.Output);
        Assert.Equal(timestamps, GetTimestamps(photo1));

        var before = DatabaseSnapshot();
        var duplicates = await RunAsync("duplicates");
        AssertSuccess(duplicates);
        Assert.Contains("(2 copies)", duplicates.Output);
        Assert.Contains($"{new FileInfo(photo1).Length} bytes: {photo1}", duplicates.Output);
        Assert.Contains(photo2, duplicates.Output);
        Assert.DoesNotContain(ignored, duplicates.Output);
        Assert.Matches(@"Duplicate search: 2 matching files in [\d.,]+ s", duplicates.Output);
        Assert.Equal(before, DatabaseSnapshot());

        var fix = await RunAsync("fix-dates", $"--{OrganizerOptions.Key}:WriteBatchSize=2");
        AssertSuccess(fix);
        Assert.Contains("File date updates progress: 2 files processed", fix.Output);
        Assert.Contains("updated 2 of 2", fix.Output);
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
            Assert.Equal(new DateTime(2018, 5, 6, 7, 8, 9), File.GetCreationTime(photo1));
    }

    [Fact]
    public async Task DryRun_UsesWouldBeIndexAndLeavesDatabaseAndFileTimestampsUnchanged()
    {
        var photos = _temp.CreateSubdirectory("photos");
        var update = WritePhoto(photos, "update.jpg");
        var prune = WritePhoto(photos, "prune.jpg");
        AssertSuccess(await RunAsync("index", photos.FullName));
        using (var stream = File.Open(update, FileMode.Append))
            stream.WriteByte(0);
        File.Delete(prune);
        var added = WritePhoto(photos, "new.jpg");
        var beforeDb = DatabaseSnapshot();
        var beforeFiles = new[] { GetTimestamps(update), GetTimestamps(added) };

        var indexed = await RunAsync("--dry-run", "index", photos.FullName);
        AssertSuccess(indexed);
        Assert.Contains("1 new, 1 updated, 0 unchanged (skipped), 1 pruned", indexed.Output);
        var dates = await RunAsync("fix-dates", "--dry-run", "--show-files");
        AssertSuccess(dates);
        Assert.Contains($"Would set {update} to 2018-05-06T07:08:09", dates.Output);
        Assert.DoesNotContain(added, dates.Output);
        var combined = await RunAsync("--dry-run", "--show-files", $"--{OrganizerOptions.Key}:DirectoriesToProcess:0", photos.FullName);
        AssertSuccess(combined);
        Assert.Contains($"Would set {added} to 2018-05-06T07:08:09", combined.Output);
        Assert.Contains($"Would set {update} to 2018-05-06T07:08:09", combined.Output);
        Assert.DoesNotContain(prune, combined.Output);

        Assert.Equal(beforeDb, DatabaseSnapshot());
        Assert.Equal(beforeFiles, new[] { GetTimestamps(update), GetTimestamps(added) });
    }

    [Fact]
    public async Task DryRun_WithNoIndex_PreviewsNewPhotosWithoutCreatingDatabase()
    {
        var photos = _temp.CreateSubdirectory("photos");
        var photo = WritePhoto(photos, "one.jpg");
        WritePhoto(photos, "two.jpg");
        WritePhoto(photos, "three.jpg");
        var before = GetTimestamps(photo);
        var result = await RunAsync("--dry-run", $"--{OrganizerOptions.Key}:DirectoriesToProcess:0={photos.FullName}",
            $"--{OrganizerOptions.Key}:WriteBatchSize=2");

        AssertSuccess(result);
        Assert.Contains("Index preview progress: 2 files processed", result.Output);
        Assert.Contains("File date preview progress: 2 files processed", result.Output);
        Assert.Matches(@"Index preview: 3 new[^\r\n]+; 3 files in [\d.,]+ s", result.Output);
        Assert.Matches(@"Would update 3 file creation dates\. File date preview elapsed: [\d.,]+ s", result.Output);
        Assert.Matches(@"Total elapsed: [\d.,]+ s", result.Output);
        Assert.DoesNotContain("Would set", result.Output);
        Assert.Empty(DatabaseSnapshot());
        Assert.Equal(before, GetTimestamps(photo));
    }

    [Fact]
    public async Task Duplicates_HtmlGroupsCopiesAndEncodesIndexedData()
    {
        var photos = _temp.CreateSubdirectory("photos");
        AssertSuccess(await RunAsync("index", photos.FullName));
        const string hostileHash = "<script>&\"'";
        var hostilePath = Path.Combine(photos.FullName, "<script> & \"' .jpg");
        await SeedIndexAsync(
            (hostileHash, 1200, hostilePath), (hostileHash, 1200, Path.Combine(photos.FullName, "large.jpg")),
            (hostileHash, 1300, Path.Combine(photos.FullName, "nested", "large.jpg")),
            ("small", 40, Path.Combine(photos.FullName, "small1.jpg")), ("small", 40, Path.Combine(photos.FullName, "small2.jpg")),
            ("unknown", null, Path.Combine(photos.FullName, "unknown1.jpg")), ("unknown", 200, Path.Combine(photos.FullName, "unknown2.jpg")),
            ("unique", 500, Path.Combine(photos.FullName, "unique.jpg")),
            (null, 400, Path.Combine(photos.FullName, "unhashed1.jpg")), (null, 400, Path.Combine(photos.FullName, "unhashed2.jpg")));
        var before = DatabaseSnapshot();
        const string outputName = "duplicate photos.html";

        var result = await RunAsync("duplicates", "--html", outputName);

        AssertSuccess(result);
        var outputPath = Path.Combine(_temp.FullName, outputName);
        Assert.Contains("Wrote duplicates report to ", result.Output);
        var html = await File.ReadAllTextAsync(outputPath, _timeout.Token);
        Assert.Contains("<dt>Duplicate groups</dt><dd>3</dd>", html);
        Assert.Contains("<dt>Files in duplicate groups</dt><dd>7</dd>", html);
        Assert.Contains("<dt>Extra copies</dt><dd>4</dd>", html);
        Assert.Contains("<dt>Known reclaimable space</dt><dd>2,440 bytes</dd>", html);
        var sections = html.Split("<section>", StringSplitOptions.None);
        Assert.Equal(4, sections.Length);
        Assert.Contains("Hash: <code>&lt;script&gt;&amp;&quot;&#x27;</code>", sections[1]);
        Assert.Contains("3 copies; reclaimable space (wasted bytes): 2,400 bytes", sections[1]);
        var folder = HtmlEncoder.Default.Encode(photos.FullName + Path.DirectorySeparatorChar);
        Assert.Contains(
            $"<code>{folder}&lt;script&gt; &amp; &quot;&#x27; .jpg</code></td><td class=\"size\">1,200 bytes</td>",
            sections[1]);
        Assert.Contains(HtmlEncoder.Default.Encode(Path.Combine(photos.FullName, "nested", "large.jpg")), sections[1]);
        Assert.Contains("Hash: <code>small</code>", sections[2]);
        Assert.Contains("2 copies; reclaimable space (wasted bytes): 40 bytes", sections[2]);
        Assert.Contains("Hash: <code>unknown</code>", sections[3]);
        Assert.Contains("2 copies; reclaimable space (wasted bytes): Unknown", sections[3]);
        Assert.Contains("<td class=\"size\">Unknown</td>", sections[3]);
        Assert.Contains("Groups with unknown sizes are excluded", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("unique.jpg", html);
        Assert.DoesNotContain("unhashed", html);
        Assert.Equal(before, DatabaseSnapshot());
    }

    [Fact]
    public async Task Duplicates_HtmlWithNoMatchesWritesEmptyReport()
    {
        var photos = _temp.CreateSubdirectory("photos");
        WritePhoto(photos, "one.jpg");
        AssertSuccess(await RunAsync("index", photos.FullName));
        var report = Path.Combine(_temp.FullName, "empty.html");

        AssertSuccess(await RunAsync("duplicates", "--html", report));

        var html = await File.ReadAllTextAsync(report, _timeout.Token);
        Assert.Contains("<dt>Duplicate groups</dt><dd>0</dd>", html);
        Assert.Contains("<dt>Known reclaimable space</dt><dd>0 bytes</dd>", html);
        Assert.Contains("No duplicates found.", html);
        Assert.DoesNotContain("<section>", html);
    }

    [Fact]
    public async Task Duplicates_HtmlReplacesPreviousReportWithCurrentResults()
    {
        var photos = _temp.CreateSubdirectory("photos");
        WritePhoto(photos, "one.jpg");
        var duplicate = WritePhoto(photos, "duplicate.jpg");
        var report = Path.Combine(_temp.FullName, "report.html");
        AssertSuccess(await RunAsync("index", photos.FullName));
        AssertSuccess(await RunAsync("duplicates", "--html", report));
        Assert.Contains("duplicate.jpg", await File.ReadAllTextAsync(report, _timeout.Token));
        File.Delete(duplicate);
        AssertSuccess(await RunAsync("index", photos.FullName));
        var before = DatabaseSnapshot();

        AssertSuccess(await RunAsync("duplicates", "--html", report));

        var html = await File.ReadAllTextAsync(report, _timeout.Token);
        Assert.Contains("No duplicates found.", html);
        Assert.DoesNotContain("duplicate.jpg", html);
        Assert.Equal(before, DatabaseSnapshot());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicates_HtmlRefusesOtherFilesAndDirectories(bool directory)
    {
        var photos = _temp.CreateSubdirectory("photos");
        AssertSuccess(await RunAsync("index", photos.FullName));
        var destination = Path.Combine(_temp.FullName, "not-a-report.html");
        const string unrelatedHtml = "<!doctype html><html><head><title>Unrelated page</title></head><body>Keep this file and all its contents unchanged.</body></html>";
        if (directory)
            Directory.CreateDirectory(destination);
        else
            await File.WriteAllTextAsync(destination, unrelatedHtml, _timeout.Token);

        var result = await RunAsync("duplicates", "--html", destination);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(directory ? "destination is a directory" : "not an existing duplicates report", result.Error);
        if (directory)
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        else
            Assert.Equal(unrelatedHtml, await File.ReadAllTextAsync(destination, _timeout.Token));
        Assert.Empty(_temp.GetFiles(".duplicates-*.tmp"));
    }

    [Fact]
    public async Task Duplicates_HtmlRejectsDryRunWithoutCreatingFiles()
    {
        var result = await RunAsync("--dry-run", "duplicates", "--html", "report.html");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--html cannot be combined with --dry-run", result.Error);
        Assert.Empty(_temp.GetFiles());
    }

    [Theory]
    [InlineData("")]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public async Task Duplicates_HtmlCannotWriteToIndexOrSidecar(string suffix)
    {
        var photos = _temp.CreateSubdirectory("photos");
        AssertSuccess(await RunAsync("index", photos.FullName));
        var before = DatabaseSnapshot();

        var result = await RunAsync("duplicates", "--html", DatabasePath + suffix);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains(suffix.Length == 0 ? "cannot replace the SQLite index" : "SQLite sidecar filename", result.Error);
        Assert.Equal(before, DatabaseSnapshot());
        Assert.Empty(_temp.GetFiles(".duplicates-*.tmp"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Duplicates_WithPendingWal_FailsWithoutTouchingIndexOrSidecars(bool html)
    {
        var photos = _temp.CreateSubdirectory("photos");
        WritePhoto(photos, "one.jpg");
        AssertSuccess(await RunAsync("index", photos.FullName));
        await using var writer = new SqliteConnection(ConnectionString);
        await writer.OpenAsync(_timeout.Token);
        await using var command = writer.CreateCommand();
        command.CommandText = "UPDATE PhotoFiles SET FileSize = 1";
        Assert.Equal(1, await command.ExecuteNonQueryAsync(_timeout.Token));
        var before = DatabaseSnapshot();
        Assert.Contains(before, file => file.Name.EndsWith("-wal", StringComparison.Ordinal));

        var result = await RunAsync(html ? ["duplicates", "--html", "report.html"] : ["duplicates"]);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("pending journal or WAL", result.Error);
        Assert.Equal(before, DatabaseSnapshot());
        Assert.False(File.Exists(Path.Combine(_temp.FullName, "report.html")));
    }

    [Fact]
    public async Task Duplicates_HtmlRequiresAPath()
    {
        var result = await RunAsync("duplicates", "--html");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("--html", result.Error);
        Assert.DoesNotContain("Run index first", result.Error);
        Assert.Empty(_temp.GetFiles());
    }

    [Theory]
    [InlineData("--help", 0, "duplicates")]
    [InlineData("unknown", 1, "unknown")]
    [InlineData("duplicates", 1, "Run index first")]
    [InlineData("index", 1, "Specify a photo directory")]
    public async Task Cli_InvalidInputsAndHelp_DoNotCreateDatabase(string argument, int exitCode, string message)
    {
        var result = await RunAsync(argument);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains(message, result.Output + result.Error);
        Assert.Empty(DatabaseSnapshot());
    }

    private Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args) =>
        SqliteWorkflowTests.RunCliAsync(_temp.FullName, ConnectionString, _timeout.Token, args);

    private async Task SeedIndexAsync(params (string? Hash, long? Size, string Path)[] files)
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(_timeout.Token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO PhotoFiles (Id, FileName, FileExtension, FilePath, FileSize, Hash)
            VALUES ($id, $name, '.jpg', $path, $size, $hash)
            """;
        var idParameter = command.Parameters.Add("$id", SqliteType.Text);
        var nameParameter = command.Parameters.Add("$name", SqliteType.Text);
        var pathParameter = command.Parameters.Add("$path", SqliteType.Text);
        var sizeParameter = command.Parameters.Add("$size", SqliteType.Integer);
        var hashParameter = command.Parameters.Add("$hash", SqliteType.Text);
        foreach (var file in files)
        {
            idParameter.Value = Guid.NewGuid();
            nameParameter.Value = Path.GetFileName(file.Path);
            pathParameter.Value = file.Path;
            sizeParameter.Value = (object?)file.Size ?? DBNull.Value;
            hashParameter.Value = (object?)file.Hash ?? DBNull.Value;
            await command.ExecuteNonQueryAsync(_timeout.Token);
        }
    }

    private static void AssertSuccess((int ExitCode, string Output, string Error) result) =>
        Assert.True(result.ExitCode == 0, result.Output + result.Error);

    private (string Name, string Hash)[] DatabaseSnapshot() =>
        _temp.GetFiles("index*").OrderBy(file => file.Name, StringComparer.Ordinal)
            .Select(file => (file.Name, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file.FullName)))))
            .ToArray();

    private static (DateTime Creation, DateTime LastWrite) GetTimestamps(string path) =>
        (File.GetCreationTimeUtc(path), File.GetLastWriteTimeUtc(path));

    private static string WritePhoto(DirectoryInfo directory, string name)
    {
        var path = Path.Combine(directory.FullName, name);
        File.WriteAllBytes(path, Convert.FromBase64String(SqliteWorkflowTests.JpegWithExif));
        return path;
    }

    public void Dispose()
    {
        _timeout.Dispose();
        _temp.Delete(recursive: true);
    }
}
