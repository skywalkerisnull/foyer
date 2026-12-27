using Microsoft.AspNetCore.Components;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web.Components.Pages;

/// <summary>A panel about one category.</summary>
public abstract class CategoryPanelBase : ProsperaPage
{
    [Inject] protected ProsperaApiClient Api { get; set; } = null!;
    [CascadingParameter] protected HttpContext Context { get; set; } = null!;

    [Parameter] public string Id { get; set; } = "";

    /// <summary>Null while it is loading.</summary>
    protected Category? Category { get; private set; }
    /// <summary>How many rules give it.</summary>
    protected int Rules { get; private set; }

    protected string Self => $"/prospera/categories/{Id}";

    protected override async Task OnInitializedAsync()
    {
        var ct = Context.RequestAborted;
        var category = (await Api.ListCategoriesAsync(includeArchived: true, ct)).FirstOrDefault(c => c.Id == Id) ?? throw new ApiNotFoundException();
        Rules = (await Api.ListRulesAsync(ct)).Count(r => r.CategoryId == Id);
        Category = category;
    }
}
