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

public class FileCreatedDateUpdater : IFileCreatedDateUpdater
{
    private readonly IServiceScopeFactory scopeFactory;
    private readonly ILogger<FileCreatedDateUpdater> logger;
    private readonly IOptions<OrganizerOptions> options;

    public FileCreatedDateUpdater(IServiceScopeFactory scopeFactory,
        ILogger<FileCreatedDateUpdater> logger, IOptions<OrganizerOptions> options)
    {
        this.scopeFactory = scopeFactory;
        this.logger = logger;
        this.options = options;
    }
    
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
            await Parallel.ForEachAsync(files, new ParallelOptions
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = options.Value.MaxDegreeOfParallelism
            }, async (file, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (await UpdateFileAsync(file, token))
                {
                    Interlocked.Increment(ref updated);
                }

                Interlocked.Increment(ref processed);
            });
        }

        var elapsed = stopwatch.Elapsed.TotalSeconds;
        logger.LogInformation("File date updates: updated {Updated} of {Processed} files in {ElapsedSeconds:F3} s ({FilesPerSecond:F2} files/sec)",
            updated, processed, elapsed, elapsed > 0 ? processed / elapsed : 0);
    }

    private async Task<bool> UpdateFileAsync(FileData fileData, CancellationToken stoppingToken)
    {
        try
        {
            File.SetCreationTime(fileData.FilePath, fileData.PhotoTaken);

            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var photoFile = await context.PhotoFiles.FirstOrDefaultAsync(x => x.Id == fileData.Id, stoppingToken);
            if (photoFile is null)
            {
                logger.LogWarning("File {FilePath} no longer exists in the database, skipping", fileData.FilePath);
                return false;
            }

            photoFile.FileCreated = fileData.PhotoTaken;
            await context.SaveChangesAsync(stoppingToken);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update created date for file {FilePath}, skipping", fileData.FilePath);
            return false;
        }
    }

    private record FileData(Guid Id, string FilePath, DateTime PhotoTaken);
}