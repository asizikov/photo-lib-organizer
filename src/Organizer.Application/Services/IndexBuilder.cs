using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public record IndexRunResult(long New, long Updated, long Unchanged, long Failed, long Pruned)
{
    public static readonly IndexRunResult Empty = new(0, 0, 0, 0, 0);

    public long Processed => New + Updated + Unchanged + Failed;
    public int UnreadableDirectories { get; init; }
}

public interface IIndexBuilder
{
    Task<IndexRunResult> BuildIndexAsync(IReadOnlyList<string> sourceDirectories, CancellationToken stoppingToken);
    Task<IndexRunResult> PreviewAsync(IReadOnlyList<string> sourceDirectories, bool databaseExists,
        Dictionary<string, PhotoFile?>? changes, CancellationToken stoppingToken);
}

public class IndexBuilder(
    IServiceScopeFactory scopeFactory,
    ILogger<IndexBuilder> logger,
    IOptions<OrganizerOptions> options) : IIndexBuilder
{
    // Same filtering as the previous recursive enumeration (hidden/system entries skipped), but errors surface
    // so unreadable directories can be excluded from pruning instead of being silently skipped.
    private static readonly EnumerationOptions DirectoryEnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false
    };

    private readonly IServiceScopeFactory scopeFactory = scopeFactory;
    private readonly ILogger<IndexBuilder> logger = logger;
    private readonly IOptions<OrganizerOptions> options = options;

    public Task<IndexRunResult> BuildIndexAsync(IReadOnlyList<string> sourceDirectories, CancellationToken stoppingToken) =>
        RunAsync(sourceDirectories, dryRun: false, databaseExists: true, changes: null, stoppingToken);

    public Task<IndexRunResult> PreviewAsync(IReadOnlyList<string> sourceDirectories, bool databaseExists,
        Dictionary<string, PhotoFile?>? changes, CancellationToken stoppingToken) =>
        RunAsync(sourceDirectories, dryRun: true, databaseExists, changes, stoppingToken);

    private async Task<IndexRunResult> RunAsync(IReadOnlyList<string> sourceDirectories, bool dryRun, bool databaseExists,
        Dictionary<string, PhotoFile?>? changes, CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();
        var roots = new List<string>();
        // Missing roots are also protected from pruning by any other configured root that contains them.
        var unreadableDirectories = new List<string>();
        foreach (var sourceDirectory in sourceDirectories)
        {
            if (Directory.Exists(sourceDirectory))
            {
                roots.Add(sourceDirectory);
            }
            else
            {
                logger.LogWarning("Directory {Directory} is missing or inaccessible; skipping it and not pruning its index entries",
                    sourceDirectory);
                unreadableDirectories.Add(sourceDirectory);
            }
        }

        if (roots.Count == 0)
        {
            return IndexRunResult.Empty with { UnreadableDirectories = unreadableDirectories.Count };
        }

        Dictionary<string, StoredFileState> index = new(StringComparer.Ordinal);
        if (databaseExists)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            index = await scope.ServiceProvider.GetRequiredService<IPhotoFileStore>().LoadIndexAsync(stoppingToken);
        }

        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var files = roots.SelectMany(root => EnumeratePhotos(root, seenPaths, unreadableDirectories, stoppingToken));
        var counts = new long[Enum.GetValues<IndexOutcome>().Length];
        var batchSize = options.Value.WriteBatchSize;
        var progress = new FileProcessingProgress(logger, dryRun ? "Index preview" : "Indexing", batchSize);

        await BatchPipeline.RunAsync<PhotoFileWrite>(
            (writer, token) => Parallel.ForEachAsync(files, new ParallelOptions
            {
                CancellationToken = token,
                MaxDegreeOfParallelism = options.Value.MaxDegreeOfParallelism
            }, async (filePath, fileToken) =>
            {
                fileToken.ThrowIfCancellationRequested();
                var result = await ProcessFileAsync(filePath, index.GetValueOrDefault(filePath), fileToken);
                if (result.File is null)
                {
                    Interlocked.Increment(ref counts[(int)result.Outcome]);
                    progress.Advance();
                }
                else
                {
                    await writer.WriteAsync(new PhotoFileWrite(result.File, result.Outcome == IndexOutcome.New), fileToken);
                }
            }),
            async (batch, token) =>
            {
                if (!dryRun)
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IPhotoFileStore>().SaveBatchAsync(batch, token);
                }

                foreach (var write in batch)
                {
                    Interlocked.Increment(ref counts[(int)(write.IsNew ? IndexOutcome.New : IndexOutcome.Updated)]);
                    if (changes is not null)
                        changes[write.File.FilePath] = write.File;
                }
                progress.Advance(batch.Count);
            },
            (write, ex) =>
            {
                logger.LogError(ex, "Failed to save index entry for file {FilePath}, skipping", write.File.FilePath);
                Interlocked.Increment(ref counts[(int)IndexOutcome.Failed]);
                progress.Advance();
            },
            batchSize,
            stoppingToken);

        var stale = FindStaleEntries(roots, index, seenPaths, unreadableDirectories);
        if (changes is not null)
        {
            foreach (var path in stale.Keys)
                changes[path] = null;
        }

        var pruned = dryRun ? stale.Count : await PruneAsync(stale.Values, stoppingToken);
        return new IndexRunResult(
            counts[(int)IndexOutcome.New],
            counts[(int)IndexOutcome.Updated],
            counts[(int)IndexOutcome.Unchanged],
            counts[(int)IndexOutcome.Failed],
            pruned) { UnreadableDirectories = unreadableDirectories.Count };
    }

    // Parallel.ForEachAsync pulls from the source enumerator under a lock, so the collections are written serially.
    // A file under overlapping roots is yielded once.
    private IEnumerable<string> EnumeratePhotos(string root, HashSet<string> seenPaths,
        List<string> unreadableDirectories, CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] filesInDirectory;
            string[] subdirectories;
            try
            {
                filesInDirectory = Directory.GetFiles(directory, "*", DirectoryEnumerationOptions);
                // Directory symlinks are not followed, matching the previous recursive enumeration.
                subdirectories = Directory.GetDirectories(directory, "*", DirectoryEnumerationOptions)
                    .Where(subdirectory => !File.GetAttributes(subdirectory).HasFlag(FileAttributes.ReparsePoint))
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Directory {Directory} could not be read; skipping it and not pruning its index entries",
                    directory);
                unreadableDirectories.Add(directory);
                continue;
            }

            foreach (var subdirectory in subdirectories.Reverse())
            {
                pending.Push(subdirectory);
            }

            foreach (var file in filesInDirectory)
            {
                if (PhotoFileExtensions.IsSupported(Path.GetExtension(file)) && seenPaths.Add(file))
                {
                    yield return file;
                }
            }
        }
    }

    private static Dictionary<string, Guid> FindStaleEntries(IReadOnlyList<string> roots,
        Dictionary<string, StoredFileState> index, HashSet<string> seenPaths, List<string> unreadableDirectories)
    {
        var rootPrefixes = roots.Select(ToDirectoryPrefix).ToArray();
        var excludedPrefixes = unreadableDirectories.Select(ToDirectoryPrefix).ToArray();
        return index
            .Where(entry => !seenPaths.Contains(entry.Key)
                            && rootPrefixes.Any(prefix => entry.Key.StartsWith(prefix, StringComparison.Ordinal))
                            && !excludedPrefixes.Any(prefix => entry.Key.StartsWith(prefix, StringComparison.Ordinal)))
            .ToDictionary(entry => entry.Key, entry => entry.Value.Id, StringComparer.Ordinal);
    }

    private async Task<long> PruneAsync(IReadOnlyCollection<Guid> staleIds, CancellationToken stoppingToken)
    {
        if (staleIds.Count == 0)
        {
            return 0;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPhotoFileStore>().DeleteAsync(staleIds, stoppingToken);
    }

    private static string ToDirectoryPrefix(string directory) =>
        Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;

    private async Task<IndexedFile> ProcessFileAsync(string filePath, StoredFileState? stored,
        CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var indexer = scope.ServiceProvider.GetRequiredService<IPhotoFileIndexer>();
            return await indexer.IndexFileAsync(filePath, stored, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process file {FilePath}, skipping", filePath);
            return new IndexedFile(IndexOutcome.Failed);
        }
    }
}
