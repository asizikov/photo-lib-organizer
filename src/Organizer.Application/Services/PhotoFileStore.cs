using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public record StoredFileState(Guid Id, long? FileSize, DateTime? LastWriteTimeUtc);

public interface IPhotoFileStore
{
    Task<StoredFileState?> FindStateAsync(string filePath, CancellationToken cancellationToken);

    Task<Guid> CreateOrUpdateAsync(PhotoFile file, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes rows under <paramref name="rootDirectory"/> whose paths were not seen in the latest scan,
    /// except rows under <paramref name="excludedDirectories"/> (directories that could not be read).
    /// </summary>
    Task<int> PruneAsync(string rootDirectory, IReadOnlySet<string> seenPaths,
        IReadOnlyCollection<string> excludedDirectories, CancellationToken cancellationToken);
}

public class PhotoFileStore(ApplicationDbContext dbContext) : IPhotoFileStore
{
    private const int DeleteChunkSize = 500;

    private readonly ApplicationDbContext dbContext = dbContext;

    public Task<StoredFileState?> FindStateAsync(string filePath, CancellationToken cancellationToken) =>
        dbContext.PhotoFiles
            .AsNoTracking()
            .Where(f => f.FilePath == filePath)
            .Select(f => new StoredFileState(f.Id, f.FileSize, f.LastWriteTimeUtc))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<Guid> CreateOrUpdateAsync(PhotoFile file, CancellationToken cancellationToken)
    {
        var existingFile = await dbContext.PhotoFiles.FirstOrDefaultAsync(f => f.FilePath == file.FilePath,
            cancellationToken: cancellationToken);
        if (existingFile is null)
        {
            dbContext.PhotoFiles.Add(file);
        }
        else
        {
            existingFile.FileName = file.FileName;
            existingFile.FileExtension = file.FileExtension;
            existingFile.FileSize = file.FileSize;
            existingFile.LastWriteTimeUtc = file.LastWriteTimeUtc;
            existingFile.FileDescription = file.FileDescription;
            existingFile.PhotoTaken = file.PhotoTaken;
            existingFile.FileCreated = file.FileCreated;
            existingFile.Hash = file.Hash;
            existingFile.Latitude = file.Latitude;
            existingFile.Longitude = file.Longitude;
            existingFile.Location = file.Location;

            dbContext.PhotoFiles.Update(existingFile);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return existingFile?.Id ?? file.Id;
    }

    public async Task<int> PruneAsync(string rootDirectory, IReadOnlySet<string> seenPaths,
        IReadOnlyCollection<string> excludedDirectories, CancellationToken cancellationToken)
    {
        var rootPrefix = ToDirectoryPrefix(rootDirectory);
        var excludedPrefixes = excludedDirectories.Select(ToDirectoryPrefix).ToArray();

        // SQLite LIKE is case-insensitive, so re-check the prefix ordinally on the client.
        var candidates = await dbContext.PhotoFiles
            .AsNoTracking()
            .Where(f => f.FilePath.StartsWith(rootPrefix))
            .Select(f => new { f.Id, f.FilePath })
            .ToListAsync(cancellationToken);
        var staleIds = candidates
            .Where(f => f.FilePath.StartsWith(rootPrefix, StringComparison.Ordinal)
                        && !seenPaths.Contains(f.FilePath)
                        && !excludedPrefixes.Any(prefix => f.FilePath.StartsWith(prefix, StringComparison.Ordinal)))
            .Select(f => f.Id)
            .ToList();
        if (staleIds.Count == 0)
        {
            return 0;
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var deleted = 0;
        foreach (var chunk in staleIds.Chunk(DeleteChunkSize))
        {
            deleted += await dbContext.PhotoFiles.Where(f => chunk.Contains(f.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return deleted;
    }

    private static string ToDirectoryPrefix(string directory) =>
        Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
}
