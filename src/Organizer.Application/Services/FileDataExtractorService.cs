using System.Collections.Frozen;
using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Organizer.Application.Configuration;
using Organizer.Domain.Entities;

namespace Organizer.Application.Services;

public class FileDataExtractorService(
    IFileNameParser fileNameParser,
    ILogger<FileDataExtractorService> logger,
    IConfiguration? configuration)
    : IFileDataExtractorService
{
    private static readonly FrozenSet<string> KnownPhotoExtensions =
        new[] { ".jpg", ".jpeg", ".heic", ".png" }.ToFrozenSet(StringComparer.Ordinal);

    private const int DefaultBufferLimit = 64 * 1024 * 1024;

    private readonly IFileNameParser fileNameParser = fileNameParser;
    private readonly ILogger<FileDataExtractorService> logger = logger;
    private readonly int bufferLimit = GetBufferLimit(configuration);

    public FileDataExtractorService(IFileNameParser fileNameParser, ILogger<FileDataExtractorService> logger)
        : this(fileNameParser, logger, null)
    {
    }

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

        var isPhoto = KnownPhotoExtensions.Contains(fileInfo.Extension.ToLower());
        if (isPhoto && bufferLimit > 0 && photoFileEntity.FileSize <= bufferLimit)
        {
            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var length = stream.Length;
            if (length <= bufferLimit)
            {
                var buffer = ArrayPool<byte>.Shared.Rent((int)length);
                try
                {
                    var bytes = buffer.AsMemory(0, (int)length);
                    await stream.ReadExactlyAsync(bytes, cancellationToken);
                    if (stream.Length != length)
                    {
                        throw new IOException("The file size changed while reading the photo.");
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    using var metadataStream = new MemoryStream(buffer, 0, bytes.Length, writable: false);
                    ExtractMetadata(fileInfo, photoFileEntity, metadataStream);
                    ApplyDateFallback(fileInfo, photoFileEntity);
                    cancellationToken.ThrowIfCancellationRequested();
                    photoFileEntity.Hash = Convert.ToBase64String(MD5.HashData(bytes.Span));
                    return photoFileEntity;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            ExtractMetadata(fileInfo, photoFileEntity, stream);
        }
        else if (isPhoto)
        {
            ExtractMetadata(fileInfo, photoFileEntity);
        }

        ApplyDateFallback(fileInfo, photoFileEntity);
        photoFileEntity.Hash = await CalculateFileHashAsync(fileInfo, cancellationToken);
        return photoFileEntity;
    }

    private void ExtractMetadata(FileInfo fileInfo, PhotoFile photoFileEntity, Stream? stream = null)
    {
        try
        {
            using var fileStream = stream is null ? fileInfo.OpenRead() : null;
            var metadata = ImageMetadataReader.ReadMetadata(stream ?? fileStream!);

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

            var gpsDirectory = metadata.OfType<GpsDirectory>().FirstOrDefault();
            if (gpsDirectory is not null && gpsDirectory.TryGetGeoLocation(out var geoLocation) && !geoLocation.IsZero)
            {
                photoFileEntity.Latitude = geoLocation.Latitude;
                photoFileEntity.Longitude = geoLocation.Longitude;
            }
        }
        catch (Exception ex) when (ex is not (ImageProcessingException or OperationCanceledException))
        {
            logger.LogError(ex, "failed to extract metadata for file {FilePath}", photoFileEntity.FilePath);
        }
    }

    private void ApplyDateFallback(FileInfo fileInfo, PhotoFile photoFileEntity)
    {
        photoFileEntity.PhotoTaken ??= fileNameParser.ExtractDateFromFileName(fileInfo.Name);
        if (photoFileEntity.PhotoTaken is null)
        {
            logger.LogWarning("failed to extract date from file {FilePath}", photoFileEntity.FilePath);
        }
    }

    private static int GetBufferLimit(IConfiguration? configuration)
    {
        const string key = $"{OrganizerOptions.Key}:SingleReadBufferLimitBytes";
        var limit = configuration?.GetValue(key, DefaultBufferLimit) ?? DefaultBufferLimit;
        if (limit < 0 || limit > Array.MaxLength)
        {
            throw new ArgumentOutOfRangeException(key, limit, $"Expected a value from 0 through {Array.MaxLength}.");
        }

        return limit;
    }

    private async Task<string?> CalculateFileHashAsync(FileInfo fileInfo, CancellationToken cancellationToken)
    {
        await using var fileStream = fileInfo.OpenRead();
        using var md5 = MD5.Create();
        var hash = await md5.ComputeHashAsync(fileStream, cancellationToken);
        return Convert.ToBase64String(hash);
    }
}