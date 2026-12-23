using Microsoft.Extensions.Logging;

namespace Organizer.Application.Services;

public enum IndexOutcome
{
    New,
    Updated,
    Unchanged,
    Failed
}

public interface IPhotoFileIndexer
{
    Task<IndexOutcome> IndexFileAsync(string filePath, CancellationToken cancellationToken);
}

public class PhotoFileIndexer(
    IFileDataExtractorService fileDataExtractorService,
    ILogger<PhotoFileIndexer> logger,
    IPhotoFileStore photoFileStore) : IPhotoFileIndexer
{
    private readonly IFileDataExtractorService fileDataExtractorService = fileDataExtractorService;
    private readonly ILogger<PhotoFileIndexer> logger = logger;
    private readonly IPhotoFileStore photoFileStore = photoFileStore;

    public async Task<IndexOutcome> IndexFileAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            // Stat before reading so a file modified mid-read is detected as changed on the next run.
            var fileInfo = new FileInfo(filePath);
            var fileSize = fileInfo.Length;
            var lastWriteTimeUtc = fileInfo.LastWriteTimeUtc;

            var stored = await photoFileStore.FindStateAsync(filePath, cancellationToken);
            if (stored is not null && stored.FileSize == fileSize && stored.LastWriteTimeUtc == lastWriteTimeUtc)
            {
                return IndexOutcome.Unchanged;
            }

            var file = await fileDataExtractorService.ExtractFileDataAsync(filePath, cancellationToken);
            file.LastWriteTimeUtc = lastWriteTimeUtc;
            await photoFileStore.CreateOrUpdateAsync(file, cancellationToken);
            return stored is null ? IndexOutcome.New : IndexOutcome.Updated;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index file {FilePath}, skipping", filePath);
        }

        return IndexOutcome.Failed;
    }
}
