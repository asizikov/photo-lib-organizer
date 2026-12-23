using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Organizer.Web.Pages;

public sealed class DuplicatesModel(PhotoQueries photos, PhotoMedia media) : PageModel
{
    public PageSlice<DuplicateGroup> Groups { get; private set; } = new([], false);
    public (PhotoComparison First, PhotoComparison Second, int Count)? Comparison { get; private set; }
    public int GroupPage { get; private set; }
    public string? Hash { get; private set; }
    public int Copy { get; private set; }

    public async Task<IActionResult> OnGetAsync(int groupPage = 1, string? hash = null, int copy = 2,
        CancellationToken ct = default)
    {
        if (!ModelState.IsValid || !PhotoQueries.IsValidPage(groupPage) || copy < 2)
        {
            return BadRequest("Invalid duplicate page or copy.");
        }

        GroupPage = groupPage;
        Copy = copy;
        Groups = await photos.GroupsAsync(groupPage, ct);
        Hash = hash ?? Groups.Items.FirstOrDefault()?.Hash;
        if (Hash is not null)
        {
            var pair = await photos.PairAsync(Hash, copy, ct);
            if (pair is null)
            {
                return NotFound("The duplicate group or copy is no longer in the index.");
            }

            Comparison = (media.Describe(pair.First), media.Describe(pair.Second), pair.Count);
        }

        return Page();
    }
}
