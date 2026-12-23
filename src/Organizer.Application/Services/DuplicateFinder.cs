using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;

namespace Organizer.Application.Services;

internal sealed class DuplicateFinder(ApplicationDbContext context)
{
    public IAsyncEnumerable<DuplicateFile> FindAsync()
    {
        var files = context.PhotoFiles.AsNoTracking();
        var duplicates = files.Where(file => file.Hash != null)
            .GroupBy(file => file.Hash)
            .Where(group => group.Count() > 1)
            .Select(group => new { Hash = group.Key, Count = group.Count() });

        return (from file in files
                join duplicate in duplicates on file.Hash equals duplicate.Hash
                orderby duplicate.Hash, file.FilePath
                select new DuplicateFile(duplicate.Hash!, duplicate.Count, file.FileSize, file.FilePath)).AsAsyncEnumerable();
    }
}

internal sealed record DuplicateFile(string Hash, int CopyCount, long? Size, string Path);
