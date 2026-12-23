using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;

namespace Organizer.Application.Services;

public record IndexRunResult(long New, long Updated, long Unchanged, long Failed, long Pruned)
{
    public static readonly IndexRunResult Empty = new(0, 0, 0, 0, 0);

    public long Processed => New + Updated + Unchanged + Failed;

    public static IndexRunResult operator +(IndexRunResult left, IndexRunResult right) => new(
        left.New + right.New,
        left.Updated + right.Updated,
        left.Unchanged + right.Unchanged,
        left.Failed + right.Failed,
        left.Pruned + right.Pruned);
}

public interface IIndexBuilder
{
    Task<IndexRunResult> BuildIndexAsync(string sourceDirectory, CancellationToken stoppingToken);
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

    public async Task<IndexRunResult> BuildIndexAsync(string sourceDirectory, CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(sourceDirectory))
        {
            logger.LogWarning("Directory {Directory} is missing or inaccessible; skipping it and not pruning its index entries",
                sourceDirectory);
            return IndexRunResult.Empty;
        }

        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var unreadableDirectories = new ConcurrentQueue<string>();
        var files = EnumerateFiles(sourceDirectory, seenPaths, unreadableDirectories);
        var counts = new long[Enum.GetValues<IndexOutcome>().Length];
        await Parallel.ForEachAsync(files, new ParallelOptions
        {
            CancellationToken = stoppingToken,
            MaxDegreeOfParallelism = options.Value.MaxDegreeOfParallelism
        }, async (filePath, token) =>
        {
            token.ThrowIfCancellationRequested();
            var outcome = await ProcessFileAsync(filePath, token);
            Interlocked.Increment(ref counts[(int)outcome]);
        });

        var pruned = await PruneAsync(sourceDirectory, seenPaths, unreadableDirectories, stoppingToken);
        return new IndexRunResult(
            counts[(int)IndexOutcome.New],
            counts[(int)IndexOutcome.Updated],
            counts[(int)IndexOutcome.Unchanged],
            counts[(int)IndexOutcome.Failed],
            pruned);
    }

    // Parallel.ForEachAsync pulls from the source enumerator under a lock, so the collections are written serially.
    private IEnumerable<string> EnumerateFiles(string root, HashSet<string> seenPaths,
        ConcurrentQueue<string> unreadableDirectories)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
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
                unreadableDirectories.Enqueue(directory);
                continue;
            }

            foreach (var subdirectory in subdirectories.Reverse())
            {
                pending.Push(subdirectory);
            }

            foreach (var file in filesInDirectory)
            {
                seenPaths.Add(file);
                yield return file;
            }
        }
    }

    private async Task<long> PruneAsync(string sourceDirectory, IReadOnlySet<string> seenPaths,
        IReadOnlyCollection<string> unreadableDirectories, CancellationToken stoppingToken)
    {
        if (unreadableDirectories.Contains(sourceDirectory))
        {
            return 0;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IPhotoFileStore>();
        return await store.PruneAsync(sourceDirectory, seenPaths, unreadableDirectories, stoppingToken);
    }

    private async Task<IndexOutcome> ProcessFileAsync(string filePath, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var indexer = scope.ServiceProvider.GetRequiredService<IPhotoFileIndexer>();
            return await indexer.IndexFileAsync(filePath, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process file {FilePath}, skipping", filePath);
            return IndexOutcome.Failed;
        }
    }
}
