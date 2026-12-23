using System.Collections.Frozen;

namespace Organizer.Application.Services;

internal static class PhotoFileExtensions
{
    private static readonly FrozenSet<string> Supported =
        new[] { ".jpg", ".jpeg", ".heic", ".png" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsSupported(string extension) => Supported.Contains(extension);
}
