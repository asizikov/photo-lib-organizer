using Microsoft.Extensions.Logging;
using Moq;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace Organizer.Application.Tests.Services;

public sealed class PhotoFileIndexerTests : IDisposable
{
    private readonly Mock<IFileDataExtractorService> _fileDataExtractorService = new();
    private readonly Mock<ILogger<PhotoFileIndexer>> _logger = new();
    private readonly PhotoFileIndexer _sut;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("photolib-indexer-");
    private readonly string _filePath;

    public PhotoFileIndexerTests()
    {
        _sut = new PhotoFileIndexer(_fileDataExtractorService.Object, _logger.Object);
        _filePath = Path.Combine(_root.FullName, "test.jpg");
        File.WriteAllText(_filePath, "content");
    }

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task IndexFileAsync_NewFile_ReturnsExtractedEntityWithLastWriteTime()
    {
        var photoFile = SetupExtraction();

        var result = await _sut.IndexFileAsync(_filePath, null, CancellationToken.None);

        Assert.Equal(new IndexedFile(IndexOutcome.New, photoFile), result);
        Assert.Equal(File.GetLastWriteTimeUtc(_filePath), photoFile.LastWriteTimeUtc);
    }

    [Fact]
    public async Task IndexFileAsync_UnchangedFile_SkipsExtraction()
    {
        var stored = new StoredFileState(Guid.NewGuid(), new FileInfo(_filePath).Length, File.GetLastWriteTimeUtc(_filePath));

        var result = await _sut.IndexFileAsync(_filePath, stored, CancellationToken.None);

        Assert.Equal(new IndexedFile(IndexOutcome.Unchanged), result);
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    public static TheoryData<string> ChangedStates => ["size", "lastWrite", "missingLastWrite"];

    [Theory]
    [MemberData(nameof(ChangedStates))]
    public async Task IndexFileAsync_ChangedOrNotBackfilledFile_ReturnsUpdatedEntityWithStoredId(string change)
    {
        var size = new FileInfo(_filePath).Length;
        var lastWrite = File.GetLastWriteTimeUtc(_filePath);
        var stored = new StoredFileState(
            Guid.NewGuid(),
            change == "size" ? size + 1 : size,
            change switch
            {
                "lastWrite" => lastWrite.AddSeconds(-1),
                "missingLastWrite" => null,
                _ => lastWrite
            });
        var photoFile = SetupExtraction();

        var result = await _sut.IndexFileAsync(_filePath, stored, CancellationToken.None);

        Assert.Equal(new IndexedFile(IndexOutcome.Updated, photoFile), result);
        Assert.Equal(stored.Id, photoFile.Id);
        Assert.Equal(lastWrite, photoFile.LastWriteTimeUtc);
    }

    [Fact]
    public async Task IndexFileAsync_WhenExtractionFails_ReturnsFailed()
    {
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("locked mid-run"));

        var result = await _sut.IndexFileAsync(_filePath, null, CancellationToken.None);

        Assert.Equal(new IndexedFile(IndexOutcome.Failed), result);
    }

    [Fact]
    public async Task IndexFileAsync_WhenFileIsGone_ReturnsFailedWithoutExtracting()
    {
        var result = await _sut.IndexFileAsync(Path.Combine(_root.FullName, "gone.jpg"), null, CancellationToken.None);

        Assert.Equal(IndexOutcome.Failed, result.Outcome);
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

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _sut.IndexFileAsync(_filePath, null, cts.Token));
    }

    private PhotoFile SetupExtraction()
    {
        var photoFile = new PhotoFile { FileName = "test.jpg", FilePath = _filePath };
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(_filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(photoFile);
        return photoFile;
    }
}
