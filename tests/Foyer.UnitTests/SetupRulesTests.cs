using Foyer.Contracts.Home.V1;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Step = Foyer.SetupStep;

namespace Foyer.UnitTests;

/// <summary>ADR-0026: what's done in setup is worked out from what's there, and what comes next.</summary>
public sealed class SetupRulesTests
{
    private static readonly SetupFacts Home = new(["Meals", "Money", "Garden"], ["Alex", "Robin"], "Gullhaven", "Perth");
    private static readonly ModuleInfo Mise = new("mise", "Mise", "Food", "mise", "red", [], [], Plain: new("Meals", "Recipes."));
    private static readonly DateTimeOffset Then = new(2027, 1, 2, 3, 4, 0, TimeSpan.Zero);
    private static readonly string[] Own = [SetupRules.Apps, SetupRules.People, SetupRules.Place];

    private static Dictionary<string, SetupSaid> Said(params (string Id, SetupState State)[] said) => said.ToDictionary(s => s.Id, s => new SetupSaid(s.State, "Alex", Then));
    private static Dictionary<string, SetupSaid> Basics(params (string Id, SetupState State)[] more) => Said([.. Own.Select(o => (o, SetupState.Done)), .. more]);
    private static GetSetupResponse Of(Dictionary<string, SetupSaid> said, params Step[] steps) => SetupRules.Of(Home, [new(Mise, [.. steps])], said);
    private static Step Ask(string id, bool done = false, string? must = null, bool offered = false, bool bySaying = false) => new("mise." + id, id, "why", "/mise/" + id, done, must, offered, bySaying);

    [Theory]
    [InlineData(true, true, true), InlineData(true, false, false), InlineData(false, true, false)]
    public void What_a_home_has_used_as_it_is_isnt_asked(bool before, bool hasSome, bool settled)
    {
        var setup = Of(before ? Basics((SetupRules.Before, SetupState.Done)) : Basics(), Ask("starters", done: hasSome), Ask("dinner", bySaying: true), Ask("shop", bySaying: true, must: "Which store?"), Ask("allergies", must: "Nobody has said"));
        Assert.Equal(before, setup.WasInUse);
        Assert.Equal(settled, setup.Areas.Single(a => a.Id == "mise").Steps.Single(s => s.Id == "mise.dinner").State == SetupState.Done);
        // Never what has to be answered.
        Assert.Equal(SetupState.Unspecified, setup.Areas.Single(a => a.Id == "mise").Steps.Single(s => s.Id == "mise.shop").State);
        Assert.Equal("Which store?", setup.Areas.Single(a => a.Id == "mise").About);
    }

    [Fact]
    public void A_new_home_is_asked_first_which_apps_it_wants()
    {
        var setup = Of([]);
        Assert.True(setup.IsNew);
        Assert.Equal(Own, setup.Areas.Select(a => a.Id));
        Assert.Equal((SetupRules.Apps, 0, 3), (setup.Next, setup.Done, setup.Total));
        // What's on before they've chosen isn't their choice, so it isn't said as if it were.
        Assert.Equal("Choose what you’d like from Foyer", setup.Areas[0].About);
        Assert.Equal("Gullhaven, Perth time. Is that right?", setup.Areas[2].About);
        Assert.Equal("Your town, and what time it is there", SetupRules.Of(Home with { Town = "" }, [], Said()).Areas[2].About);
        Assert.Equal(["/setup/apps", "/setup/people", "/setup/place"], setup.Areas.Select(a => a.Path));
    }

    [Fact]
    public void Each_of_foyers_own_says_what_is_there_now()
    {
        var setup = Of(Basics());
        Assert.Equal(["Meals, money and garden", "Alex and Robin", "Gullhaven, Perth time"], setup.Areas.Select(a => a.About));
        Assert.Equal(("", 3, 3, false), (setup.Next, setup.Done, setup.Total, setup.IsNew));
        Assert.Equal("No town yet, Perth time", SetupRules.Of(Home with { Town = "" }, [], Basics()).Areas[2].About);
        Assert.Equal("Alex, Robin, Juno, Kit and 2 more", SetupRules.Of(Home with { People = ["Alex", "Robin", "Juno", "Kit", "Sam", "Lee"] }, [], Basics()).Areas[1].About);
        Assert.Equal("No apps are on", SetupRules.Of(Home with { Apps = [] }, [], Basics()).Areas[0].About);
    }

    [Fact]
    public void A_part_is_done_when_what_it_counts_is()
    {
        var setup = Of(Basics(), Ask("dinner", done: true), Ask("shop"), Ask("recipes", offered: true));
        var meals = setup.Areas[^1];
        Assert.Equal(("mise", "Meals", "Mise", 1, "shop", "/setup/part/mise"), (meals.Id, meals.Title, meals.Name, meals.ToGo, meals.About, meals.Path));
        Assert.Equal(("mise", 3, 4), (setup.Next, setup.Done, setup.Total));

        var done = Of(Basics(), Ask("dinner", done: true), Ask("recipes", offered: true));
        Assert.Equal(("", 4, 4, "Recipes."), (done.Next, done.Done, done.Total, done.Areas[^1].About));
        // Only offered things: there to be found, and not counted.
        Assert.Equal((4, 3, 3), (Of(Basics(), Ask("recipes", offered: true)) is var o ? o.Areas.Count : 0, o.Done, o.Total));
        // Nothing to ask is no area.
        Assert.Equal(3, Of(Basics()).Areas.Count);
    }

    /// <summary>A part that asks everything on a page of its own is opened there, and one that leads to several of its pages is listed by Foyer.</summary>
    [Fact]
    public void A_part_opens_at_its_one_page_or_at_a_list()
    {
        var area = Of(Basics(), Ask("dinner") with { Path = "/mise/setup" }, Ask("shop") with { Path = "/mise/setup" }).Areas[^1];
        Assert.Equal("/mise/setup", area.Path);
        Assert.Equal("/mise/shop", Of(Basics(), Ask("shop")).Areas[^1].Path);
    }

    [Theory]
    // Nobody is in, and the one asking may go first: it's theirs to do. Anyone else is only told.
    [InlineData(true, true, 1, "Nobody can open it yet. You can let yourself in"), InlineData(true, false, 0, "Nobody can open it yet. Whoever runs Foyer chooses who’s let in first"), InlineData(false, true, 0, "Ask someone who’s in to let you in"), InlineData(false, false, 0, "Ask someone who’s in to let you in")]
    public void A_part_thats_closed_to_them_says_so(bool nobodyIn, bool mayEnter, int toGo, string about)
    {
        var money = new ModuleInfo("prospera", "Prospera", "Money", "wallet", "green", [], [], Plain: new("Money", "Accounts."));
        var setup = SetupRules.Of(Home, [], Basics(), closed: [new(money, nobodyIn, mayEnter, "/people/me#access")]);
        var area = setup.Areas[^1];
        Assert.Equal(("prospera", "Money", "Prospera", toGo, about, "/people/me#access"), (area.Id, area.Title, area.Name, area.ToGo, area.About, area.Path));
        Assert.Equal(toGo == 1 ? "prospera" : "", setup.Next);
        Assert.Equal(3 + toGo, setup.Total);
    }

    [Fact]
    public void What_can_go_wrong_comes_first_and_cant_be_waved_away()
    {
        var setup = Of(Basics(("mise.allergies", SetupState.NotForUs)), Ask("shop"), Ask("allergies", must: "One allergy still to ask about"));
        var meals = setup.Areas[^1];
        Assert.Equal(("One allergy still to ask about", "/setup/part/mise", 2), (meals.About, meals.Path, meals.ToGo));
        Assert.NotNull(SetupRules.Refuses(meals.Steps[1], SetupState.NotForUs));
        Assert.Null(SetupRules.Refuses(meals.Steps[0], SetupState.NotForUs));
    }

    [Fact]
    public void Only_what_nothing_shows_is_done_by_saying_so()
    {
        var setup = Of(Basics(("mise.shop", SetupState.Done), ("mise.looked", SetupState.Done)), Ask("shop"), Ask("looked", bySaying: true));
        var steps = setup.Areas[^1].Steps;
        Assert.Equal([SetupState.Unspecified, SetupState.Done], steps.Select(s => s.State));
        Assert.Equal(("", "Alex"), (steps[0].SaidBy, steps[1].SaidBy));
        Assert.NotNull(SetupRules.Refuses(steps[0], SetupState.Done));
        Assert.Null(SetupRules.Refuses(steps[1], SetupState.Done));
        // Foyer's own have to be answered, by saying they're right.
        Assert.NotNull(SetupRules.Refuses(setup.Areas[0].Steps[0], SetupState.NotForUs));
        Assert.Null(SetupRules.Refuses(setup.Areas[0].Steps[0], SetupState.Done));
        Assert.NotNull(SetupRules.Refuses(steps[1], (SetupState)9));
    }

    [Fact]
    public void Not_for_us_counts_as_settled_until_its_really_there()
    {
        Assert.Equal((SetupState.NotForUs, 4), (Of(Basics(("mise.shop", SetupState.NotForUs)), Ask("shop")) is var s ? s.Areas[^1].Steps[0].State : default, s.Done));
        Assert.Equal(SetupState.Done, Of(Basics(("mise.shop", SetupState.NotForUs)), Ask("shop", done: true)).Areas[^1].Steps[0].State);
    }

    [Fact]
    public void A_part_that_doesnt_answer_is_named_and_not_counted()
    {
        var setup = SetupRules.Of(Home, [new(Mise, null)], Basics());
        Assert.Equal(["mise"], setup.UnavailableParts);
        Assert.Equal(3, setup.Total);
    }

    [Theory]
    [InlineData("mise.shop", "/mise/shop", true), InlineData("misery.shop", "/mise/shop", false), InlineData("home.apps", "/mise/shop", false), InlineData("mise.shop", "/miser/shop", false), InlineData("mise.shop", "//mise/x", false)]
    public void A_parts_steps_are_its_own(string id, string path, bool its) => Assert.Equal(its, SetupRules.IsPartsOwn(new(id, "", "", path), "mise"));

    private static readonly SetupMine Mine = new(true, [], "12 hour clock, light or dark as your phone is", false, Then.AddDays(100), TimeSpan.FromDays(365));
    private static SetupArea Yours(SetupMine mine, string id, params (string, SetupState)[] said) => SetupRules.Of(Home, [], Basics(said), mine).Areas.Single(a => a.Id == id);

    [Fact]
    public void Your_phone_is_done_when_something_of_yours_is_told()
    {
        Assert.Equal((0, "You’ll be told what you’ve chosen"), (Yours(Mine, SetupRules.Phone).ToGo, Yours(Mine, SetupRules.Phone).About));
        Assert.Equal("You’ll be told. Robin has no phone here yet", Yours(Mine with { Without = ["Robin"] }, SetupRules.Phone).About);
        Assert.Equal(SetupRules.Phone, SetupRules.Of(Home, [], Basics(), Mine with { HasPhone = false }).Next);
        // They'd rather not, and it isn't asked again. One that's there all the same is one.
        Assert.Equal(SetupState.NotForUs, Yours(Mine with { HasPhone = false }, SetupRules.Phone, (SetupRules.Phone, SetupState.NotForUs)).Steps[0].State);
        Assert.Equal(SetupState.Done, Yours(Mine, SetupRules.Phone, (SetupRules.Phone, SetupState.NotForUs)).Steps[0].State);
        Assert.Null(SetupRules.Refuses(new() { Id = SetupRules.Phone }, SetupState.NotForUs));
        Assert.NotNull(SetupRules.Refuses(new() { Id = SetupRules.Phone }, SetupState.Done));
    }

    [Fact]
    public void Looks_never_hold_anything_up() => Assert.Equal((3, ""), (SetupRules.Of(Home, [], Basics(), Mine with { HasPhone = false }).Done, SetupRules.Of(Home, [], Basics(), Mine).Next));

    [Fact]
    public void Backups_are_asked_of_whoever_runs_it_and_asked_again()
    {
        Assert.DoesNotContain(SetupRules.Of(Home, [], Basics(), Mine).Areas, a => a.Group == SetupGroup.Running);
        var runs = Mine with { Runs = true };
        Assert.Equal((1, "Without one, a lost disk loses everything"), (Yours(runs, SetupRules.Backups).ToGo, Yours(runs, SetupRules.Backups).About));
        var said = (SetupRules.Backups, SetupState.Done);
        Assert.Equal((0, "Alex says there are some"), (Yours(runs, SetupRules.Backups, said).ToGo, Yours(runs, SetupRules.Backups, said).About));
        Assert.Equal(1, Yours(runs with { AskAgain = TimeSpan.FromDays(99) }, SetupRules.Backups, said).ToGo);
        Assert.Equal("/running#services", Yours(runs, SetupRules.Services).Steps[0].Path);
        Assert.NotNull(SetupRules.Refuses(new() { Id = SetupRules.Backups, Must = "x", BySaying = true }, SetupState.NotForUs));
    }

    [Theory]
    // Nobody has said anything: the phone's the best guess.
    [InlineData("Australia/Brisbane", false, false, "Australia/Perth", "Australia/Perth")]
    // The home has said its town or its zone, and the phone is somewhere else.
    [InlineData("Australia/Brisbane", false, true, "Australia/Perth", "Australia/Brisbane"), InlineData("Australia/Brisbane", true, false, "Australia/Perth", "Australia/Brisbane")]
    // A phone that hasn't said, or says something nobody knows.
    [InlineData("Australia/Brisbane", false, false, "", "Australia/Brisbane"), InlineData("Australia/Brisbane", false, false, "Nowhere/Else", "Australia/Brisbane")]
    public void A_phone_says_the_zone_only_where_nobody_has(string home, bool zoneSaid, bool townSaid, string device, string shown) => Assert.Equal(shown, SetupRules.ZoneToShow(home, zoneSaid, townSaid, device));

    [Theory]
    [InlineData("Australia/Perth", "Australia/Brisbane", true), InlineData("Australia/Brisbane", "Australia/Brisbane", false), InlineData("", "Australia/Brisbane", false)]
    // The same clock just now, but not in summer.
    [InlineData("Australia/Sydney", "Australia/Brisbane", true)]
    public void Another_zone_is_offered_and_another_name_isnt(string device, string shown, bool offered) => Assert.Equal(offered, SetupRules.IsAnother(device, shown));

    [Theory]
    [InlineData("https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0", "Microsoft Entra"), InlineData("https://our.ciamlogin.com/x", "Microsoft Entra"), InlineData("https://accounts.google.com", "Google")]
    [InlineData("https://sign-in.home.example/realm", "sign-in.home.example"), InlineData("https://notmicrosoftonline.com", "notmicrosoftonline.com"), InlineData("", "your sign-in provider")]
    public void Who_people_sign_in_with_has_its_name_where_its_known(string authority, string name) => Assert.Equal(name, SetupRules.ProviderName(authority));

    [Theory]
    [InlineData("/mise/setup", "mise.dinner", "/mise/setup"), InlineData(null, "mise.dinner", "/setup"), InlineData("/setup/part/mise", "mise.dinner", "/setup/part/mise"), InlineData("/setup/part/potager", "mise.dinner", "/setup"), InlineData("/potager/setup", "mise.dinner", "/setup"), InlineData("//elsewhere.example/setup", "mise.dinner", "/setup"), InlineData("/mise/setup?x", "mise.dinner", "/setup")]
    public void An_answer_goes_back_only_to_its_parts_own_page(string? back, string step, string page) => Assert.Equal(page, SetupRules.BackTo(back, step));

    /// <summary>Every app there is says what it is to someone who doesn't know its name.</summary>
    [Fact]
    public void Every_app_has_plain_words()
    {
        IModule[] all = [new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()];
        Assert.Equal(["Meals", "Garden", "Baby", "Money", "House"], all.Select(m => m.Info.Plain?.Name));
        Assert.All(all, m => Assert.EndsWith(".", m.Info.Plain!.What, StringComparison.Ordinal));
    }
}
