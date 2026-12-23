using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;

namespace Organizer.Web.Tests;

public sealed class PhotoMediaTests
{
    [Theory]
    [InlineData(".HEIC", "image/heic")]
    [InlineData(".heif", "image/heif")]
    public void HeifPreviewStreamsOriginalBytes(string extension, string contentType)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}{extension}");
        byte[] original = [0, 0, 0, 16, 102, 116, 121, 112, 104, 101, 105, 99, 0, 0, 0, 0];
        File.WriteAllBytes(path, original);
        try
        {
            var media = new PhotoMedia(NullLogger<PhotoMedia>.Instance);
            var result = Assert.IsType<FileStreamHttpResult>(media.Preview(path));
            using var stream = result.FileStream;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            Assert.Equal(contentType, result.ContentType);
            Assert.Equal(original, buffer.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
