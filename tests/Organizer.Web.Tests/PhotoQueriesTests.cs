using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;
using Organizer.Domain.Entities;
using Organizer.Web;

namespace Organizer.Web.Tests;

public sealed class PhotoQueriesTests
{
    [Fact]
    public async Task SummaryAndPairUseExactHashGroupsAndStablePathOrder()
    {
        await using var db = await CreateIndexAsync();
        db.AddRange(Photo("c", "same"), Photo("b", "same"), Photo("a", "same"),
            Photo("one", "unique"), Photo("missing-hash-a", null), Photo("missing-hash-b", null));
        await db.SaveChangesAsync();
        var queries = new PhotoQueries(db);

        var summary = await queries.SummaryAsync(default);
        Assert.Equal(new LibrarySummary(6, 0, 1, 3), summary);
        Assert.Equal(2, summary.ExtraCopies);
        var group = Assert.Single((await queries.GroupsAsync(1, default)).Items);
        Assert.Equal("same", group.Hash);
        Assert.Equal(3, group.Count);

        var pair = Assert.IsType<DuplicatePair>(await queries.PairAsync("same", 3, default));
        Assert.Equal("a", pair.First.FileName);
        Assert.Equal("c", pair.Second.FileName);
        Assert.Null(await queries.PairAsync("unique", 2, default));
    }

    [Fact]
    public async Task WorldClustersBoundPayloadFor45000FilesAndCellPagesUseSameBounds()
    {
        await using var db = await CreateIndexAsync();
        await db.Database.ExecuteSqlRawAsync("""
            WITH RECURSIVE photos(i) AS (
                SELECT 1 UNION ALL SELECT i + 1 FROM photos WHERE i < 45000
            )
            INSERT INTO PhotoFiles (Id, FileName, FileExtension, FilePath, Latitude, Longitude)
            SELECT printf('00000000-0000-0000-0000-%012d', i), printf('Photo %05d', i), '.jpg',
                '/photos/' || i,
                CASE WHEN i <= 45 THEN 10 WHEN i = 46 THEN 90 ELSE (i % 160) - 80 END,
                CASE WHEN i <= 45 THEN 20 WHEN i = 46 THEN 180 ELSE (i % 360) - 180 END
            FROM photos;
            """);
        db.AddRange(Photo("missing-gps", null), new PhotoFile
        {
            Id = Guid.NewGuid(), FileName = "bad-gps", FilePath = "/photos/bad", Latitude = 99, Longitude = 20
        });
        await db.SaveChangesAsync();
        var queries = new PhotoQueries(db);
        var world = new MapViewport(-MapViewport.LatitudeLimit, -180, MapViewport.LatitudeLimit, 180);

        var clusters = await queries.ClustersAsync(world, default);
        Assert.InRange(clusters.Count, 2, 96);
        Assert.Equal(45000, clusters.Sum(cluster => cluster.Count));
        Assert.All(clusters, cluster => Assert.Null(cluster.PreviewId));
        Assert.Equal(45000, (await queries.SummaryAsync(default)).Geotagged);

        var closeUp = new MapViewport(9.9, 19.9, 10.1, 20.1);
        var cell = Assert.Single(await queries.ClustersAsync(closeUp, default));
        Assert.Equal(45, cell.Count);
        var second = await queries.MapFilesAsync(closeUp, cell.X, cell.Y, 2, default);
        var third = await queries.MapFilesAsync(closeUp, cell.X, cell.Y, 3, default);
        Assert.True(second.HasNext);
        Assert.Equal(20, second.Items.Count);
        Assert.False(third.HasNext);
        Assert.Equal(5, third.Items.Count);
        Assert.Equal("Photo 00041", third.Items[0].Name);
        Assert.Equal("/photos/41", third.Items[0].Path);
        Assert.Empty(await queries.ClustersAsync(new MapViewport(9.9, 20.1, 10.1, 20.2), default));
    }

    [Fact]
    public async Task MapFilesIncludePreviewIdsAndIndexedMetadata()
    {
        await using var db = await CreateIndexAsync();
        var video = Photo("a-video", null);
        video.FileExtension = ".mov";
        video.Latitude = video.Longitude = 0.5;
        var photo = Photo("b-photo", null);
        photo.FileExtension = ".HEIC";
        photo.Latitude = photo.Longitude = 0.5;
        photo.PhotoTaken = new DateTime(2026, 8, 15, 16, 30, 0);
        photo.Location = "Near Paris, Ile-de-France, France";
        var otherCell = Photo("other-video", null);
        otherCell.FileExtension = ".mov";
        otherCell.Latitude = otherCell.Longitude = 8.5;
        db.AddRange(video, photo, otherCell);
        await db.SaveChangesAsync();
        var queries = new PhotoQueries(db);
        var viewport = new MapViewport(0, 0, 10, 10);

        var clusters = await queries.ClustersAsync(viewport, default, includePreviews: true);
        var sharedCell = Assert.Single(clusters, cluster => cluster.Count == 2);
        Assert.Equal(photo.Id, Guid.Parse(sharedCell.PreviewId!));
        Assert.Null(Assert.Single(clusters, cluster => cluster.Count == 1).PreviewId);

        var files = (await queries.MapFilesAsync(viewport, sharedCell.X, sharedCell.Y, 1, default)).Items;
        Assert.Collection(files,
            file =>
            {
                Assert.Null(file.PreviewId);
                Assert.Null(file.PhotoTaken);
                Assert.Null(file.Location);
            },
            file =>
            {
                Assert.Equal(photo.Id, Guid.Parse(file.PreviewId!));
                Assert.Equal(photo.PhotoTaken, file.PhotoTaken);
                Assert.Equal(photo.Location, file.Location);
            });
    }

    private static PhotoFile Photo(string name, string? hash) => new()
    {
        Id = Guid.NewGuid(), FileName = name, FileExtension = ".jpg", FilePath = "/photos/" + name, Hash = hash
    };

    private static async Task<ApplicationDbContext> CreateIndexAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite("Data Source=:memory:").Options;
        var db = new ApplicationDbContext(options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();
        return db;
    }
}
