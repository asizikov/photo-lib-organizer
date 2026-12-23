using Microsoft.Extensions.Logging;
using Moq;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace Organizer.Application.Tests.Services;

public sealed class PhotoFileIndexerTests : IDisposable
{
    private readonly Mock<IFileDataExtractorService> _fileDataExtractorService = new();
    private readonly Mock<IPhotoFileStore> _store = new();
    private readonly Mock<ILogger<PhotoFileIndexer>> _logger = new();
    private readonly PhotoFileIndexer _sut;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("photolib-indexer-");
    private readonly string _filePath;

    public PhotoFileIndexerTests()
    {
        _sut = new PhotoFileIndexer(
            _fileDataExtractorService.Object,
            _logger.Object,
            _store.Object);
        _filePath = Path.Combine(_root.FullName, "test.jpg");
        File.WriteAllText(_filePath, "content");
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task IndexFileAsync_NewFile_ExtractsAndSavesFileDataWithLastWriteTime()
    {
        var photoFile = new PhotoFile { FileName = "test.jpg", FilePath = _filePath };
        SetupExtraction(photoFile);

        var result = await _sut.IndexFileAsync(_filePath, CancellationToken.None);

        Assert.Equal(IndexOutcome.New, result);
        Assert.Equal(File.GetLastWriteTimeUtc(_filePath), photoFile.LastWriteTimeUtc);
        _store.Verify(x => x.CreateOrUpdateAsync(photoFile, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IndexFileAsync_UnchangedFile_SkipsExtractionAndSave()
    {
        SetupStoredState(new FileInfo(_filePath).Length, File.GetLastWriteTimeUtc(_filePath));

        var result = await _sut.IndexFileAsync(_filePath, CancellationToken.None);

        Assert.Equal(IndexOutcome.Unchanged, result);
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(x => x.CreateOrUpdateAsync(It.IsAny<PhotoFile>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<string> ChangedStates => ["size", "lastWrite", "missingLastWrite"];

    [Theory]
    [MemberData(nameof(ChangedStates))]
    public async Task IndexFileAsync_ChangedOrNotBackfilledFile_IsReindexed(string change)
    {
        var size = new FileInfo(_filePath).Length;
        var lastWrite = File.GetLastWriteTimeUtc(_filePath);
        SetupStoredState(
            change == "size" ? size + 1 : size,
            change switch
            {
                "lastWrite" => lastWrite.AddSeconds(-1),
                "missingLastWrite" => null,
                _ => lastWrite
            });
        var photoFile = new PhotoFile { FileName = "test.jpg", FilePath = _filePath };
        SetupExtraction(photoFile);

        var result = await _sut.IndexFileAsync(_filePath, CancellationToken.None);

        Assert.Equal(IndexOutcome.Updated, result);
        Assert.Equal(lastWrite, photoFile.LastWriteTimeUtc);
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(_filePath, It.IsAny<CancellationToken>()), Times.Once);
        _store.Verify(x => x.CreateOrUpdateAsync(photoFile, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IndexFileAsync_WhenSaveFails_ReturnsFailed()
    {
        SetupExtraction(new PhotoFile { FileName = "test.jpg", FilePath = _filePath });
        _store
            .Setup(x => x.CreateOrUpdateAsync(It.IsAny<PhotoFile>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DB error"));

        var result = await _sut.IndexFileAsync(_filePath, CancellationToken.None);

        Assert.Equal(IndexOutcome.Failed, result);
    }

    [Fact]
    public async Task IndexFileAsync_WhenExtractionFails_ReturnsFailedWithoutSaving()
    {
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("locked mid-run"));

        var result = await _sut.IndexFileAsync(_filePath, CancellationToken.None);

        Assert.Equal(IndexOutcome.Failed, result);
        _store.Verify(x => x.CreateOrUpdateAsync(It.IsAny<PhotoFile>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexFileAsync_WhenFileIsGone_ReturnsFailedWithoutExtracting()
    {
        var result = await _sut.IndexFileAsync(Path.Combine(_root.FullName, "gone.jpg"), CancellationToken.None);

        Assert.Equal(IndexOutcome.Failed, result);
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexFileAsync_WhenCancelled_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(It.IsAny<string>(), cts.Token))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sut.IndexFileAsync(_filePath, cts.Token));
    }

    [Fact]
    public async Task IndexFileAsync_PassesCancellationTokenToExtractorAndStore()
    {
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var photoFile = new PhotoFile { FileName = "test.jpg", FilePath = _filePath };
        _fileDataExtractorService.Setup(x => x.ExtractFileDataAsync(_filePath, token)).ReturnsAsync(photoFile);
        _store.Setup(x => x.CreateOrUpdateAsync(photoFile, token)).ReturnsAsync(Guid.NewGuid());

        await _sut.IndexFileAsync(_filePath, token);

        _store.Verify(x => x.FindStateAsync(_filePath, token), Times.Once);
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(_filePath, token), Times.Once);
        _store.Verify(x => x.CreateOrUpdateAsync(photoFile, token), Times.Once);
    }

    private void SetupExtraction(PhotoFile photoFile)
    {
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(_filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(photoFile);
        _store
            .Setup(x => x.CreateOrUpdateAsync(photoFile, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Guid.NewGuid());
    }

    private void SetupStoredState(long? size, DateTime? lastWriteTimeUtc) =>
        _store
            .Setup(x => x.FindStateAsync(_filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new StoredFileState(Guid.NewGuid(), size, lastWriteTimeUtc));
}
