using Microsoft.Extensions.Logging;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public enum IndexOutcome
{
    New,
    Updated,
    Unchanged,
    Failed
}

/// <summary>The outcome for one file and, for new or updated files, the entity to persist.</summary>
public record IndexedFile(IndexOutcome Outcome, PhotoFile? File = null);

public interface IPhotoFileIndexer
{
    Task<IndexedFile> IndexFileAsync(string filePath, StoredFileState? stored, CancellationToken cancellationToken);
}

public class PhotoFileIndexer(
    IFileDataExtractorService fileDataExtractorService,
    ILogger<PhotoFileIndexer> logger) : IPhotoFileIndexer
{
    private readonly IFileDataExtractorService fileDataExtractorService = fileDataExtractorService;
    private readonly ILogger<PhotoFileIndexer> logger = logger;

    public async Task<IndexedFile> IndexFileAsync(string filePath, StoredFileState? stored,
        CancellationToken cancellationToken)
    {
        try
        {
            // Stat before reading so a file modified mid-read is detected as changed on the next run.
            var fileInfo = new FileInfo(filePath);
            var fileSize = fileInfo.Length;
            var lastWriteTimeUtc = fileInfo.LastWriteTimeUtc;

            if (stored is not null && stored.FileSize == fileSize && stored.LastWriteTimeUtc == lastWriteTimeUtc)
            {
                return new IndexedFile(IndexOutcome.Unchanged);
            }

            var file = await fileDataExtractorService.ExtractFileDataAsync(filePath, cancellationToken);
            file.LastWriteTimeUtc = lastWriteTimeUtc;
            if (stored is null)
            {
                return new IndexedFile(IndexOutcome.New, file);
            }

            file.Id = stored.Id;
            return new IndexedFile(IndexOutcome.Updated, file);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index file {FilePath}, skipping", filePath);
        }

        return new IndexedFile(IndexOutcome.Failed);
    }
}
