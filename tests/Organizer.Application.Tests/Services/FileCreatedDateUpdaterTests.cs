using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Organizer.Application.Configuration;
using Organizer.Application.Persistence;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace Organizer.Application.Tests.Services;

public sealed class FileCreatedDateUpdaterTests : IAsyncLifetime
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("photolib-dates-");
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_root.FullName, "index.db"),
            Pooling = false
        }.ToString();
        _provider = new ServiceCollection()
            .AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connectionString))
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = _provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();
        _root.Delete(recursive: true);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    public async Task UpdateFileCreatedDatesAsync_PersistsFileCreatedInBatchesAndSkipsFilesThatFail(int batchSize)
    {
        var photoTaken = new DateTime(2020, 1, 2, 3, 4, 5);
        var existing = Enumerable.Range(0, 3).Select(i =>
        {
            var path = Path.Combine(_root.FullName, $"photo{i}.jpg");
            File.WriteAllText(path, "content");
            return NewPhoto(path, photoTaken);
        }).ToArray();
        var missing = NewPhoto(Path.Combine(_root.FullName, "deleted.jpg"), photoTaken);
        await using (var scope = _provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.PhotoFiles.AddRange([.. existing, missing]);
            await context.SaveChangesAsync();
        }

        var sut = new FileCreatedDateUpdater(_provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<FileCreatedDateUpdater>.Instance,
            Options.Create(new OrganizerOptions { MaxDegreeOfParallelism = 2, WriteBatchSize = batchSize }));

        await sut.UpdateFileCreatedDatesAsync(CancellationToken.None);

        await using (var scope = _provider.CreateAsyncScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().PhotoFiles
                .AsNoTracking().ToDictionaryAsync(x => x.Id);
            Assert.All(existing, file => Assert.Equal(photoTaken, rows[file.Id].FileCreated));
            Assert.Null(rows[missing.Id].FileCreated);
        }
    }

    private static PhotoFile NewPhoto(string path, DateTime photoTaken) => new()
    {
        Id = Guid.NewGuid(),
        FilePath = path,
        FileName = Path.GetFileName(path),
        FileExtension = ".jpg",
        PhotoTaken = photoTaken
    };
}
