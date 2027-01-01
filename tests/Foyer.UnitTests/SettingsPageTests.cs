using System.Net;
using System.Text.RegularExpressions;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Components;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Contract = Foyer.Contracts.Home.V1.Setting;
using Kind = Foyer.Contracts.Home.V1.SettingKind;
using Setting = Foyer.Setting;

namespace Foyer.UnitTests;

/// <summary>ADR-0019's page: what each setting says of itself, what it's changed with, and which are shown.</summary>
public sealed partial class SettingsPageTests
{
    private static readonly TimeZoneInfo Brisbane = TimeZoneInfo.FindSystemTimeZoneById("Australia/Brisbane");

    private sealed class NoToken : AntiforgeryStateProvider
    {
        public override AntiforgeryRequestToken? GetAntiforgeryToken() => null;
    }

    private static async Task<string> DrawAsync<T>(Dictionary<string, object?> with) where T : IComponent
    {
        await using var services = new ServiceCollection().AddLogging().AddSingleton<AntiforgeryStateProvider, NoToken>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
        return await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(with))).ToHtmlString());
    }

    private static Task<string> RowAsync(Contract s, SettingsView? view = null) => DrawAsync<SettingRowForm>(new() { ["Of"] = s, ["Zone"] = Brisbane, ["View"] = view ?? SettingsView.All });

    private static HiddenSettings Off(string title, int many, string subject = "") => new() { Part = "alpha", Feature = "alpha." + title.ToLowerInvariant(), Title = title, Subject = subject, Settings = { Enumerable.Range(1, many).Select(i => title + i) } };

    [Fact]
    public async Task What_was_typed_and_refused_is_still_in_its_box()
    {
        static Contract Of(Setting s, string value) => new()
        {
            Id = s.Id, Part = "alpha", Title = s.Title, Kind = (Kind)((int)s.Kind + 1), Value = value, UsualValue = s.Usual, Least = s.Least, Most = s.Most, Measure = s.Measure, YoursToChange = true,
            Choices = { (s.Choices ?? []).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }) },
        };
        static async Task<string> BoxAsync(Contract s, string typed, string? at = null) =>
            string.Join(',', ValueBox().Matches(await RowAsync(s, SettingsView.All with { At = at ?? s.Id, Typed = TypedSetting.Of(typed, null, null) })).Select(m => m.Groups[1].Value));

        var days = Of(Setting.Number("alpha.days", null, "Days", "", 7, 1, 30), "7");
        Assert.Equal("45", await BoxAsync(days, "45"));
        Assert.Equal("2.5", await BoxAsync(days, "2.5"));
        // What could be saved is never filled in from an address, nor another row's.
        Assert.Equal("7", await BoxAsync(days, "9"));
        Assert.Equal("7", await BoxAsync(days, "45", "alpha.other"));
        // In the unit the box is in: 90 minutes, not 90 seconds.
        var wait = Of(Setting.Duration("alpha.wait", null, "Wait", "", TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(30)), "300");
        Assert.Equal("90", await BoxAsync(wait, "90"));
        Assert.Equal("5", await BoxAsync(wait, "20"));
        Assert.Equal("23:00", await BoxAsync(Of(Setting.TimeOfDay("alpha.eat", null, "Eat at", "", new(18, 0), new(16, 0), new(20, 0)), "18:00"), "23:00"));
        Assert.Equal("5,500", await BoxAsync(Of(Setting.Numbers("alpha.timers", null, "Timers", "", [5, 10], 1, 120), "5,10"), "5,500"));

        var order = Of(Setting.Order("alpha.order", null, "Order", "", [("x", "X"), ("y", "Y")]), "x,y");
        async Task<int> PickedAsync(string typed, string which) => Regex.Count(await RowAsync(order, SettingsView.All with { At = order.Id, Typed = TypedSetting.Of(typed, null, null) }), $"value=\"{which}\" selected");
        Assert.Equal(2, await PickedAsync("y,y", "y"));
        Assert.Equal(1, await PickedAsync("y,x", "x"));
    }

    /// <summary>js/foyer.js goes to the first box that's marked, and says what describes it; what can't be typed in by the line itself.</summary>
    [Fact]
    public async Task Why_it_was_refused_is_beside_its_box()
    {
        static Contract Of(Setting s, string value) => new()
        {
            Id = s.Id, Part = "alpha", Title = s.Title, Kind = (Kind)((int)s.Kind + 1), Value = value, UsualValue = s.Usual, Least = s.Least, Most = s.Most, YoursToChange = true,
            Choices = { (s.Choices ?? []).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }) },
        };
        var days = Of(Setting.Number("alpha.days", null, "Days", "", 7, 1, 30), "7");
        var refused = SettingsView.All with { At = "alpha.days", Wrong = "Not that.", Typed = TypedSetting.Of("45", null, null) };
        var row = await RowAsync(days, refused);
        Assert.Matches("<p class=\"wrong\" id=\"alpha.days-wrong\">Not that.</p>\\s*<input[^>]* id=\"alpha.days-value\"[^>]* aria-describedby=\"alpha.days-wrong alpha.days-about\" aria-invalid=\"true\"", row);
        // The row isn't where they're sent: the box is.
        Assert.DoesNotContain("data-land", row);
        Assert.Contains("data-land", await RowAsync(days, SettingsView.All with { At = "alpha.days" }));

        foreach (var s in new[]
        {
            Of(Setting.Flag("alpha.days", null, "On", "", true), "true"), Of(Setting.TimeOfDay("alpha.days", null, "At", "", new(18, 0)), "18:00"), Of(Setting.Numbers("alpha.days", null, "Few", "", [5], 1, 9), "5"),
            Of(Setting.Duration("alpha.days", null, "Wait", "", TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(9)), "300"),
            Of(Setting.Choice("alpha.days", null, "Style", "", "a", [("a", "A"), ("b", "B")]), "a"), Of(Setting.Order("alpha.days", null, "Order", "", [("x", "X"), ("y", "Y")]), "x,y"),
        })
        {
            Assert.Matches("<(input|select)[^>]*aria-describedby=\"alpha.days-wrong[^>]*aria-invalid=\"true\"", await RowAsync(s, refused));
        }

        // Emptied is typed in too.
        Assert.Matches("value=\"\"[^>]*aria-invalid", await RowAsync(days, refused with { Typed = TypedSetting.Of("", null, null) }));
        // Nothing's wrong in the box of one that was put back too late, nor in any other row's.
        row = await RowAsync(days, refused with { Typed = null });
        Assert.Contains("Not that.", row);
        Assert.DoesNotContain("aria-invalid", row);
        row = await RowAsync(days, refused with { At = "alpha.other" });
        Assert.DoesNotContain("Not that.", row);
        Assert.DoesNotContain("aria-invalid", row);
        // One that turns out not to be theirs says so where it is.
        days.YoursToChange = false;
        Assert.Contains("id=\"alpha.days-wrong\">Not that.", await RowAsync(days, refused with { Typed = null }));
    }

    [Fact]
    public async Task A_refused_model_is_told_of_in_its_own_row()
    {
        var models = Ai(Near, Far);
        Task<string> At(string row) => DrawAsync<ModelSettings>(new() { ["Of"] = models, ["View"] = SettingsView.All with { At = row, Wrong = "Not that one." } });
        Assert.Equal(["models-mise", "model-mise", "model-home"], ModelSettings.IdsOf(models));
        foreach (var row in ModelSettings.IdsOf(models))
        {
            var html = await At(row);
            Assert.Single(Regex.Matches(html, "Not that one\\."));
            Assert.Contains($"id=\"{row}-wrong\">Not that one.", html);
            Assert.Contains("<details class=\"group\" id=\"models\" open", html);
            Assert.DoesNotContain("data-land", html);
            // Who may receive it is a switch among others, so it's said over them all.
            Assert.Equal(row == "models-mise" ? 0 : 1, Regex.Count(html, $"<select id=\"{row}-value\"[^>]*aria-describedby=\"{row}-wrong {row}-about\" aria-invalid=\"true\""));
            Assert.Equal(row == "models-mise" ? 0 : 1, Regex.Count(html, "aria-invalid"));
        }

        Assert.DoesNotContain("Not that one.", await At("model-nothing"));
        // One use has no row of its own, and nor has a yes that was led to.
        Assert.Equal(["models-mise", "models-mise", "models-mise"], ((string[])["model-mise.reads", "agree-mise-0", "models-mise"]).Select(a => ModelSettings.RowOf(a, models)!));
        Assert.Equal("models", ModelSettings.RowOf("model-home", Ai(Near)));
    }

    private static readonly Model Near = new() { Alias = "near", Title = "Near", SentTo = "Near, next door" }, Far = new() { Alias = "far", Title = "Quick", SentTo = "Far, away" };
    private static ListModelsResponse Ai(params Model[] models) => new()
    {
        On = true, Checked = true, Model = "near", Models = { models }, NotReady = { "Potager", "Prospera" },
        Parts =
        {
            new PartModels
            {
                Id = "mise", Name = "Mise", Recipients = { new ModelRecipient { SentTo = "Near, next door", Uses = { "mise.chat", "mise.reads" }, From = { "Home", "Mise" } } },
                Uses = { new Foyer.Contracts.Home.V1.ModelUse { Id = "mise.chat", Title = "Lumen", Description = "Looks things up.", Model = "near", SentTo = "Near, next door" }, new Foyer.Contracts.Home.V1.ModelUse { Id = "mise.reads", Title = "Reading recipes", Description = "Sends the page.", Model = "near", SentTo = "Near, next door" } },
            },
        },
    };

    [Fact]
    public async Task With_one_model_theres_nothing_to_choose_but_yes_or_no()
    {
        var html = WebUtility.HtmlDecode(await DrawAsync<ModelSettings>(new() { ["Of"] = Ai(Near) }));
        Assert.DoesNotContain("<select", html);
        Assert.DoesNotContain("action=\"/settings/model\"", html);
        foreach (var said in new[] { "Lumen and AI", "Lumen, and reading recipes", "Sends to Near, next door", "What's sent", "Not available in Potager or Prospera.", "Off in every app" }) Assert.Contains(said, html);
        Assert.Single(Regex.Matches(html, "role=\"switch\""));
    }

    /// <summary>Nobody could tell what "Mise's" was, beside "Deepseek".</summary>
    [Fact]
    public async Task A_picker_has_real_models_only()
    {
        var models = Ai(Near, Far);
        var html = WebUtility.HtmlDecode(await DrawAsync<ModelSettings>(new() { ["Of"] = models }));
        Assert.Equal(["Near, next door", "Quick (Far, away)", "Near, next door", "Quick (Far, away)"], Regex.Matches(html, "<option[^>]*>([^<]*)</option>").Select(m => m.Groups[1].Value));
        Assert.Equal(2, Regex.Count(html, "<option value=\"near\" selected"));
        Assert.DoesNotContain("Use one for all of", html);

        // One that has its own is said in a line, with a way back.
        (models.Parts[0].Uses[1].Chosen, models.Parts[0].Uses[1].Model, models.Parts[0].Uses[1].SentTo) = ("far", "far", "Far, away");
        models.Parts[0].Recipients[0].Agreed = true;
        html = WebUtility.HtmlDecode(await DrawAsync<ModelSettings>(new() { ["Of"] = models }));
        Assert.Contains("Reading recipes uses Quick.", html);
        Assert.Contains("Use one for all of Mise", html);
        Assert.Contains("<li>Reading recipes in Mise, now Far, away</li>", html);
    }

    [Fact]
    public async Task A_model_of_somebody_who_isnt_allowed_sends_nothing_until_they_are()
    {
        var models = Ai(Near, Far);
        var mise = models.Parts[0];
        foreach (var use in mise.Uses) (use.Model, use.SentTo) = ("far", "Far, away");
        (mise.Chosen, mise.Recipients[0].Agreed) = ("far", true);
        mise.Recipients[0].Uses.Clear();
        mise.Recipients.Add(new ModelRecipient { SentTo = "Far, away", Uses = { "mise.chat", "mise.reads" } });
        var html = WebUtility.HtmlDecode(await DrawAsync<ModelSettings>(new() { ["Of"] = models }));
        Assert.Contains("Nothing goes to Far, away until you allow it: turn it on to use Quick in Mise.", html);
        Assert.Contains("May still send to Near, next door.", html);
        Assert.DoesNotMatch("id=\"agree-mise-1-on\"[^>]*checked", html);
    }

    [Fact]
    public void What_was_typed_goes_back_in_the_address()
    {
        static TypedSetting? Sent(params (string, string)[] fields) => TypedSetting.Of(new FormCollection(fields.ToDictionary(f => f.Item1, f => new StringValues(f.Item2))));
        Assert.Equal("/settings?at=a.b&error=No.&typed=2%2C5#a.b-wrong", (SettingsView.All with { At = "a.b", Typed = Sent(("value", " 2,5 "), ("unit", "60")) }).Address("No."));
        Assert.Equal("/settings?error=No.&typed=5&least=9&most=3", (SettingsView.All with { Typed = Sent(("value", "5"), ("least", "9"), ("most", "3")) }).Address("No."));
        Assert.Null(Sent(("id", "a.b")));
        Assert.Null(Sent(("value", new string('9', 201))));
    }

    [GeneratedRegex("<input class=\"box\"[^>]* name=\"value\" value=\"([^\"]*)\"")] private static partial Regex ValueBox();

    [Fact]
    public async Task Whats_hidden_is_said_in_a_line_with_the_switch()
    {
        async Task<string> SaysAsync(bool link, params HiddenSettings[] of) => await DrawAsync<HiddenNote>(new() { ["Of"] = of, ["Link"] = link });
        var one = await SaysAsync(true, Off("Spraying", 1));
        Assert.Equal("One more setting isn't here because Spraying is off.", Plain(one));
        Assert.Contains("href=\"/settings/at/alpha.spraying\"", one);
        Assert.DoesNotContain("href", await SaysAsync(false, Off("Spraying", 1)));
        Assert.Equal("5 more settings aren't here because Spraying and Rotation are off.", Plain(await SaysAsync(true, Off("Spraying", 3), Off("Rotation", 2))));
        Assert.Equal("2 more settings aren't here because Spraying is off. For Robin, one setting isn't here because Rotation is off.", Plain(await SaysAsync(true, Off("Spraying", 2), Off("Rotation", 1, "Robin"))));
    }

    [Fact]
    public void Whats_hidden_is_mentioned_only_to_who_looks_for_it()
    {
        ILookup<string, HiddenSettings> Of(string? q, string? show = null) => SettingsLook.Hidden([Off("Spraying", 2)], SettingsView.Of(q, show), _ => "Alpha");
        Assert.Single(Of(null));
        Assert.Single(Of("spraying2"));
        Assert.Empty(Of("seats"));
        Assert.Empty(Of(null, "changed"));
    }

    [Theory]
    [InlineData("", false, null, false)]
    [InlineData("It has no days.", false, null, true)]
    [InlineData("It has no days.", false, "It has no days.", false)]
    [InlineData("It has no days.", false, "", true)]   // couldn't be checked when they were told
    [InlineData("", true, null, true)]
    [InlineData("", true, "", false)]                   // told so, and going on all the same
    [InlineData("", true, "It has no days.", false)]
    [InlineData("No days.\nNo water.", false, "No days.\r\nNo water.", false)] // as a browser sends it back
    public void Theyre_asked_when_theres_something_they_werent_told(string says, bool isUnchecked, string? told, bool asks) => Assert.Equal(asks, SettingEffect.Asks(says, isUnchecked, told));

    /// <summary>One that's turned off isn't asked, so there's no doubt to tell them of.</summary>
    [Fact]
    public void A_part_thats_off_has_nothing_to_say_and_one_that_doesnt_answer_couldnt_be_checked()
    {
        FromPart<PartsGateway.Said> From(PartsGateway.Said? said) => new(new Alpha().Info, said);
        Assert.Equal(new SettingEffect(), SettingEffect.Of([]));
        Assert.True(SettingEffect.Of([From(null)]).Unchecked);
        Assert.Equal(new SettingEffect(), SettingEffect.Of([From(new(null))]));
        Assert.Equal("No days.", SettingEffect.Of([From(new(new("No days.")))]).Says);
    }

    private static string Drawn(string html) => WebUtility.HtmlDecode(html);
    private static string Plain(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();

    private static Contract Seats(Action<Contract>? with = null)
    {
        var s = new Contract { Id = "alpha.seats", Part = "alpha", Title = "Seats", Description = "At the table.", Kind = Kind.Number, Value = "4", UsualValue = "4", Least = 1, Most = 12, Source = SettingSource.Usual, YoursToChange = true };
        with?.Invoke(s);
        return s;
    }

    private static readonly Timestamp Then = Timestamp.FromDateTimeOffset(new(2026, 12, 27, 20, 0, 0, TimeSpan.Zero));

    public static TheoryData<string, string> Sources => new()
    {
        { "usual", "Usual." }, { "files", "As Foyer was set up." }, { "platform", "Set by whoever runs Foyer." }, { "home", "Changed by sam on 28 December." }, { "gone", "Changed on 28 December." },
        { "fixed", "Fixed by whoever runs Foyer." }, { "capped", "50 was chosen. The most allowed here is 30." }, { "low", "1 was chosen. The least allowed here is 2." }, { "restart", "In use: 4. After a restart: 8." },
        { "each", "Each person may have their own." }, { "needs", "To change it you'd have to be allowed “Change the rota”, which an adult can do in People." },
    };

    private static Contract From(string which) => Seats(s =>
    {
        switch (which)
        {
            case "files": s.Source = SettingSource.Files; break;
            case "platform": s.Source = SettingSource.Platform; break;
            case "home": (s.Source, s.Chosen, s.ChangedBy, s.ChangedAt) = (SettingSource.Household, "4", "sam", Then); break;
            case "gone": (s.Source, s.Chosen, s.ChangedAt) = (SettingSource.Household, "4", Then); break;
            case "fixed": (s.Fixed, s.YoursToChange, s.Chosen, s.ChangedAt) = (true, false, "9", Then); break;
            case "capped": (s.Source, s.Chosen, s.Value, s.Most) = (SettingSource.Household, "50", "30", 30); break;
            case "low": (s.Source, s.Chosen, s.Value, s.Least) = (SettingSource.Household, "1", "2", 2); break;
            case "restart": s.AfterRestart = "8"; break;
            case "each": s.ForEachPerson = true; break;
            case "needs": (s.Needs, s.YoursToChange, s.Chosen, s.ChangedAt) = ("Change the rota", false, "4", Then); break;
        }
    });

    [Theory, MemberData(nameof(Sources))]
    public async Task It_says_where_its_value_came_from(string which, string said) => Assert.Contains(said, Plain(await RowAsync(From(which))));

    /// <summary>One that's fixed, or needs something they aren't allowed, is told and not offered. Its past changes are still there to see.</summary>
    [Theory, InlineData("fixed"), InlineData("needs")]
    public async Task What_isnt_theirs_to_change_isnt_offered(string which)
    {
        var row = await RowAsync(From(which));
        if (which == "fixed") Assert.DoesNotContain("Each person", Plain(await RowAsync(Seats(s => (s.Fixed, s.ForEachPerson) = (true, true)))));
        foreach (var control in new[] { "<form", "<input", "<button", "<select" }) Assert.DoesNotContain(control, row);
        Assert.Contains("Seats At the table.", Plain(row));
        Assert.Contains("/settings/changes?of=alpha.seats", row);
    }

    [Fact]
    public async Task Theres_a_way_back_only_from_a_choice()
    {
        var usual = await RowAsync(Seats());
        Assert.DoesNotContain("Put back", usual);
        Assert.DoesNotContain("Past changes", usual);
        var chosen = await RowAsync(From("home"), SettingsView.Of(" at table ", "changed"));
        Assert.Contains("formaction=\"/settings/reset\"", chosen);
        Assert.Contains("aria-label=\"Put back to 4: seats\"", chosen);
        Assert.Contains("name=\"seen\" value=\"4\"", chosen);
        // Pressing Enter in the box saves: the first button is the one for that.
        Assert.True(chosen.IndexOf("alpha.seats-save", StringComparison.Ordinal) < chosen.IndexOf("alpha.seats-back", StringComparison.Ordinal));
    }

    /// <summary>Read only as Foyer starts: what was just saved is in the box, or saving again would put the old one back.</summary>
    [Fact]
    public async Task The_box_has_what_was_saved_and_not_whats_still_in_use()
    {
        var row = await RowAsync(Seats(s => (s.Chosen, s.AfterRestart, s.Source) = ("8", "8", SettingSource.Usual)));
        Assert.Contains("name=\"value\" value=\"8\"", row);
        Assert.DoesNotContain("name=\"value\" value=\"4\"", row);
    }

    [Fact]
    public async Task What_was_just_saved_says_so()
    {
        Assert.Contains("<small role=\"status\"> Saved.</small>", await DrawAsync<SettingRowForm>(new() { ["Of"] = Seats(), ["Zone"] = Brisbane, ["Saved"] = "alpha.seats" }));
        Assert.DoesNotContain("Saved.", await DrawAsync<SettingRowForm>(new() { ["Of"] = Seats(), ["Zone"] = Brisbane, ["Saved"] = "alpha.style" }));
    }

    [Fact]
    public void An_order_names_each_only_once()
    {
        var order = Setting.Order("odd.j", null, "Order", "J.", [("x", "Ex"), ("y", "Why")]);
        Assert.Equal("“Order”: each may appear only once.", SettingRules.Twice(order, "x,x"));
        Assert.Null(SettingRules.Twice(order, "y,x"));
        Assert.Null(SettingRules.Twice(Setting.Numbers("odd.k", null, "K", "K.", [1], 0, 30), "3,3"));
    }

    [Fact]
    public void Parts_and_models_are_among_whats_changed()
    {
        var info = new ModuleInfo("mise", "Mise", "", "mise", "#fff", [], []);
        Assert.Equal([false, true, true, true], new Part[] { new() { On = true }, new(), new() { On = true, AdultsOnly = true }, new() { On = true, LetInOnly = true } }.Select(p => SettingsLook.IsChanged(p, info)));
        Assert.False(SettingsLook.IsChanged(new() { On = true, LetInOnly = true, AdultsOnly = true }, info with { StartsClosed = true }));
        // One nobody chose anything of here is counted too, so it says how it starts.
        Assert.Equal(["Food", "Food. Usually on.", "Food. Usually for everyone.", "Not running just now"],
            new Part[] { new() { On = true, Answering = true }, new(), new() { On = true, Answering = true, AdultsOnly = true }, new() { On = true } }.Select(p => { p.About = "Food"; return SettingsLook.Says(p, info); }));
        Assert.Equal("Money. Usually only for those let in.", SettingsLook.Says(new() { On = true, Answering = true, About = "Money", AdultsOnly = true }, info with { StartsClosed = true, AdultsOnly = true }));
        ListModelsResponse models = new() { Parts = { new PartModels { Name = "Mise", Uses = { new Foyer.Contracts.Home.V1.ModelUse { Title = "Reading recipes" } }, Recipients = { new ModelRecipient { SentTo = "Elsewhere" } } } } };
        Assert.Equal(0, SettingsLook.Changes(models));
        Assert.True(SettingsLook.Shown(SettingsView.Of("recipes mise", null), false, SettingsLook.Says(models)));
        models.Chosen = "far";
        models.Parts[0].Recipients[0].Agreed = true;
        Assert.Equal(2, SettingsLook.Changes(models));
    }

    public static TheoryData<Setting, string> Every => new()
    {
        { Setting.Flag("odd.a", null, "A", "A.", true), "false" }, { Setting.Flag("odd.a", null, "A", "A.", false), "true" },
        { Setting.Choice("odd.b", null, "B", "B.", "x", [("x", "Ex"), ("y", "Why")]), "y" }, { Setting.Weekday("odd.c", null, "C", "C.", DayOfWeek.Monday), "Saturday" },
        { Setting.Number("odd.d", null, "D", "D.", 4, 1, 12), "7" }, { Setting.Words("odd.e", null, "E", "E.", ""), "Say \"hello\" & <wave>" }, { Setting.Zone("odd.f", null, "F", "F.", "UTC"), "Australia/Perth" },
        { Setting.Duration("odd.g", null, "G", "G.", TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(5), TimeSpan.FromHours(2)), "5400" }, { Setting.Duration("odd.g", null, "G", "G.", TimeSpan.FromMinutes(15), TimeSpan.Zero, TimeSpan.FromHours(2)), "61" },
        { Setting.TimeOfDay("odd.h", null, "H", "H.", new(17, 0)), "06:45" }, { Setting.Size("odd.i", null, "I", "I.", 1024 * 1024, 1024, 8 * 1024 * 1024), "3145728" },
        { Setting.Order("odd.j", null, "J", "J.", [("x", "Ex"), ("y", "Why"), ("z", "Zed")]), "z,x,y" }, { Setting.Numbers("odd.k", null, "K", "K.", [1, 2], 0, 30), "3,14,30" },
    };

    /// <summary>Whatever kind it is, saving what the page shows changes nothing.</summary>
    [Theory, MemberData(nameof(Every), DisableDiscoveryEnumeration = true)]
    public async Task What_a_control_shows_is_what_it_sends(Setting setting, string value)
    {
        Assert.Equal(value, setting.Read(value));
        var row = await RowAsync(new()
        {
            Id = setting.Id, Title = setting.Title, Description = setting.Description, Kind = (Kind)((int)setting.Kind + 1), Value = value, UsualValue = setting.Usual, Least = setting.Least, Most = setting.Most, YoursToChange = true,
            Choices = { (setting.Choices ?? []).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }) },
        });
        var sent = new Dictionary<string, StringValues>();
        void Send(string name, string said) => sent[name] = StringValues.Concat(sent.GetValueOrDefault(name), WebUtility.HtmlDecode(said));
        string Of(string tag, string what) => Regex.Match(tag, $"\\b{what}=\"([^\"]*)\"").Groups[1].Value;
        foreach (Match control in Controls().Matches(row))
        {
            var tag = control.Value;
            if (tag.StartsWith("<select", StringComparison.Ordinal)) Send(Of(tag, "name"), Of(Regex.Match(tag, "<option[^>]* selected[^>]*>").Value, "value"));
            else if (!tag.Contains("type=\"checkbox\"", StringComparison.Ordinal) || tag.Contains(" checked", StringComparison.Ordinal)) Send(Of(tag, "name"), Of(tag, "value"));
        }

        Assert.Equal(value, setting.Read(SettingsLook.Posted(new FormCollection(sent))));
        Assert.DoesNotContain("formaction", row);
        // Each control has a name to be called by.
        Assert.All(Controls().Matches(row).Where(c => !c.Value.Contains("type=\"hidden\"", StringComparison.Ordinal)), c => Assert.Matches("aria-label(ledby)?=\"", c.Value));
    }

    [GeneratedRegex("<select.*?</select>|<input[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Controls();

    [Theory]
    [InlineData("99999999999", "3600")]
    [InlineData("1.5", "3600")]
    [InlineData("2000000", "3600")]
    [InlineData("-9", "60")]
    public void A_length_of_time_that_cant_be_is_refused_and_not_guessed(string value, string unit) =>
        Assert.Null(Setting.Duration("odd.g", null, "G", "G.", TimeSpan.FromMinutes(15), TimeSpan.Zero, TimeSpan.FromHours(2)).Read(SettingsLook.Posted(new FormCollection(new() { ["value"] = value, ["unit"] = unit }))));

    [Theory]
    [InlineData(Foyer.SettingKind.Duration, "3600", "1 hour")]
    [InlineData(Foyer.SettingKind.Duration, "5400", "90 minutes")]
    [InlineData(Foyer.SettingKind.Size, "3145728", "3 MB")]
    [InlineData(Foyer.SettingKind.TimeOfDay, "17:05", "5:05 pm")]
    [InlineData(Foyer.SettingKind.Text, "", "nothing")]
    [InlineData(Foyer.SettingKind.Order, "y,x,gone", "Why, Ex, gone")]
    [InlineData(Foyer.SettingKind.Flag, "true", "on")]
    public void Whats_kept_is_said_as_someone_would(Foyer.SettingKind kind, string kept, string said) => Assert.Equal(said, SettingWords.Of(kind, kept, [("x", "Ex"), ("y", "Why")]));

    private static Contract One(string part, int n, bool everyday = false, bool chosen = false)
    {
        var one = Seats(s => (s.Id, s.Part, s.Title, s.Everyday) = ($"{part}.s{n}", part, $"Thing {n}", everyday));
        if (chosen) one.Chosen = "5";
        return one;
    }

    private static string NameOf(string part) => part == "mise" ? "Mise" : "Foyer";

    [Fact]
    public void A_long_page_has_its_groups_closed_and_a_short_one_has_none()
    {
        List<Contract> few = [.. Enumerable.Range(1, 8).Select(n => One("mise", n, everyday: n == 3))];
        var laid = SettingsLook.Lay(few, true);
        Assert.Equal((8, 0, false), (laid.Open.Count, laid.Sections.Count, laid.Long));

        var many = few.Append(One("mise", 9, chosen: true)).ToList();
        foreach (var s in many.Skip(5)) s.Group = "Shopping";
        many[0].Group = "Cooking";
        laid = SettingsLook.Lay(many, true);
        Assert.Equal((true, 0), (laid.Long, laid.Open.Count));
        Assert.Equal("mise.s3", laid.Sections[0].Settings.Single().Id);
        // Foyer's own have groups enough.
        Assert.Equal(["Cooking", "Shopping", "Other settings"], SettingsLook.Lay(many, false).Sections.Select(s => s.Name));
        Assert.Equal([("Used most", "1"), ("Cooking", "1"), ("Shopping", "4, 1 changed"), ("Other settings", "3")], laid.Sections.Select(s => (s.Name, SettingsLook.Count(s.Settings))));
        // None is lost, and none is there twice.
        Assert.Equal(many.Select(s => s.Id).Order(), laid.Open.Concat(laid.Sections.SelectMany(s => s.Settings)).Select(s => s.Id).Order());
        // All of one kind: a section to open, and nothing beside it, would only be in the way.
        Assert.False(SettingsLook.Lay([.. Enumerable.Range(1, 20).Select(n => One("mise", n))], true).Long);
    }

    [Theory]
    [InlineData("Quiet hours", "Quiet hours=off,Quiet from=9:00 pm", "Off")]
    [InlineData("Quiet hours", "Quiet hours=on,Quiet from=9:00 pm,Quiet until=7:00 am", "On · Quiet from: 9:00 pm")]
    [InlineData("Clock and dates", "Weeks start on=Monday,Clock=12 hours", "Weeks start on: Monday · Clock: 12 hours")]
    [InlineData("Calendar", "Days in the list=,Hours=48", "Hours: 48")]
    [InlineData("Assistants", "Assistants: how long to offer first=30 days,Assistants=on", "On · How long to offer first: 30 days")]
    [InlineData("Calendar", "Days in the list=", "")]
    public void A_closed_group_says_how_its_set(string group, string settings, string says) =>
        Assert.Equal(says, SettingsLook.Says(group, settings.Split(',').Select(s => s.Split('=')).Select(s => (s[0], s[1]))));

    [Theory]
    [InlineData("SEATS", 1)]
    [InlineData("table seat", 1)]
    [InlineData("mise", 1)]
    [InlineData("cafe", 1)]
    [InlineData("seats nowhere", 0)]
    [InlineData("   ", 2)]
    public void Search_finds_every_word_wherever_it_is(string q, int found)
    {
        List<Contract> all = [Seats(s => s.Part = "mise"), new() { Id = "home.x", Part = "home", Title = "Other", Choices = { new SettingChoice { Value = "c", Name = "Café" } } }];
        Assert.Equal(found, SettingsLook.Find(all, SettingsView.Of(q, null), NameOf).Count());
    }

    [Fact]
    public void Changed_is_what_somebody_chose()
    {
        var view = SettingsView.Of(null, "changed");
        Assert.Equal("Thing 2", SettingsLook.Find([One("mise", 1), One("mise", 2, chosen: true)], view, NameOf).Single().Title);
        Assert.Equal([false, true, true, true], new[] { Rota("true"), Rota("false", chosen: "false"), Rota("true", null, null, "false"), Rota("true", null, "true", null) }.Select(f => SettingsLook.Find([f], view, NameOf).Any()));
        Assert.Equal(new("/settings/apps/mise?at=mise.rota#mise.rota", "Rota", "on. Juno: off", "Mise"), SettingsLook.Find([Rota("true", null, null, "false")], SettingsView.Of("juno", null), NameOf).Single());
    }

    /// <param name="each">What was chosen for Robin, and for Juno.</param>
    private static Contract Rota(string value, string? chosen = null, params string?[] each)
    {
        var f = new Contract { Id = "mise.rota", Part = "mise", Title = "Rota", Kind = Kind.Flag, UsualValue = "true", Value = value, Feature = true, ForEachSubject = true, Noun = "child", YoursToChange = true };
        if (chosen is not null) f.Chosen = chosen;
        foreach (var (name, said) in new[] { "Robin", "Juno" }.Zip(each))
        {
            var one = new SettingSubject { Id = name.ToLowerInvariant(), Name = name, Value = said ?? value, YoursToChange = true };
            if (said is not null) (one.Chosen, one.ChangedBy, one.ChangedAt) = (said, "Alex", Timestamp.FromDateTimeOffset(new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero)));
            f.Subjects.Add(one);
        }

        return f;
    }

    [Fact]
    public void Features_are_with_their_parts_settings_after_the_rest()
    {
        var laid = SettingsLook.Lay([Rota("true"), .. Enumerable.Range(1, 5).Select(n => One("mise", n))], true);
        Assert.Equal((5, 1, false), (laid.Open.Count, laid.Used.Count, laid.Long));
        // A row for each child counts: it's as tall.
        Assert.True(SettingsLook.Lay([Rota("true", null, null, null), Rota("true", null, null, null), .. Enumerable.Range(1, 5).Select(n => One("mise", n))], true).Long);
    }

    [Fact]
    public async Task Each_child_has_a_row_with_its_own_way_back()
    {
        var row = Drawn(await RowAsync(Rota("true", null, "false", null)));
        Assert.Contains("aria-label=\"Rota for Robin\"", row);
        Assert.Contains("Off. Changed by Alex on 27 December.", row);
        Assert.Contains("aria-label=\"Same as everyone: rota for Robin\"", row);
        Assert.DoesNotContain("Same as everyone: rota for Juno", row);
        Assert.Contains("As for everyone.", row);
        // Off for everyone there's nothing to choose for one, and what was chosen is kept.
        var off = Drawn(await RowAsync(Rota("false", "false", "false", null)));
        Assert.DoesNotContain("Rota for Robin", off);
        Assert.Contains("kept for when it's back on", off);
        // Its part isn't answering: nobody is named.
        var down = Rota("true");
        down.SubjectsUnavailable = true;
        Assert.Contains("is running and open to you", Drawn(await RowAsync(down)));
    }

    /// <summary>Fixed for the home, a child may still have a feature off. Anything else is the same for them all, and only told.</summary>
    [Fact]
    public async Task Whats_fixed_is_told_for_each()
    {
        var most = Seats(s => (s.ForEachSubject, s.Noun, s.Fixed, s.YoursToChange) = (true, "child", true, false));
        most.Subjects.Add(new SettingSubject { Id = "1", Name = "Robin", Value = "4", Chosen = "9" });
        var row = Drawn(await RowAsync(most));
        Assert.DoesNotContain("<form", row);
        Assert.Contains("9 was chosen, and isn't allowed here now.", row);
    }

    [Fact]
    public async Task Fixed_on_the_home_may_still_have_a_feature_off()
    {
        var rota = Rota("false", "false");
        (rota.Fixed, rota.Source, rota.ChangedBy, rota.ChangedAt) = (true, SettingSource.Household, "Alex", Timestamp.FromDateTimeOffset(new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero)));
        var row = Drawn(await RowAsync(rota));
        Assert.Contains("Changed by Alex on 27 December.", row);
        Assert.DoesNotContain("Fixed by", row);
        Assert.Contains("/settings/reset", row);
        rota = Rota("true");
        (rota.Fixed, rota.Source) = (true, SettingSource.Platform);
        row = Drawn(await RowAsync(rota));
        Assert.Contains("Fixed by whoever runs Foyer.", row);
        Assert.Contains("role=\"switch\"", row);
    }

    /// <summary>Started without what's stored, nothing can be put back, so no way back is offered.</summary>
    [Fact]
    public async Task While_whats_stored_is_ignored_theres_no_way_back()
    {
        var rota = Rota("true", "true", "true", "false");
        (rota.OnlyOff, rota.Subjects[1].YoursToChange) = (true, false);
        var row = Drawn(await RowAsync(rota));
        Assert.DoesNotContain("/settings/reset", row);
        Assert.Contains("aria-label=\"Rota for Robin\"", row);
        Assert.DoesNotContain("aria-label=\"Rota for Juno\"", row);
    }

    /// <summary>A number for one child: the same control as the home's, called by what it is and whose.</summary>
    [Fact]
    public async Task A_child_may_have_a_number_of_their_own()
    {
        var most = Seats(s => (s.ForEachSubject, s.Noun) = (true, "child"));
        most.Subjects.Add(new SettingSubject { Id = "1", Name = "Robin", Value = "7", Chosen = "7", YoursToChange = true });
        var row = Drawn(await RowAsync(most));
        Assert.Matches("<input[^>]*id=\"alpha.seats-1-value\"[^>]*value=\"7\"[^>]*aria-label=\"Seats for Robin\"", row);
        Assert.Contains("name=\"subject\" value=\"1\"", row);
        Assert.Contains("name=\"seen\" value=\"7\"", row);
    }

    [Fact]
    public void An_address_says_which_list_and_why()
    {
        Assert.Equal("/settings", SettingsView.All.Address());
        Assert.Equal("/settings?q=a%26b%3D%2F%2F&show=changed&error=No%21", SettingsView.Of("a&b=//", "changed").Address("No!"));
        Assert.Equal("/settings?q=seats&saved=alpha.seats#alpha.seats", SettingsView.Of("seats", null).Address(saved: "alpha.seats"));
        Assert.Equal("/running?error=No%21&refused=alpha.seats#alpha.seats-wrong", (SettingsView.All with { Page = "/running" }).Address("No!", refused: "alpha.seats"));
        Assert.Equal(80, SettingsView.Of(new('x', 300), "else").Search!.Length);
    }

    /// <summary>One that changes what's recorded is changed on its part's own page, and never guessed at while the part is away.</summary>
    [Fact]
    public async Task One_its_part_keeps_leads_to_the_parts_page()
    {
        var kept = Seats();
        (kept.OwnPage, kept.YoursToChange) = ("/alpha/seats", true);
        var row = await RowAsync(kept);
        Assert.Contains("href=\"/alpha/seats\"", row);
        Assert.DoesNotContain("<form", row);
        kept.YoursToChange = false;
        Assert.DoesNotContain("href=", await RowAsync(kept));
        (kept.OwnPage, kept.ValueUnavailable) = ("", true);
        row = await DrawAsync<SettingRowForm>(new() { ["Of"] = kept, ["Part"] = "Alpha", ["Zone"] = Brisbane });
        Assert.Contains("Alpha isn't running just now.", System.Net.WebUtility.HtmlDecode(row));
        Assert.DoesNotContain("<form", row);
    }

    [Fact]
    public async Task Someones_own_is_beside_the_homes()
    {
        YourSetting mine = new() { Id = "home.week_starts", Title = "Weeks start on", Kind = Kind.Weekday, Value = "Monday", Household = "Monday", Choices = { new SettingChoice { Value = "Monday", Name = "Monday" }, new SettingChoice { Value = "Sunday", Name = "Sunday" } } };
        Task<string> Row() => DrawAsync<YourSettingRow>(new() { ["Of"] = mine });
        Assert.Contains("As at home: Monday.", Plain(await Row()));
        Assert.DoesNotContain("formaction", await Row());
        (mine.Value, mine.Chosen) = ("Sunday", "Sunday");
        Assert.Contains("Home: Monday. You: Sunday.", Plain(await Row()));
        Assert.Contains("formaction=\"/settings/yours/reset\"", await Row());
        mine.Locked = true;
        Assert.DoesNotContain("<form", await Row());
    }

    /// <summary>There's no "at home" to what is nobody's but each person's.</summary>
    [Fact]
    public async Task What_is_theirs_alone_is_as_usual_and_not_as_at_home()
    {
        YourSetting mine = new() { Id = "alpha.calendar_leftovers", Title = "Calendar: leftovers", Kind = Kind.Flag, Value = "true", Household = "true" };
        async Task<string> RowAsync() => Plain(await DrawAsync<YourSettingRow>(new() { ["Of"] = mine, ["IsTheirsAlone"] = true }));
        Assert.Contains("As usual: on.", await RowAsync());
        (mine.Value, mine.Chosen) = ("false", "false");
        var row = await RowAsync();
        Assert.Contains("Usual: on. You: off.", row);
        Assert.DoesNotContain("home", row);
    }
}
