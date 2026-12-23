using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Organizer.Web.Pages;

public sealed class IndexModel(PhotoQueries photos) : PageModel
{
    public LibrarySummary Summary { get; private set; } = new(0, 0, 0, 0);

    public async Task OnGetAsync(CancellationToken ct) => Summary = await photos.SummaryAsync(ct);
}
