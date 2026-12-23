using Microsoft.Extensions.Logging;
using Moq;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace PhotoLib.Organizer.Application.Tests.Services;

public class PhotoFileIndexerTests
{
    private readonly Mock<IFileDataExtractorService> _fileDataExtractorService;
    private readonly Mock<IPhotoFileStore> _store;
    private readonly Mock<ILogger<PhotoFileIndexer>> _logger;
    private readonly PhotoFileIndexer _sut;

    public PhotoFileIndexerTests()
    {
        _fileDataExtractorService = new Mock<IFileDataExtractorService>();
        _store = new Mock<IPhotoFileStore>();
        _logger = new Mock<ILogger<PhotoFileIndexer>>();
        _sut = new PhotoFileIndexer(
            _fileDataExtractorService.Object,
            _logger.Object,
            _store.Object);
    }

    [Fact]
    public async Task IndexFileAsync_ExtractsAndSavesFileData()
    {
        // Arrange
        var filePath = "/photos/test.jpg";
        var photoFile = new PhotoFile
        {
            Id = Guid.NewGuid(),
            FileName = "test.jpg",
            FilePath = filePath
        };
        var expectedId = Guid.NewGuid();

        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(photoFile);

        _store
            .Setup(x => x.CreateOrUpdateAsync(photoFile, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedId);

        // Act
        var result = await _sut.IndexFileAsync(filePath, CancellationToken.None);

        // Assert
        Assert.Equal(expectedId, result);
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(filePath, It.IsAny<CancellationToken>()), Times.Once);
        _store.Verify(x => x.CreateOrUpdateAsync(photoFile, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IndexFileAsync_WhenSaveFails_ReturnsEmptyGuid()
    {
        // Arrange
        var filePath = "/photos/test.jpg";
        var photoFile = new PhotoFile
        {
            FileName = "test.jpg",
            FilePath = filePath
        };

        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(photoFile);

        _store
            .Setup(x => x.CreateOrUpdateAsync(It.IsAny<PhotoFile>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("DB error"));

        // Act
        var result = await _sut.IndexFileAsync(filePath, CancellationToken.None);

        // Assert
        Assert.Equal(Guid.Empty, result);
    }

    [Fact]
    public async Task IndexFileAsync_WhenExtractionFails_ReturnsEmptyGuidWithoutSaving()
    {
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FileNotFoundException("deleted mid-run"));

        var result = await _sut.IndexFileAsync("/photos/gone.jpg", CancellationToken.None);

        Assert.Equal(Guid.Empty, result);
        _store.Verify(x => x.CreateOrUpdateAsync(It.IsAny<PhotoFile>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IndexFileAsync_WhenCancelled_PropagatesOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(It.IsAny<string>(), cts.Token))
            .ThrowsAsync(new OperationCanceledException(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _sut.IndexFileAsync("/photos/test.jpg", cts.Token));
    }

    [Fact]
    public async Task IndexFileAsync_PassesCancellationTokenToExtractorAndStore()
    {
        // Arrange
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var filePath = "/photos/test.jpg";
        var photoFile = new PhotoFile { FileName = "test.jpg", FilePath = filePath };

        _fileDataExtractorService
            .Setup(x => x.ExtractFileDataAsync(filePath, token))
            .ReturnsAsync(photoFile);

        _store
            .Setup(x => x.CreateOrUpdateAsync(photoFile, token))
            .ReturnsAsync(Guid.NewGuid());

        // Act
        await _sut.IndexFileAsync(filePath, token);

        // Assert
        _fileDataExtractorService.Verify(x => x.ExtractFileDataAsync(filePath, token), Times.Once);
        _store.Verify(x => x.CreateOrUpdateAsync(photoFile, token), Times.Once);
    }
}
