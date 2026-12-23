using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Organizer.Application.Configuration;
using Organizer.Application.Services;

namespace PhotoLib.Organizer.Application.Tests.Services;

public class WorkflowServiceTests
{
    private readonly Mock<IIndexBuilder> _indexBuilder;
    private readonly Mock<IFileCreatedDateUpdater> _dateUpdater;
    private readonly Mock<ILogger<WorkflowService>> _logger;
    private readonly Mock<IHostApplicationLifetime> _hostApplicationLifetime;

    public WorkflowServiceTests()
    {
        _indexBuilder = new Mock<IIndexBuilder>();
        _dateUpdater = new Mock<IFileCreatedDateUpdater>();
        _logger = new Mock<ILogger<WorkflowService>>();
        _hostApplicationLifetime = new Mock<IHostApplicationLifetime>();
    }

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
    public async Task ExecuteAsync_BuildsIndexForEachDirectory()
    {
        // Arrange
        var dirs = new[] { "/photos/dir1", "/photos/dir2" };
        using var service = CreateService(dirs);

        _indexBuilder
            .Setup(x => x.BuildIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _dateUpdater
            .Setup(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var cts = new CancellationTokenSource();

        // Act
        await service.StartAsync(cts.Token);
        await service.ExecuteTask!;

        // Assert
        _indexBuilder.Verify(
            x => x.BuildIndexAsync("/photos/dir1", It.IsAny<CancellationToken>()),
            Times.Once);
        _indexBuilder.Verify(
            x => x.BuildIndexAsync("/photos/dir2", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_UpdatesFileCreatedDates()
    {
        // Arrange
        using var service = CreateService(new[] { "/photos/dir1" });

        _indexBuilder
            .Setup(x => x.BuildIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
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
        using var service = CreateService(Array.Empty<string>());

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
        using var service = CreateService(Array.Empty<string>());

        _dateUpdater
            .Setup(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        using var cts = new CancellationTokenSource();

        // Act
        await service.StartAsync(cts.Token);
        await service.ExecuteTask!;

        // Assert
        _indexBuilder.Verify(x => x.BuildIndexAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _dateUpdater.Verify(x => x.UpdateFileCreatedDatesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _hostApplicationLifetime.Verify(x => x.StopApplication(), Times.Once);
    }
}
