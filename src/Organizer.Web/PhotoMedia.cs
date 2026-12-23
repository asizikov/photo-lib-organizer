using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.WebP;
using Organizer.Domain.Entities;

namespace Organizer.Web;

public sealed class PhotoMedia(ILogger<PhotoMedia> logger)
{
    private static readonly Dictionary<string, string> PreviewTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".heic"] = "image/heic",
        [".heif"] = "image/heif"
    };

    internal static readonly string[] PreviewExtensions = PreviewTypes.Keys.ToArray();

    public PhotoComparison Describe(PhotoFile file)
    {
        var path = file.FilePath;
        if (!IsLocalPath(path))
        {
            return new PhotoComparison(file, null, null);
        }

        var extension = Path.GetExtension(path).ToLowerInvariant();
        var previewType = PreviewTypes.GetValueOrDefault(extension);
        if (previewType is null && extension is not (".tif" or ".tiff"))
        {
            return new PhotoComparison(file, null, null);
        }

        try
        {
            using var stream = File.OpenRead(path);
            var directories = ImageMetadataReader.ReadMetadata(stream);
            var resolution = directories.Select(directory => directory switch
            {
                JpegDirectory jpeg => Dimensions(jpeg, JpegDirectory.TagImageWidth, JpegDirectory.TagImageHeight),
                PngDirectory png => Dimensions(png, PngDirectory.TagImageWidth, PngDirectory.TagImageHeight),
                WebPDirectory webp => Dimensions(webp, WebPDirectory.TagImageWidth, WebPDirectory.TagImageHeight),
                ExifSubIfdDirectory exif => Dimensions(exif, ExifDirectoryBase.TagExifImageWidth, ExifDirectoryBase.TagExifImageHeight),
                ExifIfd0Directory exif => Dimensions(exif, ExifDirectoryBase.TagImageWidth, ExifDirectoryBase.TagImageHeight),
                _ => null
            }).FirstOrDefault(dimensions => dimensions is not null);
            return new PhotoComparison(file, resolution, previewType);
        }
        catch (ImageProcessingException ex)
        {
            logger.LogWarning(ex, "Could not read image dimensions for {PhotoId}", file.Id);
            return new PhotoComparison(file, null, previewType);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not open photo {PhotoId}", file.Id);
            return new PhotoComparison(file, null, null);
        }
    }

    public IResult Preview(string path)
    {
        if (!IsLocalPath(path) || !PreviewTypes.TryGetValue(Path.GetExtension(path), out var contentType))
        {
            return Results.NotFound();
        }

        try
        {
            return Results.File(File.OpenRead(path), contentType);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not open an indexed photo preview");
            return Results.NotFound();
        }
    }

    private static bool IsLocalPath(string path) => Path.IsPathFullyQualified(path) &&
        !(OperatingSystem.IsWindows() && (path.StartsWith(@"\\", StringComparison.Ordinal) ||
                                         path.StartsWith("//", StringComparison.Ordinal)));

    private static string? Dimensions(MetadataExtractor.Directory directory, int widthTag, int heightTag) =>
        directory.TryGetInt32(widthTag, out var width) && width > 0 &&
        directory.TryGetInt32(heightTag, out var height) && height > 0
            ? $"{width} × {height} px" : null;
}

public sealed record PhotoComparison(PhotoFile File, string? Resolution, string? PreviewContentType)
{
    public bool RequiresHeifDecoder => PreviewContentType is "image/heic" or "image/heif";
}
