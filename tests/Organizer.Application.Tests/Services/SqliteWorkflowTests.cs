using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Organizer.Application.Configuration;
using Organizer.Application.DependencyInjection;
using Organizer.Application.Persistence;
using Organizer.Application.Services;
using Organizer.Domain.Entities;

namespace Organizer.Application.Tests.Services;

public class SqliteWorkflowTests
{
    // Synthetic 1x1 grayscale JPEG with DateTimeOriginal = 2018:05:06 07:08:09.
    internal const string JpegWithExif =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/4QBIRXhpZgAATU0AKgAAAAgAAYdpAAQAAAABAAAAGgAAAAAAAZADAAIAAAAUAAAALAAAAAAyMDE4OjA1OjA2IDA3OjA4OjA5AP/bAEMACAYGBwYFCAcHBwkJCAoMFA0MCwsMGRITDxQdGh8eHRocHCAkLicgIiwjHBwoNyksMDE0NDQfJzk9ODI8LjM0Mv/AAAsIAAEAAQEBEQD/xAAfAAABBQEBAQEBAQAAAAAAAAAAAQIDBAUGBwgJCgv/xAC1EAACAQMDAgQDBQUEBAAAAX0BAgMABBEFEiExQQYTUWEHInEUMoGRoQgjQrHBFVLR8CQzYnKCCQoWFxgZGiUmJygpKjQ1Njc4OTpDREVGR0hJSlNUVVZXWFlaY2RlZmdoaWpzdHV2d3h5eoOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4eLj5OXm5+jp6vHy8/T19vf4+fr/2gAIAQEAAD8A9Ir/2Q==";

    [Fact]
    public async Task Workflow_IndexesNestedImagesAndUpdatesExistingRowsOnRerun()
    {
        var temp = Directory.CreateTempSubdirectory("organizer-sqlite-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            var photos = temp.CreateSubdirectory("photos");
            var nested = photos.CreateSubdirectory("nested");
            var jpeg = Convert.FromBase64String(JpegWithExif);
            var hash = Convert.ToBase64String(MD5.HashData(jpeg));
            var photoTaken = new DateTime(2018, 5, 6, 7, 8, 9);
            var paths = Enumerable.Range(0, 64)
                .Select(i => Path.Combine(i % 2 == 0 ? photos.FullName : nested.FullName, $"photo-{i}.jpg"))
                .ToArray();
            foreach (var path in paths)
            {
                await File.WriteAllBytesAsync(path, jpeg, timeout.Token);
            }
            await File.WriteAllTextAsync(Path.Combine(photos.FullName, "corrupt.jpg"), "not a JPEG", timeout.Token);

            var databasePath = Path.Combine(temp.FullName, "index.db");
            var connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString();
            var rows = await RunWorkflowAsync(photos.FullName, connectionString, timeout.Token);

            Assert.True(File.Exists(databasePath));
            Assert.Equal(paths.Order(StringComparer.Ordinal), rows.Select(row => row.FilePath));
            Assert.All(rows, row =>
            {
                Assert.NotEqual(Guid.Empty, row.Id);
                Assert.Equal(hash, row.Hash);
                Assert.Equal(photoTaken, row.PhotoTaken);
                // Linux does not support setting file birth time through File.SetCreationTime.
                if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
                {
                    Assert.Equal(photoTaken, row.FileCreated);
                    Assert.Equal(photoTaken, File.GetCreationTime(row.FilePath));
                }
            });

            var rerun = await RunWorkflowAsync(photos.FullName, connectionString, timeout.Token);
            Assert.Equal(rows.Select(row => (row.FilePath, row.Id, row.Hash, row.PhotoTaken)),
                rerun.Select(row => (row.FilePath, row.Id, row.Hash, row.PhotoTaken)));

            using var host = CreateHost(photos.FullName, connectionString);
            await using var scope = host.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IPhotoFileStore>();
            var original = rows[0];
            var distinctPath = Path.Combine(Path.GetDirectoryName(original.FilePath)!,
                Path.GetFileName(original.FilePath).ToUpperInvariant());
            var distinct = new PhotoFile
            {
                FilePath = distinctPath,
                FileName = Path.GetFileName(distinctPath),
                FileExtension = ".JPG",
                Latitude = 12.123456789,
                Longitude = -98.987654321
            };
            await store.SaveBatchAsync([new PhotoFileWrite(distinct, IsNew: true)], timeout.Token);
            Assert.NotEqual(original.Id, distinct.Id);
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persisted = await context.PhotoFiles.AsNoTracking().SingleAsync(row => row.FilePath == distinctPath, timeout.Token);
            Assert.Equal(distinct.Id, persisted.Id);
            Assert.Equal(distinct.Latitude, persisted.Latitude);
            Assert.Equal(distinct.Longitude, persisted.Longitude);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static async Task<PhotoFile[]> RunWorkflowAsync(string photoDirectory, string connectionString,
        CancellationToken cancellationToken)
    {
        var result = await RunCliAsync(Path.GetDirectoryName(photoDirectory)!, connectionString, cancellationToken,
            $"--{OrganizerOptions.Key}:DirectoriesToProcess:0", photoDirectory);
        // The corrupt input is reported but does not prevent indexing or fixing other photos.
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("1 failed", result.Output);

        using var host = CreateHost(photoDirectory, connectionString);
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await context.PhotoFiles.AsNoTracking().OrderBy(row => row.FilePath).ToArrayAsync(cancellationToken);
    }

    internal static async Task<(int ExitCode, string Output, string Error)> RunCliAsync(string workingDirectory,
        string connectionString, CancellationToken cancellationToken, params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(IndexBuilder).Assembly.Location);
        start.ArgumentList.Add($"--ConnectionStrings:PhotolibOrganizerDb={connectionString}");
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start organizer.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
    }

    private static IHost CreateHost(string photoDirectory, string connectionString)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PhotolibOrganizerDb"] = connectionString,
            [$"{OrganizerOptions.Key}:DirectoriesToProcess:0"] = photoDirectory,
            [$"{OrganizerOptions.Key}:MaxDegreeOfParallelism"] = "10"
        });
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
        builder.Services.AddApplication(builder.Configuration);
        return builder.Build();
    }
}
