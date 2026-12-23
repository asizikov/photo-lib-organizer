using System.Globalization;
using System.Text.RegularExpressions;

namespace Organizer.Application.Services;

public partial class FileNameParser : IFileNameParser
{
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2}$", RegexOptions.Compiled)]
    private static partial Regex StandardDateRegex();

    [GeneratedRegex(@"^photo_(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})$", RegexOptions.Compiled)]
    private static partial Regex PhotoRegex();

    [GeneratedRegex(@"^6tag_\d{6}-\d{6}$", RegexOptions.Compiled)]
    private static partial Regex SixTagRegex();

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2})_\d+$", RegexOptions.Compiled)]
    private static partial Regex WhatsAppRegex();

    [GeneratedRegex(@"^InstaWeather(_o|_NW)?_(\d{2}_\d{2}_\d{2}_\d{2}-\d{2}-\d{4})$", RegexOptions.Compiled)]
    private static partial Regex InstaWeatherRegex();

    public DateTime? ExtractDateFromFileName(string fileName)
    {
        var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
        if (StandardDateRegex().Match(fileNameWithoutExtension) is { Success: true } standardMatch)
        {
            if (DateTime.TryParseExact(standardMatch.Value, "yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                return date;
            }
        }
        else if (SixTagRegex().Match(fileNameWithoutExtension).Success)
        {
            var dateComponent = fileNameWithoutExtension.Substring(5, 13);
            if (DateTime.TryParseExact(dateComponent, "ddMMyy-HHmmss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                return date;
            }
        }
        else if (WhatsAppRegex().Match(fileNameWithoutExtension) is { Success: true } whatsAppMatch)
        {
            var dateComponent = whatsAppMatch.Groups[1].Value;
            if (DateTime.TryParseExact(dateComponent, "yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                return date;
            }
        }
        else if (InstaWeatherRegex().Match(fileNameWithoutExtension) is { Success: true } instaWeatherMatch)
        {
            var dateComponent = instaWeatherMatch.Groups[2].Value;
            if (DateTime.TryParseExact(dateComponent, "HH_mm_ss_dd-MM-yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                return date;
            }
        }
        else if (PhotoRegex().Match(fileNameWithoutExtension) is { Success: true } photoMatch)
        {
            var dateComponent = photoMatch.Groups[1].Value;
            if (DateTime.TryParseExact(dateComponent, "yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date))
            {
                return date;
            }
        }

        return null;
    }
}