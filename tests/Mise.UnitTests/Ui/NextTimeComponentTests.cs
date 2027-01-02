using AngleSharp.Dom;
using Foyer.Tests;
using Google.Protobuf.WellKnownTypes;
using Microsoft.Extensions.DependencyInjection;
using Mise.Contracts.Cooking.V1;
using Mise.Contracts.Household.V1;
using Mise.Contracts.Recipes.V1;
using Mise.Server;
using Mise.Server.Web;
using Mise.Server.Web.Components.Cooking;
using Mise.Server.Web.Components.Recipes;

namespace Mise.UnitTests.Ui;

/// <summary>"Anything to change next time?", a recipe's notes, and the changes from them (ADR-0020). All invented.</summary>
public class NextTimeComponentTests
{
    private static readonly Person[] People = [new() { Id = "p1", Name = "Alex", IsMe = true }, new() { Id = "p2", Name = "Sam" }];
    private static readonly Recipe Stew = new() { Id = "r1", Title = "Bean stew", Servings = 4 };

    private static RecipeNote Note(string id, string text, string person, int daysAgo = 0) => new() { Id = id, RecipeId = "r1", Text = text, PersonId = person, CookSessionId = "s1", CreateTime = Timestamp.FromDateTimeOffset(DateTimeOffset.UtcNow.AddDays(-daysAgo)) };
    private static RecipeChanges Offer() => new() { Id = "c1", RecipeId = "r1", RecipeTitle = "Bean stew", Source = RecipeChangesSource.Cook, State = RecipeChangesState.Waiting, Says = "Step 2 was given 10 more minutes. Make it 50?", Yes = "Make it 50 min", Changes = { new RecipeChange { Number = 1, Kind = RecipeChangeKind.Step, Line = 2, Before = "Simmer.", After = "Simmer.", BeforeMinutes = 40, AfterMinutes = 50 } } };

    private static Task<IElement> Recipe(ListRecipeNotesResponse known, bool canChange = true, Chosen? settings = null) => UiRenderer.RenderAsync<RecipeNotes>(new Dictionary<string, object?>
    {
        ["Recipe"] = Stew, ["Known"] = known, ["People"] = People, ["MeId"] = "p1", ["CanChange"] = canChange,
    }, s => s.AddSingleton<ISettings>(settings ?? new()));

    private static Task<IElement> After(ListRecipeNotesResponse known, CookSession? session = null, Chosen? settings = null) => UiRenderer.RenderAsync<AfterCook>(new Dictionary<string, object?>
    {
        ["Session"] = session ?? new CookSession { Id = "s1", RecipeId = "r1", Title = "Bean stew", Plan = new() }, ["Known"] = new[] { known }, ["People"] = People,
    }, s => s.AddSingleton<ISettings>(settings ?? new()));

    [Fact]
    public async Task A_recipe_with_nothing_noted_has_one_thing_to_press()
    {
        var root = await Recipe(new());
        Assert.Null(root.QuerySelector("h2"));
        var ask = root.QuerySelector("details.note-form > summary")!;
        Assert.Equal("Anything to change next time?", ask.TextContent.Trim());
        Assert.Contains("btn", ask.ClassList);
        Assert.NotNull(ask.QuerySelector("svg"));
        Assert.Equal("/mise/recipes/r1/notes", root.QuerySelector("details form")!.GetAttribute("action"));
        Assert.NotNull(root.QuerySelector("details form input[name=__RequestVerificationToken]"));
        Assert.Null(root.QuerySelector("#suggest"));
    }

    [Fact]
    public async Task A_note_says_who_and_when_and_is_cleared_by_whoever_may()
    {
        var known = new ListRecipeNotesResponse { Notes = { Note("n1", "Too salty", "p1"), Note("n2", "More lemon", "p2", 1), Note("n3", "Thinner", "") } };
        var root = await Recipe(known, canChange: false);
        Assert.Equal(["Alex · Today", "Sam · Yesterday", "Someone · Today"], root.QuerySelectorAll(".note-line .muted").Select(m => m.TextContent));
        Assert.Equal(["/mise/recipe-notes/n1/clear"], root.QuerySelectorAll(".note-line form").Select(f => f.GetAttribute("action")));
        Assert.StartsWith("Clear it", root.QuerySelector(".note-line button")!.TextContent, StringComparison.Ordinal);
        Assert.Equal(3, (await Recipe(known)).QuerySelectorAll(".note-line form").Length);
    }

    /// <summary>A note written as the cook was finished, with no room for it on the recipe: said, still there, and what to clear for it beside it.</summary>
    [Fact]
    [Setting("mise.recipe_notes_each")]
    public async Task A_note_there_was_no_room_for_is_still_there_to_keep()
    {
        var five = new Chosen().With(MiseSettings.RecipeNotesEach, 5).With(MiseSettings.AskNextTime, false);
        var cook = new CookSession { Id = "s9", RecipeId = "r1", Title = "Bean stew", Plan = new(), Note = "Less \"lemon\" <next> time", NoteWaitsForRecipeId = "r1" };
        Task<IElement> Of(int notes, string by = "p2", bool canChange = true) => UiRenderer.RenderAsync<AfterCook>(new Dictionary<string, object?>
        {
            ["Session"] = cook, ["Full"] = new ListRecipeNotesResponse { Notes = { Enumerable.Range(0, notes).Select(i => Note($"n{i}", "Older", by)) } }, ["People"] = People, ["MeId"] = "p1", ["CanChange"] = canChange,
        }, s => s.AddSingleton<ISettings>(five));

        var full = await Of(5);
        Assert.Equal("This recipe has 5 notes already. Clear one to keep this.", full.QuerySelector("#note-no-room")!.TextContent.Trim());
        Assert.Equal(cook.Note, full.QuerySelector("#note-waits")!.TextContent);
        Assert.Equal(5, full.QuerySelectorAll(".note-line form input[name=back][value='/mise/cook?finished=s9']").Length);
        Assert.Null(full.QuerySelector("#note-after"));
        // Somebody who can clear none of them is told who can.
        Assert.Equal("This recipe has 5 notes already. Ask an adult to clear one to keep this.", (await Of(5, canChange: false)).QuerySelector("#note-no-room")!.TextContent.Trim());
        Assert.Contains("Clear one to keep this", (await Of(5, "p1", false)).TextContent, StringComparison.Ordinal);

        var room = await Of(4);
        Assert.Null(room.QuerySelector("#note-no-room"));
        Assert.Equal(cook.Note, room.QuerySelector("details[open] textarea")!.TextContent);
        Assert.Equal("s9", room.QuerySelector("input[name=session]")!.GetAttribute("value"));
    }

    [Fact]
    public async Task With_no_room_nothing_is_typed_to_be_refused()
    {
        var five = new Chosen().With(MiseSettings.RecipeNotesEach, 5);
        var known = new ListRecipeNotesResponse { Notes = { Enumerable.Range(0, 5).Select(i => Note($"n{i}", "Older", "p2")) } };
        foreach (var root in new[] { await Recipe(known, settings: five), await After(known, settings: five) })
        {
            Assert.Null(root.QuerySelector("textarea"));
            Assert.StartsWith("This recipe has 5 notes already. Clear one to add another.", root.QuerySelector("#note-full")!.TextContent.Trim(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Suggesting_says_who_it_goes_to_in_a_sentence_that_reads_right()
    {
        ListRecipeNotesResponse To(string to) => new() { Notes = { Note("n1", "Too salty", "p1") }, Suggesting = new() { Can = true, SentTo = to } };
        Assert.Contains("Sends the note and the recipe to a model on your own computer, without", (await Recipe(To("A model on your own computer"))).TextContent, StringComparison.Ordinal);
        Assert.Contains("recipe to Nobody Pty Ltd, without", (await Recipe(To("Nobody Pty Ltd"))).TextContent, StringComparison.Ordinal);
        Assert.Equal("/mise/recipes/r1/notes/suggest", (await Recipe(To("Nobody"))).QuerySelector("#suggest")!.Closest("form")!.GetAttribute("action"));
    }

    [Fact]
    [Setting("mise.ask_next_time")]
    public async Task Turned_off_nothing_is_asked_and_what_was_noted_is_still_there()
    {
        var off = new Chosen().With(MiseSettings.AskNextTime, false);
        Assert.Equal("", (await Recipe(new(), settings: off)).TextContent.Trim());
        var noted = await Recipe(new() { Notes = { Note("n1", "Too salty", "p1") } }, settings: off);
        Assert.Contains("Too salty", noted.TextContent, StringComparison.Ordinal);
        Assert.Null(noted.QuerySelector(".note-form"));
        Assert.Equal("", (await After(new() { Waiting = { Offer() } }, settings: off)).TextContent.Trim());
        Assert.NotEqual("", (await After(new())).TextContent.Trim());
    }

    [Fact]
    public async Task After_a_cook_what_it_says_is_offered_and_nothing_need_be_answered()
    {
        var root = await After(new() { Waiting = { Offer() } });
        Assert.Contains("Step 2 was given 10 more minutes. Make it 50?", root.TextContent, StringComparison.Ordinal);
        Assert.Equal(["/mise/recipe-changes/c1/apply", "/mise/recipe-changes/c1/drop"], root.QuerySelectorAll(".next-time__offer form").Select(f => f.GetAttribute("action")));
        Assert.All(root.QuerySelectorAll("form"), f => Assert.Equal("/mise/cook?finished=s1", f.QuerySelector("input[name=back]")!.GetAttribute("value")));
        Assert.Equal("s1", root.QuerySelector(".note-form input[name=session]")!.GetAttribute("value"));
        Assert.Null(root.QuerySelector(".note-form")!.GetAttribute("open"));
        Assert.Null(root.QuerySelector("select"));

        var noted = await After(new() { Notes = { Note("n1", "Too salty", "p1") } });
        Assert.Equal("Add another note", noted.QuerySelector(".note-form > summary")!.TextContent.Trim());
    }

    [Fact]
    public async Task With_several_dishes_a_note_says_which()
    {
        var session = new CookSession { Id = "s1", RecipeId = "r1", Title = "Sunday dinner", Plan = new() };
        session.Plan.Steps.AddRange([new CookStep { RecipeId = "r1", Dish = "Bean stew" }, new CookStep { RecipeId = "r2", Dish = "Mash" }, new CookStep { RecipeId = "r2", Dish = "Mash" }]);
        Assert.Equal(["Bean stew", "Mash"], (await After(new(), session)).QuerySelectorAll("select[name=recipe] option").Select(o => o.TextContent));
    }

    private static Task<IElement> Card(RecipeChange change, bool choose = true) => UiRenderer.RenderAsync<ChangeCard>(new Dictionary<string, object?> { ["Change"] = change, ["Choose"] = choose });

    [Fact]
    public async Task A_change_is_shown_before_and_after_with_a_box_nobody_has_ticked()
    {
        var root = await Card(new() { Number = 3, Kind = RecipeChangeKind.Ingredient, Line = 1, Before = "1 tsp salt", After = "1/2 tsp salt", FromNote = "Too salty" });
        var box = root.QuerySelector("label input[type=checkbox][name=change]")!;
        Assert.Equal(("3", false), (box.GetAttribute("value"), box.HasAttribute("checked")));
        Assert.Equal(("1", "1/2"), (root.QuerySelector("del")!.TextContent, root.QuerySelector("mark")!.TextContent));
        Assert.Contains("From “Too salty”", root.TextContent, StringComparison.Ordinal);

        var time = await Card(Offer().Changes[0]);
        Assert.Equal(("40 min", "50 min"), (time.QuerySelector("del")!.TextContent, time.QuerySelector("mark")!.TextContent));
        Assert.Contains("Step 2: its time", time.TextContent, StringComparison.Ordinal);

        Assert.Contains("Not there", (await Card(new() { Number = 1, Kind = RecipeChangeKind.Ingredient, After = "1 lemon" })).TextContent, StringComparison.Ordinal);
        // One that can't be made has no box.
        var left = await Card(new() { Number = 1, Kind = RecipeChangeKind.Ingredient, Before = "a", After = "b", Left = true });
        Assert.Null(left.QuerySelector("input"));
        Assert.Contains("edited since", left.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_start_sheet_has_the_latest_note_in_a_line_and_all_of_it_on_a_press()
    {
        var root = await UiRenderer.RenderAsync<LatestNote>(new Dictionary<string, object?> { ["Note"] = Note("n1", "Too salty", "p2"), ["People"] = People });
        Assert.Equal("Last time: Too salty", root.QuerySelector("details > summary")!.TextContent.Trim());
        Assert.Equal("Sam, today", root.QuerySelector("details > p.muted")!.TextContent);
        Assert.Equal("", (await UiRenderer.RenderAsync<LatestNote>(new Dictionary<string, object?> { ["Note"] = null })).TextContent.Trim());
    }

    [Fact]
    [Setting("mise.timer_more")]
    public async Task A_done_timer_is_given_as_long_as_was_chosen()
    {
        async Task<string> SaysAsync(Chosen chosen) => (await UiRenderer.RenderAsync<MoreTime>(new Dictionary<string, object?> { ["Id"] = "m", ["Of"] = "Simmer" }, s => s.AddSingleton<ISettings>(chosen))).TextContent.Trim();
        Assert.Equal("5 more minutes for Simmer", await SaysAsync(new()));
        Assert.Equal("1 more minute for Simmer", await SaysAsync(new Chosen().With(MiseSettings.TimerMore, 1)));
        Assert.Equal(12, CookWays.For(new Chosen().With(MiseSettings.TimerMore, 12), null).TimerMore);
    }
}
