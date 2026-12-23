using Microsoft.Extensions.Logging;

namespace Organizer.Application.Services;

public interface IPhotoFileIndexer
{
    Task<Guid> IndexFileAsync(string filePath, CancellationToken cancellationToken);
}

public class PhotoFileIndexer(
    IFileDataExtractorService fileDataExtractorService,
    ILogger<PhotoFileIndexer> logger,
    IPhotoFileStore photoFileStore) : IPhotoFileIndexer
{
    private readonly IFileDataExtractorService fileDataExtractorService = fileDataExtractorService;
    private readonly ILogger<PhotoFileIndexer> logger = logger;
    private readonly IPhotoFileStore photoFileStore = photoFileStore;

    public async Task<Guid> IndexFileAsync(string filePath, CancellationToken cancellationToken)
    {
        try
        {
            var file = await fileDataExtractorService.ExtractFileDataAsync(filePath, cancellationToken);
            return await photoFileStore.CreateOrUpdateAsync(file, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to index file {FilePath}, skipping", filePath);
        }

        return Guid.Empty;
    }
}