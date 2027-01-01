using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Plans.V1;
using Mise.Server.Web;

namespace Mise.UnitTests.Web;

/// <summary>From the start sheet to what's in the meal and back.</summary>
public class StartSheetLinkTests
{
    private const string Beef = "0193b0aa-0000-7000-8000-000000000001", Lamb = "0193b0aa-0000-7000-8000-000000000002";
    private const string Sheet = $"/mise/recipes/{Beef}/prep?entry=e1&week=2026-12-19&kg=1.85&serve=18%3A30&doneness=3&dpick=d1%3Apumpkin&dpicks_posted=d1";

    [Fact]
    public void What_was_typed_is_kept_and_what_was_picked_comes_from_the_plan()
    {
        Assert.Equal($"/mise/recipes/{Beef}/prep?entry=e1&week=2026-12-19&kg=1.85&serve=18%3A30&doneness=3", StartSheetLink.Return(Sheet, new MealEntry { RecipeId = Beef }));
        Assert.Equal($"/mise/recipes/{Beef}/prep?entry=e1&week=2026-12-19&kg=1.85&serve=18%3A30", StartSheetLink.Return(Sheet, new MealEntry { RecipeId = Beef, Doneness = Doneness.Medium }));
    }

    [Fact]
    public void Another_main_starts_its_own_sheet() =>
        Assert.Equal($"/mise/recipes/{Lamb}/prep?entry=e1&week=2026-12-19", StartSheetLink.Return(Sheet, new MealEntry { RecipeId = Lamb }));

    [Theory]
    [InlineData(null)]
    [InlineData("https://example.com/")]
    [InlineData("//example.com/mise/recipes/0193b0aa-0000-7000-8000-000000000001/prep?entry=e1")]
    [InlineData("/mise/recipes/nonsense/prep?entry=e1")]
    [InlineData("/mise/recipes/0193b0aa-0000-7000-8000-000000000001/prep")]
    [InlineData("/mise/recipes/0193b0aa-0000-7000-8000-000000000001/prep?kg=2")]
    [InlineData("/mise/recipes/0193b0aa-0000-7000-8000-000000000001/delete?entry=e1")]
    public void Anything_else_is_nowhere_to_go_back_to(string? back)
    {
        Assert.Null(StartSheetLink.Valid(back));
        Assert.Null(StartSheetLink.Return(back, new MealEntry { RecipeId = Beef }));
    }
}
