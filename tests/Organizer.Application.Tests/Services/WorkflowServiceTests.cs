using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Organizer.Application.Configuration;
using Organizer.Application.Services;

namespace Organizer.Application.Tests.Services;

public class WorkflowServiceTests
{
    private readonly Mock<IIndexBuilder> _indexBuilder = new();
    private readonly Mock<IFileCreatedDateUpdater> _dateUpdater = new();
    private readonly Mock<ILogger<WorkflowService>> _logger = new();
    private readonly Mock<IHostApplicationLifetime> _hostApplicationLifetime = new();

    private WorkflowService CreateService(string[] directories)
    {
        var options = Options.Create(new OrganizerOptions
        {
            DirectoriesToProcess = directories
        });
        return new WorkflowService(_indexBuilder.Object, _dateUpdater.Object, _logger.Object,
            _hostApplicationLifetime.Object, options);
    }

    [Fact]
    public async Task ExecuteAsync_BuildsIndexForAllDirectoriesInOneRun()
    {
        // Arrange
        using var service = CreateService(["/photos/dir1", "/photos/dir2"]);

        _indexBuilder
            .Setup(x => x.BuildIndexAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IndexRunResult(1, 0, 0, 0, 0));
        _dateUpdater
            .Setup(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var cts = new CancellationTokenSource();

        // Act
        await service.StartAsync(cts.Token);
        await service.ExecuteTask!;

        // Assert
        _indexBuilder.Verify(
            x => x.BuildIndexAsync(It.Is<IReadOnlyList<string>>(dirs => dirs.SequenceEqual(new[] { "/photos/dir1", "/photos/dir2" })),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_UpdatesFileCreatedDates()
    {
        // Arrange
        using var service = CreateService(["/photos/dir1"]);

        _indexBuilder
            .Setup(x => x.BuildIndexAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IndexRunResult(1, 0, 0, 0, 0));
        _dateUpdater
            .Setup(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var cts = new CancellationTokenSource();

        // Act
        await service.StartAsync(cts.Token);
        await service.ExecuteTask!;

        // Assert
        _dateUpdater.Verify(
            x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_StopsApplicationAfterCompletion()
    {
        // Arrange
        using var service = CreateService([]);

        _dateUpdater
            .Setup(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var cts = new CancellationTokenSource();

        // Act
        await service.StartAsync(cts.Token);
        await service.ExecuteTask!;

        // Assert
        _hostApplicationLifetime.Verify(x => x.StopApplication(), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_WithNoDirectories_StillUpdatesFileCreatedDatesAndStops()
    {
        // Arrange
        using var service = CreateService([]);

        _dateUpdater
            .Setup(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var cts = new CancellationTokenSource();

        // Act
        await service.StartAsync(cts.Token);
        await service.ExecuteTask!;

        // Assert
        _indexBuilder.Verify(x => x.BuildIndexAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()), Times.Never);
        _dateUpdater.Verify(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _hostApplicationLifetime.Verify(x => x.StopApplication(), Times.Once);
    }
}
