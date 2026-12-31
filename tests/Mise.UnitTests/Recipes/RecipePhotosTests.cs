using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server;
using Mise.Server.Cooking;
using Mise.Server.Cooking.Help;
using Mise.Server.Data;
using Mise.Server.Recipes;
using Mise.Server.Web;
using Mise.UnitTests.Web;

namespace Mise.UnitTests.Recipes;

/// <summary>The rules for a recipe's photos (ADR-0015), without a database.</summary>
public class RecipePhotosTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a"), B = Guid.Parse("00000000-0000-0000-0000-00000000000b"), Dish = Guid.Parse("00000000-0000-0000-0000-00000000000d");

    /// <summary>A recipe of these steps, with A of the first, B of the second and one of the dish.</summary>
    private static RecipeEntity Saved(params string[] steps)
    {
        var recipe = new RecipeEntity { Title = "Flatbread" };
        Now(recipe, steps);
        recipe.Photos.AddRange([new() { Id = A, Position = 0, StepPosition = 0 }, new() { Id = Dish, Position = 1 }, new() { Id = B, Position = 2, StepPosition = 1 }]);
        return recipe;
    }

    private static void Now(RecipeEntity recipe, params string[] steps)
    {
        recipe.Steps.Clear();
        recipe.Steps.AddRange(steps.Select((s, at) => new RecipeStepEntity { Position = at, Text = s }));
    }

    private static int?[] After(RecipeEntity recipe, params (string Text, Guid[] Photos)[] given)
    {
        var before = recipe.Steps.ToList();
        Now(recipe, [.. given.Where(g => g.Text.Trim().Length > 0).Select(g => g.Text)]);
        var contract = new Recipe();
        contract.Method.AddRange(given.Select(g => new RecipeStep { Text = g.Text, PhotoIds = { g.Photos.Select(p => p.ToString()) } }));
        RecipePhotos.Follow(recipe, before, contract);
        return [.. new[] { A, B, Dish }.Select(id => recipe.Photos.Single(p => p.Id == id).StepPosition)];
    }

    [Fact]
    public void A_photo_goes_where_its_step_goes()
    {
        Assert.Equal([1, 0, null], After(Saved("Mix.", "Rest."), ("Rest.", [B]), ("Mix.", [A])));
        // Reworded, with another before it and a blank row that isn't kept.
        Assert.Equal([1, 2, null], After(Saved("Mix.", "Rest."), ("Warm the bowl.", []), (" ", []), ("Mix it well.", [A]), ("Rest.", [B])));
    }

    [Fact]
    public void Somebody_who_says_nothing_of_photos_keeps_those_of_steps_with_the_same_words()
    {
        Assert.Equal([1, 0, null], After(Saved("Mix.", "Rest."), ("Rest.", []), ("Mix.", [])));
        Assert.Equal([0, 2, null], After(Saved("Fold.", "Fold."), ("Fold.", []), ("Rest.", []), ("Fold.", [])));
    }

    [Fact]
    public void One_whose_step_has_gone_is_of_the_dish_and_never_becomes_the_main_one()
    {
        var recipe = Saved("Mix.", "Rest.");
        Assert.Equal([null, 0, null], After(recipe, ("Rest.", [B])));
        Assert.Equal(Dish.ToString(), recipe.Main()!.Id);
    }

    [Fact]
    public void The_main_one_is_the_first_of_the_dish()
    {
        var recipe = Saved("Mix.", "Rest.");
        Assert.Equal(Dish.ToString(), recipe.Main()!.Id);
        Assert.Equal([1, 0, 2], recipe.ToContract().Photos.Select(p => p.StepNumber));
        Assert.Equal([A.ToString()], recipe.ToContract().Method[0].PhotoIds);
        recipe.Photos.RemoveAll(p => p.Id == Dish);
        Assert.Null(recipe.Main());
        Assert.Null(recipe.ToContract().Main());
    }

    /// <summary>Pictures are where files are kept, and never in the database's own tables of recipes.</summary>
    [Fact]
    public void Mise_has_no_table_with_a_picture_of_a_recipe_in_it()
    {
        using var db = new MiseDbContext(new DbContextOptionsBuilder<MiseDbContext>().UseNpgsql("Host=nowhere.example").Options);
        Assert.DoesNotContain(db.Model.GetEntityTypes().Where(e => e.GetTableName() is { } t && t.StartsWith("recipe", StringComparison.Ordinal)).SelectMany(e => e.GetProperties()), p => p.ClrType == typeof(byte[]));
        var id = Guid.CreateVersion7();
        Assert.Equal([$"recipe-photos/{id}/large.jpg", $"recipe-photos/{id}/small.jpg"], RecipePhotoFiles.Both(id));
        Assert.All(RecipePhotoFiles.Both(id), name => Assert.True(FileNames.IsOne(name)));
    }

    [Fact]
    public void Cooking_a_step_shows_its_photos_and_Lumen_is_told_of_none()
    {
        var recipe = CookSamples.Bolognese();
        recipe.Photos.Add(new RecipePhoto { Id = A.ToString(), StepNumber = 3, Caption = "Sentinel brown", Width = 1600, Height = 1200 });
        recipe.Photos.Add(new RecipePhoto { Id = Dish.ToString(), Caption = "Sentinel plate" });
        var now = CookSamples.At(17, 30);
        var plan = CookPlanner.Plan(new(recipe, null, 4, 0, Doneness.Unspecified, null, now, now, null));

        Assert.Equal([3], plan.Steps.Where(s => s.Photos.Count > 0).Select(s => s.RecipeStepNumber));
        Assert.All(plan.Steps, s => Assert.Equal(recipe.Id, s.RecipeId));
        var session = new CookSession { Id = "s1", RecipeId = recipe.Id, Servings = 4, Title = recipe.Title, Plan = plan };
        var about = CookHelpContext.Of(session, 3, recipe, null, [], "Is this brown enough?", false, [], now).Text;
        Assert.NotNull(JsonNode.Parse(about));
        foreach (var never in new[] { "Sentinel", A.ToString(), Dish.ToString(), "1600" }) Assert.DoesNotContain(never, about, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Photos_travel_with_their_rows_in_the_editor()
    {
        var recipe = Saved("Mix.", "Rest.").ToContract();
        var form = RecipeForm.From(recipe);
        Assert.Equal([1, 2, 0], form.Steps.Select(s => s.Was));

        form.Command = "down:0";
        Assert.True(form.ApplyCommand());
        form.Steps[1].Text = "Mix it well.";
        Assert.Equal([("Rest.", B.ToString()), ("Mix it well.", A.ToString())], form.ToRecipe("", []).Method.Select(s => (s.Text, s.PhotoIds.Single())));
        Assert.Equal((2, 0), (form.Steps[0].Was, form.PhotosLoose));

        form.Command = "delete:0";
        Assert.True(form.ApplyCommand());
        Assert.Equal(1, form.PhotosLoose);

        // The photo itself is kept by the page; the rows are only drawn again.
        form.Command = "photo:0";
        Assert.True(form.ApplyCommand());
        Assert.Equal([1, 0], form.Steps.Select(s => s.Was));
    }

    /// <summary>The form's binding gives a list or words it wasn't sent as null.</summary>
    [Fact]
    public void A_row_posted_without_photos_has_none()
    {
        var row = new StepRow { Text = "Mix.", PhotoIds = null!, WasText = null! };
        Assert.Empty(row.PhotoIds);
        Assert.Equal("", row.WasText);
        Assert.Empty(row.ToStep().PhotoIds);
    }

    [Fact]
    public void A_photo_is_of_the_step_its_row_was_whatever_became_of_either()
    {
        static Recipe Said(params string[] steps) => new() { Method = { steps.Select(text => new RecipeStep { Text = text }) } };
        var row = new StepRow { Text = "Rest it somewhere warm.", Was = 2, WasText = "Rest." };
        Assert.Equal(2, row.In(Said("Mix.", "Rest.")));
        // Somebody else has put one before it, reworded it, taken it out, or there are two of it.
        Assert.Equal(3, row.In(Said("Warm the bowl.", "Mix.", "Rest.")));
        Assert.Null(row.In(Said("Mix.", "Rest overnight.")));
        Assert.Null(row.In(Said("Mix.")));
        Assert.Null(row.In(Said("Rest.", "Mix.", "Rest.")));
        Assert.Equal(2, row.In(Said("Rest.", "Rest.")));
        // New, or with no words: not offered one.
        Assert.Null(new StepRow { Text = "Rest.", WasText = "Rest." }.In(Said("Rest.")));
        Assert.Equal([true, false, false], new[] { row, new StepRow { Text = "Rest." }, new StepRow { Text = " ", Was = 1 } }.Select(r => r.TakesPhotos));
    }

    [Theory]
    [InlineData("/mise/cook/sessions/0190b0a0-0000-7000-8000-000000000001?step=3", true)]
    [InlineData("/mise/cook/sessions/0190b0a0-0000-7000-8000-000000000001/finish?step=3", true)]
    [InlineData("/mise/cook?finished=0190b0a0-0000-7000-8000-000000000001", true)]
    [InlineData("https://elsewhere.example/", false)]
    [InlineData("//elsewhere.example/mise/cook", false)]
    [InlineData("/mise/cook/sessions/0190b0a0-0000-7000-8000-000000000001?step=3\n", false)]
    [InlineData("/mise/shopping", false)]
    [InlineData(null, false)]
    public void Back_is_to_cooking_or_the_recipe_and_nowhere_else(string? asked, bool taken) => Assert.Equal(taken ? asked : "/mise/recipes/r1", PhotoLinks.Back("r1", asked));

    /// <summary>The editor takes a photo by its form, which would otherwise be written to a disk that can't be written to.</summary>
    [Fact]
    public void The_editors_form_is_kept_in_memory()
    {
        var limits = Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.Metadata.IFormOptionsMetadata>(
            Assert.Single(typeof(Mise.Server.Web.Components.Pages.RecipeEdit).GetCustomAttributes(typeof(RequestFormLimitsAttribute), false)));
        Assert.Equal((RecipePhotoEndpoints.MostForm, (long?)RecipePhotoEndpoints.MostForm), (limits.MemoryBufferThreshold, limits.MultipartBodyLengthLimit));
        Assert.True(RecipePhotoEndpoints.MostForm > MiseSettings.CookPhotoFile.Most);
    }
}
