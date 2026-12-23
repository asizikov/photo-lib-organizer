using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;

namespace Organizer.Application.Services;

public interface IIndexBuilder
{
    Task<(long Processed, long Indexed)> BuildIndexAsync(string sourceDirectory, CancellationToken stoppingToken);
}

public class IndexBuilder : IIndexBuilder
{
    private static readonly EnumerationOptions FileEnumerationOptions = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true
    };

    private readonly IServiceScopeFactory scopeFactory;
    private readonly ILogger<IndexBuilder> logger;
    private readonly IOptions<OrganizerOptions> options;

    public IndexBuilder(IServiceScopeFactory scopeFactory, ILogger<IndexBuilder> logger,
        IOptions<OrganizerOptions> options)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
        this.options = options;
    }

    public async Task<(long Processed, long Indexed)> BuildIndexAsync(string sourceDirectory,
        CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();
        var files = Directory.EnumerateFiles(sourceDirectory, "*", FileEnumerationOptions);
        var processed = 0L;
        var indexed = 0L;
        await Parallel.ForEachAsync(files, new ParallelOptions
        {
            CancellationToken = stoppingToken,
            MaxDegreeOfParallelism = options.Value.MaxDegreeOfParallelism
        }, async (filePath, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (await ProcessFileAsync(filePath, token))
            {
                Interlocked.Increment(ref indexed);
            }

            Interlocked.Increment(ref processed);
        });

        return (processed, indexed);
    }

    private async Task<bool> ProcessFileAsync(string filePath, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var indexer = scope.ServiceProvider.GetRequiredService<IPhotoFileIndexer>();
            var id = await indexer.IndexFileAsync(filePath, stoppingToken);
            return id != Guid.Empty;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to process file {FilePath}, skipping", filePath);
            return false;
        }
    }
}