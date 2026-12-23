using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Application.Persistence;

namespace Organizer.Application.Services;

public interface IFileCreatedDateUpdater
{
    Task UpdateFileCreatedDatesAsync(CancellationToken cancellationToken);
}

public class FileCreatedDateUpdater(
    IServiceScopeFactory scopeFactory,
    ILogger<FileCreatedDateUpdater> logger,
    IOptions<OrganizerOptions> options) : IFileCreatedDateUpdater
{
    private readonly IServiceScopeFactory scopeFactory = scopeFactory;
    private readonly ILogger<FileCreatedDateUpdater> logger = logger;
    private readonly IOptions<OrganizerOptions> options = options;

    public async Task UpdateFileCreatedDatesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var processed = 0L;
        var updated = 0L;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var files = context.PhotoFiles
                .AsNoTracking()
                .Where(x => x.PhotoTaken != x.FileCreated && x.PhotoTaken != null)
                .Select(x => new FileData(x.Id, x.FilePath, x.PhotoTaken!.Value))
                .AsAsyncEnumerable();
            await BatchPipeline.RunAsync<FileData>(
                (writer, token) => Parallel.ForEachAsync(files, new ParallelOptions
                {
                    CancellationToken = token,
                    MaxDegreeOfParallelism = options.Value.MaxDegreeOfParallelism
                }, async (file, fileToken) =>
                {
                    fileToken.ThrowIfCancellationRequested();
                    if (SetCreationTime(file))
                    {
                        await writer.WriteAsync(file, fileToken);
                    }

                    Interlocked.Increment(ref processed);
                }),
                async (batch, token) => Interlocked.Add(ref updated, await PersistFileCreatedAsync(batch, token)),
                (file, ex) => logger.LogError(ex, "Failed to persist created date for file {FilePath}, skipping", file.FilePath),
                options.Value.WriteBatchSize,
                cancellationToken);
        }

        var elapsed = stopwatch.Elapsed.TotalSeconds;
        logger.LogInformation("File date updates: updated {Updated} of {Processed} files in {ElapsedSeconds:F3} s ({FilesPerSecond:F2} files/sec)",
            updated, processed, elapsed, elapsed > 0 ? processed / elapsed : 0);
    }

    private bool SetCreationTime(FileData fileData)
    {
        try
        {
            File.SetCreationTime(fileData.FilePath, fileData.PhotoTaken);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update created date for file {FilePath}, skipping", fileData.FilePath);
            return false;
        }
    }

    private async Task<int> PersistFileCreatedAsync(IReadOnlyList<FileData> batch, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var updated = 0;
        foreach (var file in batch)
        {
            updated += await context.PhotoFiles
                .Where(x => x.Id == file.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.FileCreated, file.PhotoTaken), cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        var missing = batch.Count - updated;
        if (missing > 0)
        {
            logger.LogWarning("{Missing} files no longer exist in the database, skipping", missing);
        }

        return updated;
    }

    private record FileData(Guid Id, string FilePath, DateTime PhotoTaken);
}
