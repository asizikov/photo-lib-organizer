using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Application.Persistence;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace Organizer.Application.Tests.Services;

public sealed class IncrementalIndexingTests : IAsyncLifetime
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("photolib-incremental-");
    private readonly CountingExtractor _extractor = new();
    private readonly RecordingStoreHooks _storeHooks = new();
    private readonly CancelAfterSaveInterceptor _interceptor = new();
    private ServiceProvider _provider = null!;
    private string _photos = null!;

    public async Task InitializeAsync()
    {
        _photos = _temp.CreateSubdirectory("photos").FullName;
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_temp.FullName, "index.db"),
            Pooling = false
        }.ToString();
        _provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connectionString).AddInterceptors(_interceptor))
            .AddSingleton<IFileDataExtractorService>(_extractor)
            .AddScoped<PhotoFileStore>()
            .AddScoped<IPhotoFileStore>(sp => new RecordingStore(sp.GetRequiredService<PhotoFileStore>(), _storeHooks))
            .AddScoped<IPhotoFileIndexer, PhotoFileIndexer>()
            .AddSingleton(typeof(Microsoft.Extensions.Logging.ILogger<>), typeof(NullLogger<>))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await WithContextAsync(context => context.Database.MigrateAsync());
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        RestorePermissions(_temp.FullName);
        _temp.Delete(recursive: true);
    }

    [Fact]
    public async Task Rerun_SkipsUnchangedFiles_ReindexesModifiedFiles_AndPrunesDeletedFiles()
    {
        var keep = CreateFile("keep.jpg");
        var modify = CreateFile(Path.Combine("nested", "modify.jpg"));
        var delete = CreateFile(Path.Combine("nested", "delete.jpg"));

        Assert.Equal(new IndexRunResult(New: 3, 0, 0, 0, 0), await BuildIndexAsync());
        Assert.Equal(3, _extractor.Calls);

        _extractor.Reset();
        Assert.Equal(new IndexRunResult(0, 0, Unchanged: 3, 0, 0), await BuildIndexAsync());
        Assert.Equal(0, _extractor.Calls);

        var originalHash = (await GetRowAsync(modify))!.Hash;
        await File.AppendAllTextAsync(modify, " changed");
        File.Delete(delete);
        _extractor.Reset();

        Assert.Equal(new IndexRunResult(0, Updated: 1, Unchanged: 1, 0, Pruned: 1), await BuildIndexAsync());
        Assert.Equal([modify], _extractor.Paths);
        var modified = await GetRowAsync(modify);
        Assert.NotEqual(originalHash, modified!.Hash);
        Assert.Equal(File.GetLastWriteTimeUtc(modify), modified.LastWriteTimeUtc);
        Assert.Null(await GetRowAsync(delete));
        Assert.NotNull(await GetRowAsync(keep));
    }

    [Fact]
    public async Task Rerun_PrunesLegacyNonPhotoRowsWithoutReadingOrDeletingTheirFiles()
    {
        var photo = CreateFile("photo.JPG");
        var cache = Path.Combine(_photos, "thumbnail.ithmb");
        await File.WriteAllTextAsync(cache, "cache");
        await WithContextAsync(async context =>
        {
            context.PhotoFiles.Add(new PhotoFile
            {
                FilePath = cache,
                FileName = Path.GetFileName(cache),
                FileExtension = Path.GetExtension(cache)
            });
            await context.SaveChangesAsync();
        });

        var changes = new Dictionary<string, PhotoFile?>(StringComparer.Ordinal);
        var preview = await CreateBuilder().PreviewAsync([_photos], databaseExists: true, changes, CancellationToken.None);

        Assert.Equal(new IndexRunResult(New: 1, 0, 0, 0, Pruned: 1), preview);
        Assert.Equal([photo], _extractor.Paths);
        Assert.Null(changes[cache]);
        Assert.NotNull(await GetRowAsync(cache));

        _extractor.Reset();
        Assert.Equal(preview, await BuildIndexAsync());
        Assert.Equal([photo], _extractor.Paths);
        Assert.Null(await GetRowAsync(cache));
        Assert.NotNull(await GetRowAsync(photo));
        Assert.True(File.Exists(cache));
    }

    [Fact]
    public async Task MissingRoot_IsNotPruned()
    {
        var file = CreateFile("photo.jpg");
        await BuildIndexAsync();

        Directory.Delete(_photos, recursive: true);

        Assert.Equal(IndexRunResult.Empty with { UnreadableDirectories = 1 }, await BuildIndexAsync());
        Assert.NotNull(await GetRowAsync(file));
    }

    [Fact]
    public async Task UnreadableSubdirectory_AndFailedFiles_AreNotPruned()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
        {
            return; // Requires POSIX permissions enforced for the current user.
        }

        var locked = CreateFile(Path.Combine("locked", "photo.jpg"));
        var failing = CreateFile("failing.jpg");
        await BuildIndexAsync();

        File.SetUnixFileMode(Path.GetDirectoryName(locked)!, UnixFileMode.None);
        await File.AppendAllTextAsync(failing, " changed");
        _extractor.FailingPath = failing;

        Assert.Equal(new IndexRunResult(0, 0, 0, Failed: 1, Pruned: 0) { UnreadableDirectories = 1 },
            await BuildIndexAsync());
        Assert.NotNull(await GetRowAsync(locked));
        Assert.NotNull(await GetRowAsync(failing));
    }

    [Fact]
    public async Task Prune_DoesNotTouchSiblingDirectoryWithSharedPrefix()
    {
        var sibling = Directory.CreateDirectory(_photos + "-other").FullName;
        var siblingFile = Path.Combine(sibling, "photo.jpg");
        WriteJpeg(siblingFile, "sibling");
        await BuildIndexAsync(sibling);
        CreateFile("photo.jpg");

        Assert.Equal(new IndexRunResult(New: 1, 0, 0, 0, Pruned: 0), await BuildIndexAsync());
        Assert.NotNull(await GetRowAsync(siblingFile));
    }

    [Fact]
    public async Task RowsFromBeforeTheMigration_AreReindexedAndBackfilled()
    {
        var file = CreateFile("legacy.jpg");
        await WithContextAsync(async context =>
        {
            var migrator = context.GetService<IMigrator>();
            await migrator.MigrateAsync("20261223120901_InitialSqlite");
            var info = new FileInfo(file);
            await context.Database.ExecuteSqlAsync(
                $"INSERT INTO PhotoFiles (Id, FileName, FileExtension, FilePath, FileSize) VALUES ({Guid.NewGuid().ToString().ToUpperInvariant()}, {info.Name}, {info.Extension}, {file}, {info.Length})");
            await migrator.MigrateAsync();
        });
        Assert.Null((await GetRowAsync(file))!.LastWriteTimeUtc);

        Assert.Equal(new IndexRunResult(0, Updated: 1, 0, 0, 0), await BuildIndexAsync());
        Assert.Equal(File.GetLastWriteTimeUtc(file), (await GetRowAsync(file))!.LastWriteTimeUtc);

        _extractor.Reset();
        Assert.Equal(new IndexRunResult(0, 0, Unchanged: 1, 0, 0), await BuildIndexAsync());
        Assert.Equal(0, _extractor.Calls);
    }

    [Fact]
    public async Task Writes_AreSavedInBatchesOfTheConfiguredSize()
    {
        for (var i = 0; i < 5; i++)
        {
            CreateFile($"{i}.jpg");
        }

        Assert.Equal(new IndexRunResult(New: 5, 0, 0, 0, 0), await BuildIndexAsync(batchSize: 2));

        Assert.Equal([1, 2, 2], _storeHooks.BatchSizes.Order());
        Assert.Equal(5, await CountRowsAsync());
    }

    [Fact]
    public async Task OneFailingRow_DoesNotLoseTheRestOfItsBatch()
    {
        var paths = Enumerable.Range(0, 4).Select(i => CreateFile($"{i}.jpg")).ToArray();
        var extractionFailure = CreateFile("unreadable.jpg");
        _extractor.FailingPath = extractionFailure;
        _storeHooks.FailWhenBatchContains = paths[1];

        Assert.Equal(new IndexRunResult(New: 3, 0, 0, Failed: 2, 0), await BuildIndexAsync(batchSize: 10));

        Assert.Null(await GetRowAsync(paths[1]));
        Assert.Null(await GetRowAsync(extractionFailure));
        foreach (var path in paths.Except([paths[1]]))
        {
            Assert.NotNull(await GetRowAsync(path));
        }
    }

    [Fact]
    public async Task CancellationBeforeCommit_RollsBackTheInFlightBatchAndSkipsPruning()
    {
        var stale = CreateFile("stale.jpg");
        await BuildIndexAsync();
        File.Delete(stale);
        for (var i = 0; i < 6; i++)
        {
            CreateFile($"{i}.jpg");
        }

        using var cancellation = new CancellationTokenSource();
        _interceptor.Arm(cancellation, afterSaves: 2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BuildIndexAsync(batchSize: 2, token: cancellation.Token));

        // Only the first batch committed; the second was saved but cancelled before commit.
        Assert.Equal(1 + 2, await CountRowsAsync());
        Assert.NotNull(await GetRowAsync(stale));
    }

    private Task<IndexRunResult> BuildIndexAsync(string? root = null, int batchSize = 500,
        CancellationToken token = default) =>
        CreateBuilder(batchSize).BuildIndexAsync([root ?? _photos], token);

    private IndexBuilder CreateBuilder(int batchSize = 500) =>
        new(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<IndexBuilder>.Instance,
            Options.Create(new OrganizerOptions { MaxDegreeOfParallelism = 4, WriteBatchSize = batchSize }));

    private async Task<int> CountRowsAsync()
    {
        var count = 0;
        await WithContextAsync(async context => count = await context.PhotoFiles.CountAsync());
        return count;
    }

    private async Task<PhotoFile?> GetRowAsync(string path)
    {
        PhotoFile? row = null;
        await WithContextAsync(async context =>
            row = await context.PhotoFiles.AsNoTracking().SingleOrDefaultAsync(x => x.FilePath == path));
        return row;
    }

    private async Task WithContextAsync(Func<ApplicationDbContext, Task> action)
    {
        await using var scope = _provider.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private string CreateFile(string relativePath)
    {
        var path = Path.Combine(_photos, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteJpeg(path, relativePath);
        return path;
    }

    // Trailing bytes after the JPEG end marker give each file a distinct size and hash.
    private static void WriteJpeg(string path, string suffix) =>
        File.WriteAllBytes(path, [.. Convert.FromBase64String(SqliteWorkflowTests.JpegWithExif), .. System.Text.Encoding.UTF8.GetBytes(suffix)]);

    private static void RestorePermissions(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directories = Directory.EnumerateDirectories(root, "*",
            new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 });
        foreach (var directory in directories.ToArray())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private sealed class RecordingStoreHooks
    {
        public ConcurrentQueue<int> BatchSizes { get; } = new();

        public string? FailWhenBatchContains { get; set; }
    }

    private sealed class RecordingStore(PhotoFileStore inner, RecordingStoreHooks hooks) : IPhotoFileStore
    {
        public Task<Dictionary<string, StoredFileState>> LoadIndexAsync(CancellationToken cancellationToken) =>
            inner.LoadIndexAsync(cancellationToken);

        public Task SaveBatchAsync(IReadOnlyList<PhotoFileWrite> writes, CancellationToken cancellationToken)
        {
            if (writes.Any(write => write.File.FilePath == hooks.FailWhenBatchContains))
            {
                throw new DbUpdateException("simulated constraint failure");
            }

            hooks.BatchSizes.Enqueue(writes.Count);
            return inner.SaveBatchAsync(writes, cancellationToken);
        }

        public Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
            inner.DeleteAsync(ids, cancellationToken);
    }

    private sealed class CancelAfterSaveInterceptor : SaveChangesInterceptor
    {
        private CancellationTokenSource? _cancellation;
        private int _remaining;

        public void Arm(CancellationTokenSource cancellation, int afterSaves)
        {
            _remaining = afterSaves;
            _cancellation = cancellation;
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (_cancellation is not null && Interlocked.Decrement(ref _remaining) == 0)
            {
                await _cancellation.CancelAsync();
            }

            return result;
        }
    }

    private sealed class CountingExtractor : IFileDataExtractorService
    {
        private readonly FileDataExtractorService _inner =
            new(new FileNameParser(), NullLogger<FileDataExtractorService>.Instance);

        private ConcurrentQueue<string> _paths = new();

        public string? FailingPath { get; set; }

        public int Calls => _paths.Count;

        public string[] Paths => [.. _paths];

        public void Reset() => _paths = new ConcurrentQueue<string>();

        public Task<PhotoFile> ExtractFileDataAsync(string filePath, CancellationToken cancellationToken)
        {
            _paths.Enqueue(filePath);
            return filePath == FailingPath
                ? throw new IOException("simulated read failure")
                : _inner.ExtractFileDataAsync(filePath, cancellationToken);
        }
    }
}
