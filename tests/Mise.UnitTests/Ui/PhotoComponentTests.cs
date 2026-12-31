using AngleSharp.Dom;
using Mise.Contracts.Plans.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking.Session;
using Mise.Server.Web.Components.Partials;
using Mise.Server.Web.Components.Recipes;
using static Mise.UnitTests.Web.CookSamples;

namespace Mise.UnitTests.Ui;

/// <summary>Photos on recipes and steps as they're drawn (ADR-0015).</summary>
public class PhotoComponentTests
{
    private static RecipePhoto Photo(string id, int step = 0, string caption = "") => new() { Id = id, StepNumber = step, Caption = caption, Width = 1600, Height = 1200, SmallWidth = 480, SmallHeight = 360 };

    private static Recipe Flatbread(params RecipePhoto[] photos) =>
        new() { Id = "r1", Title = "Flatbread", Servings = 4, Method = { new RecipeStep { Text = "Mix." }, new RecipeStep { Text = "Rest." } }, Photos = { photos } };

    [Fact]
    public async Task A_list_shows_the_small_main_one_and_nothing_where_theres_none()
    {
        var root = await UiRenderer.RenderAsync<RecipeResults>(new Dictionary<string, object?> { ["Recipes"] = new[] { Flatbread(Photo("s", 1), Photo("main"), Photo("other")), Flatbread(Photo("s", 1)) } });
        var img = Assert.Single(root.QuerySelectorAll("img"));
        Assert.Equal(("/mise/recipe-photos/main/small", "480", "360", "lazy", ""), (img.GetAttribute("src"), img.GetAttribute("width"), img.GetAttribute("height"), img.GetAttribute("loading"), img.GetAttribute("alt")));
        Assert.Single(root.QuerySelectorAll("[data-photo-box]"));
    }

    [Fact]
    public async Task The_recipe_has_its_main_photo_at_the_top_and_nothing_without_one()
    {
        var root = await UiRenderer.RenderAsync<RecipeHero>(new Dictionary<string, object?> { ["Recipe"] = Flatbread(Photo("s", 1), Photo("main", caption: "Straight from the pan"), Photo("other")) });
        var main = root.QuerySelector(".recipe-photos__main img")!;
        Assert.Equal(("/mise/recipe-photos/main/large", "Straight from the pan"), (main.GetAttribute("src"), main.GetAttribute("alt")));
        Assert.Equal("/mise/recipes/r1/photos/other", Assert.Single(root.QuerySelectorAll(".photo-row a")).GetAttribute("href"));
        Assert.Empty((await UiRenderer.RenderAsync<RecipeHero>(new Dictionary<string, object?> { ["Recipe"] = Flatbread(Photo("s", 1)) })).Children);
    }

    [Fact]
    public async Task A_steps_photo_is_beside_its_step()
    {
        var recipe = Flatbread(Photo("s", 2));
        var root = await UiRenderer.RenderAsync<MethodList>(new Dictionary<string, object?> { ["Steps"] = recipe.Method, ["Photos"] = recipe.Photos, ["RecipeId"] = "r1" });
        Assert.Contains("Rest.", Assert.Single(root.QuerySelectorAll("li"), li => li.QuerySelector("img") is not null).TextContent);
        Assert.Equal("How step 2 should look", root.QuerySelector("img")!.GetAttribute("alt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cook_mode_shows_the_steps_photo_on_phone_and_board_and_offers_adding_to_who_may(bool may)
    {
        var session = FlowSession();
        var step = session.Plan.Steps[3];
        (step.RecipeId, step.RecipeStepNumber) = ("r1", 4);
        step.Photos.Add(Photo("s", 4));
        var root = await UiRenderer.RenderAsync<CookLive>(new Dictionary<string, object?> { ["Model"] = CookSessionModel.Create(session, FlowPeople(), CookView.Step, null, FlowNow, Zone) with { CanAddPhotos = may } });
        foreach (var where in new[] { ".cook-phone", ".cook-board" })
        {
            var shown = root.QuerySelector($"{where} .cook-photos")!;
            Assert.Equal("/mise/recipe-photos/s/small", shown.QuerySelector("img")!.GetAttribute("src"));
            Assert.Equal(may, shown.QuerySelector("a[data-add-photo]") is not null);
            // Back where they were, and never a page of its own by accident.
            Assert.StartsWith("/mise/recipes/r1/photos/s?back=%2Fmise%2Fcook%2Fsessions%2F", shown.QuerySelector("a.photo-link")!.GetAttribute("href"), StringComparison.Ordinal);
        }

        Assert.Equal(root.QuerySelectorAll("[id]").Length, root.QuerySelectorAll("[id]").Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public async Task Only_who_may_change_recipes_is_asked_for_a_photo_as_they_finish_and_its_never_needed()
    {
        async Task<IElement> FinishAsync(bool may) =>
            await UiRenderer.RenderAsync<CookLive>(new Dictionary<string, object?> { ["Model"] = CookSessionModel.Create(FlowSession(), FlowPeople(), CookView.Finish, null, FlowNow, Zone) with { CanAddPhotos = may } });
        var root = await FinishAsync(true);
        Assert.NotNull(root.QuerySelector("#photo-of-it"));
        Assert.NotNull(root.QuerySelector("button#finish"));
        Assert.Empty(root.QuerySelectorAll("form input[type=file]"));
        Assert.Null((await FinishAsync(false)).QuerySelector("#photo-of-it"));
    }

    [Fact]
    public async Task The_form_offers_the_camera_or_the_library_and_can_be_sent_without_script()
    {
        var root = await UiRenderer.RenderAsync<PhotoAddForm>(new Dictionary<string, object?> { ["Recipe"] = Flatbread(), ["Step"] = 2, ["Back"] = "/mise/recipes/r1", ["Error"] = "Take or choose a photo." });
        var form = root.QuerySelector("form")!;
        Assert.Equal(("post", "multipart/form-data", "/mise/recipes/r1/photos"), (form.GetAttribute("method"), form.GetAttribute("enctype"), form.GetAttribute("action")));
        Assert.Equal(["environment", null], form.QuerySelectorAll("input[type=file][name=photo]").Select(i => i.GetAttribute("capture")));
        Assert.Equal("2", form.QuerySelector("input[name=step]")!.GetAttribute("value"));
        Assert.True(Guid.TryParse(form.QuerySelector("input[name=photoId]")!.GetAttribute("value"), out _));
        Assert.Contains("Add the photo", root.QuerySelector("noscript")!.InnerHtml);
        Assert.Equal("Sending your photo…", root.QuerySelector("[role=status]")!.TextContent);
        Assert.Equal("1600", form.GetAttribute("data-photo-side"));
    }

    [Fact]
    public async Task Removing_asks_first_and_only_who_may_change_recipes_can()
    {
        async Task<IElement> LargeAsync(bool may, RecipePhoto photo) => await UiRenderer.RenderAsync<PhotoLarge>(new Dictionary<string, object?> { ["Recipe"] = Flatbread(Photo("main"), Photo("other"), Photo("s", 2)), ["Photo"] = photo, ["CanChange"] = may });
        var root = await LargeAsync(true, Photo("other"));
        Assert.Equal("yes", root.QuerySelector("details.photo-remove form[action$='/other/delete'] input[name=confirm]")!.GetAttribute("value"));
        Assert.NotNull(root.QuerySelector("form[action$='/other/main']"));
        Assert.Equal(["0", "1", "2"], root.QuerySelectorAll("#photo-step option").Select(o => o.GetAttribute("value")));
        Assert.Null((await LargeAsync(true, Photo("main"))).QuerySelector("form[action$='/main/main']"));
        Assert.Null((await LargeAsync(true, Photo("s", 2))).QuerySelector("form[action$='/s/main']"));
        Assert.Empty((await LargeAsync(false, Photo("other"))).QuerySelectorAll("form"));
    }

    [Fact]
    public async Task The_editor_takes_a_photo_for_each_step_once_the_recipe_is_saved()
    {
        var form = RecipeForm.From(Flatbread());
        form.Steps[1].PhotoIds.Add("s");
        var root = await UiRenderer.RenderAsync<StepsEditor>(new Dictionary<string, object?> { ["Form"] = form, ["TakesPhotos"] = true, ["Photos"] = new[] { Photo("s", 2) } });
        Assert.Equal("s", root.QuerySelector("input[name='Form.Steps[1].PhotoIds[0]']")!.GetAttribute("value"));
        Assert.Equal("2", root.QuerySelector("input[name='Form.Steps[1].Was']")!.GetAttribute("value"));
        Assert.Equal("Add a photo of step 2", Assert.Single(root.QuerySelectorAll("input[type=file][name='Form.Steps[1].NewPhoto']")).GetAttribute("aria-label"));
        // Not at the new row at the end, which says why once.
        Assert.Equal(2, root.QuerySelectorAll("input[type=file]").Length);
        Assert.Equal(1, root.TextContent.Split("Save the recipe first to add photos to new steps.").Length - 1);
        Assert.Equal("/mise/recipe-photos/s/small", Assert.Single(root.QuerySelectorAll("img")).GetAttribute("src"));

        form.Command = "delete:1";
        Assert.True(form.ApplyCommand());
        root = await UiRenderer.RenderAsync<StepsEditor>(new Dictionary<string, object?> { ["Form"] = form });
        Assert.Contains("stays with the recipe", root.QuerySelector("#step-photo-stays")!.TextContent);
        Assert.Empty(root.QuerySelectorAll("input[type=file]"));
    }
}
