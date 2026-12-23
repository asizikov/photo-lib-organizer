using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Microsoft.Extensions.Logging;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public class FileDataExtractorService(IFileNameParser fileNameParser, ILogger<FileDataExtractorService> logger)
    : IFileDataExtractorService
{
    private static readonly FrozenSet<string> KnownPhotoExtensions =
        new[] { ".jpg", ".jpeg", ".heic", ".png" }.ToFrozenSet(StringComparer.Ordinal);

    private readonly IFileNameParser fileNameParser = fileNameParser;
    private readonly ILogger<FileDataExtractorService> logger = logger;

    public async Task<PhotoFile> ExtractFileDataAsync(string filePath, CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(filePath);

        var photoFileEntity = new PhotoFile
        {
            FileName = Path.GetFileName(filePath),
            FileExtension = Path.GetExtension(filePath),
            FilePath = filePath,
            FileSize = fileInfo.Length,
            FileCreated = fileInfo.CreationTime,
        };

        if (KnownPhotoExtensions.Contains(fileInfo.Extension.ToLower()))
        {
            // Extract date from EXIF data
            try
            {
                await using var fileStream = fileInfo.OpenRead();
                var metadata = ImageMetadataReader.ReadMetadata(fileStream);

                var exifSubIfdDirectory = metadata.OfType<ExifSubIfdDirectory>().FirstOrDefault();
                if (exifSubIfdDirectory is not null)
                {
                    var dateDescription = exifSubIfdDirectory.GetDescription(ExifDirectoryBase.TagDateTimeOriginal);

                    if (DateTime.TryParseExact(dateDescription, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var date))
                    {
                        photoFileEntity.PhotoTaken = date;
                    }
                }

                // Extract location from exif data
                var gpsDirectory = metadata.OfType<GpsDirectory>().FirstOrDefault();
                if (gpsDirectory is not null && gpsDirectory.TryGetGeoLocation(out var geoLocation) && !geoLocation.IsZero)
                {
                    photoFileEntity.Latitude = geoLocation.Latitude;
                    photoFileEntity.Longitude = geoLocation.Longitude;
                }
            }
            catch (Exception ex) when (ex is not ImageProcessingException)
            {
                logger.LogError(ex, "failed to extract metadata for file {FilePath}", filePath);
            }
        }

        photoFileEntity.PhotoTaken ??= fileNameParser.ExtractDateFromFileName(fileInfo.Name);
        if (photoFileEntity.PhotoTaken is null)
        {
            logger.LogWarning("failed to extract date from file {FilePath}", filePath);
        }

        photoFileEntity.Hash = await CalculateFileHashAsync(fileInfo, cancellationToken);

        return photoFileEntity;
    }

    private async Task<string?> CalculateFileHashAsync(FileInfo fileInfo, CancellationToken cancellationToken)
    {
        await using var fileStream = fileInfo.OpenRead();
        using var md5 = MD5.Create();
        var hash = await md5.ComputeHashAsync(fileStream, cancellationToken);
        return Convert.ToBase64String(hash);
    }
}