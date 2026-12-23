using System.Security.Cryptography;
using MetadataExtractor;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Organizer.Application.Configuration;
using Organizer.Application.Services;
using Xunit;

namespace Organizer.Application.Tests.Services;

public sealed class FileDataExtractorServiceTests : IDisposable
{
    private const string Jpeg =
        "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4zNDL/2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAj/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAAAP/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/AJ/AB//Z";

    private const string ExifSegment =
        "/+EAukV4aWYAAE1NACoAAAAIAAKHaQAEAAAAAQAAACaIJQAEAAAAAQAAAEwAAAAAAAGQAwACAAAAFAAAADgAAAAAMjAyMTowMjowMyAwNDowNTowNgAABAABAAIAAAACTgAAAAACAAUAAAADAAAAggADAAIAAAACVwAAAAAEAAUAAAADAAAAmgAAAAAAAAAlAAAAAQAAAB4AAAABAAAAAAAAAAEAAAB6AAAAAQAAAA8AAAABAAAAAAAAAAE=";

    private readonly DirectoryInfo _directory = System.IO.Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4096)]
    public async Task ExtractFileDataAsync_JpegWithExif_PreservesHashDateAndLocation(int limit)
    {
        var jpeg = Convert.FromBase64String(Jpeg);
        byte[] withExif = [.. jpeg.AsSpan(0, 2), .. Convert.FromBase64String(ExifSegment), .. jpeg.AsSpan(2)];
        var path = WriteFile(".JPG", withExif);

        var result = await CreateService(limit).ExtractFileDataAsync(path, CancellationToken.None);

        Assert.Equal(ExpectedHash(path), result.Hash);
        Assert.Equal(new DateTime(2021, 2, 3, 4, 5, 6), result.PhotoTaken);
        Assert.Equal(37.5, result.Latitude);
        Assert.Equal(-122.25, result.Longitude);
    }

    [Theory]
    [InlineData(".jpeg", "jpeg")]
    [InlineData(".jpg", "truncated")]
    [InlineData(".txt", "non-image")]
    [InlineData(".bin", "empty")]
    public async Task ExtractFileDataAsync_NoExif_PreservesHashAndUsesFilename(string extension, string fixture)
    {
        var bytes = fixture switch
        {
            "jpeg" => Convert.FromBase64String(Jpeg),
            "truncated" => Convert.FromBase64String(Jpeg)[..^4],
            "non-image" => "arbitrary file contents"u8.ToArray(),
            _ => []
        };
        var path = WriteFile(extension, bytes);

        var result = await CreateService().ExtractFileDataAsync(path, CancellationToken.None);

        Assert.Equal(ExpectedHash(path), result.Hash);
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5), result.PhotoTaken);
        Assert.Null(result.Latitude);
        Assert.Null(result.Longitude);
    }

    [Fact]
    public async Task ExtractFileDataAsync_UnrecognizedImage_PropagatesProcessingException()
    {
        var path = WriteFile(".jpg", "not a recognized photo"u8.ToArray());

        await Assert.ThrowsAsync<ImageProcessingException>(() =>
            CreateService().ExtractFileDataAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task ExtractFileDataAsync_CanceledRead_PropagatesCancellation()
    {
        var path = WriteFile(".jpg", Convert.FromBase64String(Jpeg));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateService().ExtractFileDataAsync(path, new CancellationToken(canceled: true)));
    }

    private string WriteFile(string extension, byte[] bytes)
    {
        var path = Path.Combine(_directory.FullName, "2020-01-02 03-04-05" + extension);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string ExpectedHash(string path) => Convert.ToBase64String(MD5.HashData(File.ReadAllBytes(path)));

    private static FileDataExtractorService CreateService(int? limit = null)
    {
        if (limit is null)
        {
            return new FileDataExtractorService(new FileNameParser(), NullLogger<FileDataExtractorService>.Instance);
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{OrganizerOptions.Key}:SingleReadBufferLimitBytes"] = limit.ToString()
            })
            .Build();
        return new FileDataExtractorService(new FileNameParser(), NullLogger<FileDataExtractorService>.Instance, configuration);
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
