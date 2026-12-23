using System.Diagnostics;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Application.Persistence;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public interface IFileCreatedDateUpdater
{
    Task<long> UpdateFileCreatedDatesAsync(CancellationToken cancellationToken);
    Task PreviewAsync(bool databaseExists, IReadOnlyDictionary<string, PhotoFile?>? changes, TextWriter output, bool showFiles,
        CancellationToken cancellationToken);
}

public class FileCreatedDateUpdater(
    IServiceScopeFactory scopeFactory,
    ILogger<FileCreatedDateUpdater> logger,
    IOptions<OrganizerOptions> options) : IFileCreatedDateUpdater
{
    private readonly IServiceScopeFactory scopeFactory = scopeFactory;
    private readonly ILogger<FileCreatedDateUpdater> logger = logger;
    private readonly IOptions<OrganizerOptions> options = options;

    private static readonly Expression<Func<PhotoFile, bool>> NeedsDateFix =
        file => file.PhotoTaken != null && file.PhotoTaken != file.FileCreated;
    private static readonly Func<PhotoFile, bool> NeedsDateFixInMemory = NeedsDateFix.Compile();

    public async Task PreviewAsync(bool databaseExists, IReadOnlyDictionary<string, PhotoFile?>? changes,
        TextWriter output, bool showFiles, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var progress = new FileProcessingProgress(logger, "File date preview", options.Value.WriteBatchSize);
        if (databaseExists)
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var candidates = ProjectDates(context.PhotoFiles.AsNoTracking().Where(NeedsDateFix)
                .OrderBy(file => file.FilePath));
            await foreach (var file in candidates.AsAsyncEnumerable().WithCancellation(cancellationToken))
            {
                if (changes?.ContainsKey(file.FilePath) != true)
                    Report(file.FilePath, file.PhotoTaken);
            }
        }

        if (changes is not null)
        {
            foreach (var file in changes.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => entry.Value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (file is not null && NeedsDateFixInMemory(file))
                    Report(file.FilePath, file.PhotoTaken!.Value);
            }
        }

        output.WriteLine($"Would update {progress.Processed} file creation dates. File date preview elapsed: {stopwatch.Elapsed.TotalSeconds:F3} s");

        void Report(string path, DateTime date)
        {
            if (showFiles)
                output.WriteLine(FormattableString.Invariant($"Would set {path} to {date:O}"));
            progress.Advance();
        }
    }

    private static IQueryable<FileData> ProjectDates(IQueryable<PhotoFile> files) =>
        files.Select(file => new FileData(file.Id, file.FilePath, file.PhotoTaken!.Value));

    public async Task<long> UpdateFileCreatedDatesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        var batchSize = options.Value.WriteBatchSize;
        var progress = new FileProcessingProgress(logger, "File date updates", batchSize);
        var updated = 0L;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var files = ProjectDates(context.PhotoFiles.AsNoTracking().Where(NeedsDateFix)).AsAsyncEnumerable();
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

                    else
                    {
                        progress.Advance();
                    }
                }),
                async (batch, token) =>
                {
                    updated += await PersistFileCreatedAsync(batch, token);
                    progress.Advance(batch.Count);
                },
                (file, ex) =>
                {
                    logger.LogError(ex, "Failed to persist created date for file {FilePath}, skipping", file.FilePath);
                    progress.Advance();
                },
                batchSize,
                cancellationToken);
        }

        var elapsed = stopwatch.Elapsed.TotalSeconds;
        var processed = progress.Processed;
        logger.LogInformation("File date updates: updated {Updated} of {Processed} files in {ElapsedSeconds:F3} s ({FilesPerSecond:F2} files/sec)",
            updated, processed, elapsed, elapsed > 0 ? processed / elapsed : 0);
        return processed - updated;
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
