using Microsoft.EntityFrameworkCore;
using Organizer.Application.Persistence;
using Organizer.Domain.Entities;

namespace Organizer.Web;

public sealed class PhotoQueries(ApplicationDbContext db)
{
    public const int PageSize = 20;
    public static bool IsValidPage(int page) => page is > 0 and <= int.MaxValue / PageSize;

    private IQueryable<PhotoFile> Files => db.PhotoFiles.AsNoTracking();
    private IQueryable<PhotoFile> Geotagged => Files.Where(file =>
        file.Latitude >= -90 && file.Latitude <= 90 && file.Longitude >= -180 && file.Longitude <= 180);

    private IQueryable<DuplicateGroup> DuplicateGroups => Files
        .Where(file => file.Hash != null)
        .GroupBy(file => file.Hash)
        .Where(group => group.Count() > 1)
        .Select(group => new DuplicateGroup { Hash = group.Key!, Count = group.Count() });

    public async Task<LibrarySummary> SummaryAsync(CancellationToken ct)
    {
        var total = await Files.CountAsync(ct);
        var geotagged = await Geotagged.CountAsync(ct);
        var duplicates = await DuplicateGroups.GroupBy(_ => 1)
            .Select(groups => new { Groups = groups.Count(), Files = groups.Sum(group => group.Count) })
            .SingleOrDefaultAsync(ct);
        return new LibrarySummary(total, geotagged, duplicates?.Groups ?? 0, duplicates?.Files ?? 0);
    }

    public async Task<PageSlice<DuplicateGroup>> GroupsAsync(int page, CancellationToken ct) =>
        Slice(await DuplicateGroups.OrderByDescending(group => group.Count).ThenBy(group => group.Hash)
            .Skip((page - 1) * PageSize).Take(PageSize + 1).ToListAsync(ct));

    public async Task<DuplicatePair?> PairAsync(string hash, int copy, CancellationToken ct)
    {
        var files = Files.Where(file => file.Hash == hash).OrderBy(file => file.FilePath);
        var count = await files.CountAsync(ct);
        if (copy < 2 || copy > count)
        {
            return null;
        }

        var first = await files.FirstOrDefaultAsync(ct);
        var second = await files.Skip(copy - 1).FirstOrDefaultAsync(ct);
        return first is null || second is null ? null : new DuplicatePair(first, second, count);
    }

    public Task<string?> PathAsync(Guid id, CancellationToken ct) =>
        Files.Where(file => file.Id == id).Select(file => file.FilePath).SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<MapCluster>> ClustersAsync(MapViewport viewport, CancellationToken ct,
        bool includePreviews = false)
    {
        var clusters = await Cells(viewport, includePreviews).GroupBy(point => new { point.X, point.Y })
            .Select(cell => new MapCluster(cell.Key.X, cell.Key.Y, cell.Count(),
                cell.Average(point => point.Latitude), cell.Average(point => point.Longitude),
                cell.Min(point => point.PreviewId)))
            .ToListAsync(ct);
        return clusters;
    }

    public async Task<PageSlice<MapFile>> MapFilesAsync(MapViewport viewport, int x, int y, int page, CancellationToken ct) =>
        Slice(await Cells(viewport, includePreviews: true).Where(point => point.X == x && point.Y == y)
            .OrderBy(point => point.Name).ThenBy(point => point.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1)
            .Select(point => new MapFile(point.Name, point.Path, point.PhotoTaken, point.Location, point.PreviewId))
            .ToListAsync(ct));

    private IQueryable<CellPhoto> Cells(MapViewport viewport, bool includePreviews)
    {
        var (south, west, north, east) = viewport;
        var width = (east - west) / MapViewport.Columns;
        var height = (north - south) / MapViewport.Rows;

        var previewExtensions = PhotoMedia.PreviewExtensions;
        return Geotagged.Where(file => file.Longitude >= west && file.Longitude <= east &&
                (file.Latitude >= south || south == -MapViewport.LatitudeLimit) &&
                (file.Latitude <= north || north == MapViewport.LatitudeLimit))
            .Select(file => new CellPhoto
            {
                Id = file.Id,
                Name = file.FileName,
                Path = file.FilePath,
                PhotoTaken = file.PhotoTaken,
                Location = file.Location,
                PreviewId = includePreviews && previewExtensions.Contains(file.FileExtension.ToLower())
                    ? file.Id.ToString() : null,
                Longitude = file.Longitude!.Value,
                Latitude = Math.Max(-MapViewport.LatitudeLimit, Math.Min(file.Latitude!.Value, MapViewport.LatitudeLimit)),
                X = Math.Min(MapViewport.Columns - 1, (int)((file.Longitude.Value - west) / width)),
                Y = Math.Min(MapViewport.Rows - 1, (int)((Math.Max(file.Latitude.Value, south) - south) / height))
            });
    }

    private static PageSlice<T> Slice<T>(List<T> items) =>
        new(items.Take(PageSize).ToArray(), items.Count > PageSize);

    private sealed class CellPhoto
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string Path { get; init; } = "";
        public DateTime? PhotoTaken { get; init; }
        public string? Location { get; init; }
        public string? PreviewId { get; init; }
        public double Longitude { get; init; }
        public double Latitude { get; init; }
        public int X { get; init; }
        public int Y { get; init; }
    }
}

public readonly record struct MapViewport(double South, double West, double North, double East)
{
    public const double LatitudeLimit = 85.05112878;
    public const int Columns = 12;
    public const int Rows = 8;

    public bool IsValid => South >= -LatitudeLimit && North <= LatitudeLimit && North - South >= 0.000001 &&
                           West >= -180 && East <= 180 && East - West >= 0.000001;
}

public sealed record LibrarySummary(int Total, int Geotagged, int DuplicateGroups, int DuplicateFiles)
{
    public int ExtraCopies => DuplicateFiles - DuplicateGroups;
}

public sealed record DuplicateGroup
{
    public required string Hash { get; init; }
    public int Count { get; init; }
}

public sealed record DuplicatePair(PhotoFile First, PhotoFile Second, int Count);
public sealed record PageSlice<T>(IReadOnlyList<T> Items, bool HasNext);
public sealed record MapCluster(int X, int Y, int Count, double Latitude, double Longitude, string? PreviewId);
public sealed record MapFile(string Name, string Path, DateTime? PhotoTaken, string? Location, string? PreviewId);
