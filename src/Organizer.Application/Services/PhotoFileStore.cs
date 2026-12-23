using Microsoft.EntityFrameworkCore;
using Organizer.Domain.Entities;
using Organizer.Infrastructure.Persistence;

namespace Organizer.Application.Services;

public interface IPhotoFileStore
{
    Task<Guid> CreateOrUpdateAsync(PhotoFile file, CancellationToken cancellationToken);
}

public class PhotoFileStore : IPhotoFileStore
{
    private readonly IApplicationDbContext dbContext;

    public PhotoFileStore(IApplicationDbContext dbContext)
    {
        this.dbContext = dbContext;
    }

    public async Task<Guid> CreateOrUpdateAsync(PhotoFile file, CancellationToken cancellationToken)
    {
        var existingFile = await dbContext.PhotoFiles.FirstOrDefaultAsync(f => f.FilePath == file.FilePath,
            cancellationToken: cancellationToken);
        if (existingFile is null)
        {
            dbContext.PhotoFiles.Add(file);
        }
        else
        {
            existingFile.FileName = file.FileName;
            existingFile.FileExtension = file.FileExtension;
            existingFile.FileSize = file.FileSize;
            existingFile.FileDescription = file.FileDescription;
            existingFile.PhotoTaken = file.PhotoTaken;
            existingFile.FileCreated = file.FileCreated;
            existingFile.Hash = file.Hash;
            existingFile.Latitude = file.Latitude;
            existingFile.Longitude = file.Longitude;
            existingFile.Location = file.Location;

            dbContext.PhotoFiles.Update(existingFile);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return existingFile?.Id ?? file.Id;
    }
}