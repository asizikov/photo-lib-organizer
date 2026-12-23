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
    public async Task Duplicates_WithPendingWal_FailsWithoutTouchingIndexOrSidecars()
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

        var result = await RunAsync("duplicates");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("pending journal or WAL", result.Error);
        Assert.Equal(before, DatabaseSnapshot());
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
