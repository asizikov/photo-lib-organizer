using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public record StoredFileState(Guid Id, long? FileSize, DateTime? LastWriteTimeUtc);

public record PhotoFileWrite(PhotoFile File, bool IsNew);

public interface IPhotoFileStore
{
    Task<Dictionary<string, StoredFileState>> LoadIndexAsync(CancellationToken cancellationToken);

    /// <summary>Inserts and updates the files in one transaction; nothing is written if any of them fails.</summary>
    Task SaveBatchAsync(IReadOnlyList<PhotoFileWrite> writes, CancellationToken cancellationToken);

    Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);
}

public class PhotoFileStore(ApplicationDbContext dbContext) : IPhotoFileStore
{
    private const int DeleteChunkSize = 500;

    private readonly ApplicationDbContext dbContext = dbContext;

    public async Task<Dictionary<string, StoredFileState>> LoadIndexAsync(CancellationToken cancellationToken)
    {
        var index = new Dictionary<string, StoredFileState>(StringComparer.Ordinal);
        var rows = dbContext.PhotoFiles
            .AsNoTracking()
            .Select(f => new { f.FilePath, State = new StoredFileState(f.Id, f.FileSize, f.LastWriteTimeUtc) })
            .AsAsyncEnumerable();
        await foreach (var row in rows.WithCancellation(cancellationToken))
        {
            index[row.FilePath] = row.State;
        }

        return index;
    }

    public async Task SaveBatchAsync(IReadOnlyList<PhotoFileWrite> writes, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var write in writes)
            {
                if (write.IsNew)
                {
                    dbContext.PhotoFiles.Add(write.File);
                }
                else
                {
                    dbContext.PhotoFiles.Update(write.File);
                }
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            // Keep the context reusable for an item-by-item retry after a failed batch.
            dbContext.ChangeTracker.Clear();
        }
    }

    public async Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return 0;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var deleted = 0;
        foreach (var chunk in ids.Chunk(DeleteChunkSize))
        {
            deleted += await dbContext.PhotoFiles.Where(f => chunk.Contains(f.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }
}
