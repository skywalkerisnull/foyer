using System.Net;
using System.Text.RegularExpressions;
using Foyer.Chores;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Components;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Contract = Foyer.Contracts.Home.V1.Setting;
using Level = Foyer.Host.Home.From;
using Kind = Foyer.Contracts.Home.V1.SettingKind;
using Setting = Foyer.Setting;

namespace Foyer.UnitTests;

/// <summary>Running Foyer: what each row says, and that its form sends back what it shows.</summary>
public sealed partial class SettingsPageTests
{
    private static Task<string> RunningAsync(RunningSetting s, bool open = true) => DrawAsync<RunningRow>(new() { ["Of"] = s, ["Zone"] = Brisbane, ["Open"] = open });

    private static RunningSetting Running(Setting setting, string value, RunningWord? says = null, bool theirs = false) => new()
    {
        Id = setting.Id, Title = setting.Title, Measure = setting.Measure, Description = setting.Description, Kind = (Kind)((int)setting.Kind + 1), Value = value, WithoutHousehold = setting.Usual, BuiltIn = setting.Usual, Least = setting.Least, Most = setting.Most, Says = says, Source = SettingSource.Usual,
        Choices = { (setting.Choices ?? []).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }) }, YoursToChoose = theirs, SetBelow = !theirs, Takes = SettingTakes.Live,
    };

    private static FormCollection Sent(string row)
    {
        var sent = new Dictionary<string, StringValues>();
        void Send(string name, string said) => sent[name] = StringValues.Concat(sent.GetValueOrDefault(name), WebUtility.HtmlDecode(said));
        string Of(string tag, string what) => Regex.Match(tag, $"\\b{what}=\"([^\"]*)\"").Groups[1].Value;
        foreach (Match control in Controls().Matches(row[row.IndexOf("action=\"/running/say\"", StringComparison.Ordinal)..]))
        {
            var tag = control.Value;
            if (tag.StartsWith("<select", StringComparison.Ordinal)) Send(Of(tag, "name"), Of(Regex.Match(tag, "<option[^>]* selected[^>]*>").Value, "value"));
            else if (!tag.Contains("type=\"checkbox\"", StringComparison.Ordinal) || tag.Contains(" checked", StringComparison.Ordinal)) Send(Of(tag, "name"), Of(tag, "value"));
        }

        return new(sent);
    }

    [Theory, MemberData(nameof(Every), DisableDiscoveryEnumeration = true)]
    public async Task What_is_fixed_is_shown_and_sent_back(Setting setting, string value)
    {
        var says = new RunningWord { Value = value, Locked = true };
        var row = await RunningAsync(Running(setting, value, says));
        var posted = RunningLook.Posted(Sent(row));
        Assert.Equal((value, true), (setting.Read(posted.Value), posted.Locked));
        // Its limits are its own, which is to say none.
        if (posted.HasLeast) Assert.Equal((setting.Least, setting.Most), (posted.Least, posted.Most));
        Assert.Equal(posted.Choices.Count, setting.Kind is Foyer.SettingKind.Choice or Foyer.SettingKind.Weekday ? setting.Choices!.Count : 0);
        Assert.Equal(says, RunningLook.Seen(Sent(row)["seen"]));
    }

    [Fact]
    public async Task A_figure_is_said_with_what_it_counts()
    {
        var rate = Setting.Number("odd.r", null, "Requests", "From anyone.", 3000, 600, 12000) with { Measure = "a minute" };
        var row = await RunningAsync(Running(rate, "900", new() { Most = 1200 }));
        Assert.Contains("<small>900 a minute. ", row);
        Assert.Contains("Here: at most 1200 a minute.", row);
        Assert.Contains("What the home may choose, a minute<", row);
        Assert.Contains("aria-labelledby=\"odd.r-title odd.r-value-unit\"", row);
        Assert.Equal(("1 day", "3 days"), (SettingWords.Of(Foyer.SettingKind.Number, "1", null, "days"), SettingWords.Of(Foyer.SettingKind.Number, "3", null, "days")));
    }

    [Theory]
    [InlineData("%", "5%", "in %")]
    [InlineData("% a year", "5% a year", "in % a year")]
    [InlineData("% of the price", "5% of the price", "in % of the price")]
    [InlineData("°C", "5 °C", "in °C")]
    [InlineData("days early", "5 days early", "in days early")]
    [InlineData("tries", "5 tries", "in tries")]
    [InlineData("a day", "5 a day", "a day")]
    public async Task What_a_figure_counts_is_said_as_its_part_has_it(string measure, string said, string of)
    {
        var row = Drawn(await RunningAsync(Running(Setting.Number("odd.m", null, "Odd", "Odd.", 5, 0, 20) with { Measure = measure }, "5")));
        Assert.Contains($"<small>{said}. Built in.", row);
        Assert.Contains($"<legend>What the home may choose, {of}</legend>", row);
        Assert.Equal("5, 10" + said[1..], SettingWords.Of(Foyer.SettingKind.Numbers, "5,10", null, measure));
        // A length of time and a size have units of their own.
        Assert.Contains(", in minutes</legend>", await RunningAsync(Running(Setting.Duration("odd.d", null, "Odd", "Odd.", TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(90)), "300")));
        Assert.Contains(", in MB</legend>", await RunningAsync(Running(Setting.Size("odd.s", null, "Odd", "Odd.", 5 << 20, 1 << 20, 9 << 20), $"{5 << 20}")));
    }

    /// <summary>Such as the day a part's weeks start on: the usual day would be said even when another was chosen.</summary>
    [Fact]
    public async Task What_a_part_keeps_itself_isnt_said_to_be_as_usual()
    {
        var kept = Running(Setting.Weekday("odd.w", null, "Weeks start on", "Odd.", DayOfWeek.Monday), "Monday");
        Assert.Contains("<small>Monday. ", await RunningAsync(kept));
        kept.Takes = SettingTakes.Converts;
        var row = Drawn(await RunningAsync(kept));
        Assert.Contains("<small>Kept with its part's records: Settings has what it is now. Usually Monday.", row);
        Assert.DoesNotContain("<small>Monday. ", row);
        Assert.DoesNotContain("action=\"/running/say\"", row);
    }

    [Fact]
    public void A_long_list_is_under_its_groups_names()
    {
        List<Contract> all = [.. Enumerable.Range(1, 12).Select(n => Seats(s => (s.Id, s.Group) = ($"a.s{n}", n % 3 == 0 ? "" : n % 3 == 1 ? "Transfers" : "Bills")))];
        var under = SettingsLook.Named(all, s => s.Group);
        Assert.Equal([("Bills", 4), ("Transfers", 4), ("Other settings", 4)], under.Select(u => (u.Name, u.Settings.Count)));
        Assert.Equal(["a.s2", "a.s5", "a.s8", "a.s11"], under[0].Settings.Select(s => s.Id));
        Assert.Equal([("All of it", 12)], SettingsLook.Named(all, _ => "").Select(u => (u.Name, u.Settings.Count)));
    }

    [Theory]
    [InlineData("", "900 a minute", "Set to 900 a minute")]
    [InlineData("900 a minute", "", "Put back from 900 a minute")]
    [InlineData("", "", "Put back")]
    [InlineData("on", "off", "From on to off")]
    public void A_change_is_said_in_a_few_words(string was, string became, string said) => Assert.Equal(said, RunningLook.Said(new() { Was = was, Became = became }));

    /// <summary>The row is open, and says why just above the box, where the page then goes.</summary>
    [Fact]
    public async Task Limits_that_were_refused_are_still_in_their_boxes()
    {
        var days = Setting.Number("alpha.days", null, "Days", "", 7, 1, 30);
        async Task<string> LimitsAsync(string least, string most, string? wrong = "No.") => string.Join('-', Regex.Matches(await DrawAsync<RunningRow>(new()
        {
            ["Of"] = Running(days, "7"), ["Zone"] = Brisbane, ["Wrong"] = wrong, ["View"] = SettingsView.All with { Typed = TypedSetting.Of("7", least, most) },
        }), "name=\"(?:least|most)\" value=\"([^\"]*)\"").Select(m => m.Groups[1].Value));
        Assert.Equal("3-45", await LimitsAsync("3", "45"));
        Assert.Equal("9-5", await LimitsAsync("9", "5"));
        // What could be saved is never filled in from an address, nor is a row that nothing was refused of.
        Assert.Equal("1-30", await LimitsAsync("3", "14"));
        Assert.Equal("1-30", await LimitsAsync("3", "45", null));
    }

    [Fact]
    public async Task A_refused_change_is_told_of_in_its_own_row()
    {
        var seats = Setting.Number("odd.s", null, "Seats", "At the table.", 4, 1, 12);
        var row = await DrawAsync<RunningRow>(new() { ["Of"] = Running(seats, "4"), ["Zone"] = Brisbane, ["Wrong"] = "Nothing was changed." });
        Assert.Matches("<details[^>]* open", row);
        Assert.Matches("<form class=\"setting part\"(?s:.*)<p class=\"wrong\" id=\"odd.s-wrong\">Nothing was changed.</p>\\s*<input[^>]*id=\"odd.s-value\"", row);
        Assert.DoesNotContain("wrong", await RunningAsync(Running(seats, "4")));

        // The box it's about is the one that's marked, and the line is just before it.
        async Task<(int Value, int Limits)> MarkedAsync(Setting of, string now, string value, string least, string most)
        {
            var html = await DrawAsync<RunningRow>(new() { ["Of"] = Running(of, now), ["Zone"] = Brisbane, ["Wrong"] = "No.", ["View"] = SettingsView.All with { Typed = TypedSetting.Of(value, least, most) } });
            Assert.Single(Regex.Matches(html, "id=\"odd.s-wrong\""));
            return (Regex.Count(html, "name=\"value\"[^>]*aria-invalid=\"true\""), Regex.Count(html, "name=\"(least|most)\"[^>]*aria-invalid=\"true\" aria-describedby=\"odd.s-wrong\""));
        }

        Assert.Equal((1, 0), await MarkedAsync(seats, "4", "99", "1", "12"));
        Assert.Equal((0, 1), await MarkedAsync(seats, "4", "4", "1", "99"));
        Assert.Equal((0, 2), await MarkedAsync(seats, "4", "4", "9", "2"));
        Assert.Equal((1, 0), await MarkedAsync(seats, "4", "9", "1", "8"));
        // What was missing was the tick.
        Assert.Equal((0, 0), await MarkedAsync(seats, "4", "5", "1", "12"));
        // 90 seconds is between 1 and 30 minutes.
        var wait = Setting.Duration("odd.s", null, "Wait", "", TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(30));
        Assert.Equal((0, 0), await MarkedAsync(wait, "90", "90", "1", "30"));
        Assert.Equal((1, 0), await MarkedAsync(wait, "90", "90", "2", "30"));
    }

    [Fact]
    public async Task What_the_home_may_choose_is_limited_without_choosing_for_it()
    {
        var wait = Setting.Duration("odd.g", null, "Wait", "G.", TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(5), TimeSpan.FromHours(2));
        var posted = RunningLook.Posted(Sent(await RunningAsync(Running(wait, "900", new() { Least = 600, Most = 3600 }))));
        Assert.Equal((false, 600, 3600), (posted.Locked, posted.Least, posted.Most));
        var at = Setting.TimeOfDay("odd.h", null, "At", "H.", new(17, 0));
        posted = RunningLook.Posted(Sent(await RunningAsync(Running(at, "17:00", new() { Least = 16 * 60 }))));
        Assert.Equal((16 * 60, 23 * 60 + 59), (posted.Least, posted.Most));
        var style = Setting.Choice("odd.b", null, "Style", "B.", "x", [("x", "Ex"), ("y", "Why")]);
        var sent = Sent(await RunningAsync(Running(style, "x", new() { Choices = { "y" } })));
        Assert.Equal(["y"], RunningLook.Posted(sent).Choices);
        // Nobody ticked is refused, and not taken for all of them.
        var none = sent.Where(f => f.Key != "only").ToDictionary();
        Assert.NotNull(SettingRules.Unfit(style, Level.Platform, new(Choices: [.. RunningLook.Posted(new FormCollection(none)).Choices])));
        // Nor is a figure that isn't one.
        sent = Sent(await RunningAsync(Running(wait, "900")));
        var odd = new Dictionary<string, StringValues>(sent) { ["most"] = "soon" };
        Assert.NotNull(SettingRules.Unfit(wait, Level.Platform, new(Most: RunningLook.Posted(new FormCollection(odd)).Most)));
    }

    /// <summary>What the home chose is never in the box, or a limit saved beside it would choose that for everyone.</summary>
    [Fact]
    public async Task The_box_is_whats_there_without_the_home()
    {
        var seats = Setting.Number("odd.d", null, "Seats", "D.", 4, 1, 12) with { Highest = SettingLevel.Platform };
        var s = Running(seats, "10", theirs: true);
        (s.Household, s.SetBelow, s.Source) = ("10", true, SettingSource.Household);
        Assert.Equal(("4", false), (RunningLook.Posted(Sent(await RunningAsync(s))).Value, RunningLook.Posted(Sent(await RunningAsync(s))).Locked));
        // What's typed in one that's only to be fixed is sent, with the tick or without, so that it's never dropped unsaid.
        var typed = new Dictionary<string, StringValues>(Sent(await RunningAsync(Running(seats, "4")))) { ["value"] = "7" };
        Assert.Equal("7", RunningLook.Posted(new FormCollection(typed)).Value);
    }

    [Fact]
    public async Task While_whats_stored_is_ignored_something_on_can_be_turned_off()
    {
        var on = Setting.Flag("odd.a", null, "Stars", "A.", on: true);
        Assert.Equal(new RunningWord { Value = "false", Locked = true }, RunningLook.Posted(Sent(await RunningAsync(Running(on, "true"), open: false))));
        Assert.Equal(new RunningWord { Value = "false" }, RunningLook.Posted(Sent(await RunningAsync(Running(on, "true", theirs: true), open: false))));
        Assert.DoesNotContain("<form", await RunningAsync(Running(on, "false"), open: false));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData(" 1", true)]
    [InlineData("YES", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("0", false)]
    [InlineData("please", null)]
    public void Any_plain_yes_starts_without_whats_stored(string? said, bool? ignores) => Assert.Equal(ignores, SettingsReader.Ignores(said));

    /// <summary>A use of AI models has no switch: nought times a day is how it's stopped, said or as the most there may be.</summary>
    [Theory]
    [InlineData(4, "0", null, "0")]
    [InlineData(3, "0", null, "0")]
    [InlineData(3, null, 0, "0")]
    [InlineData(3, "9", 0, "0")]
    [InlineData(4, "9", null, "20")]
    [InlineData(3, null, 5, "20")]
    public void A_use_stopped_by_nought_stays_stopped(int at, string? value, int? most, string there)
    {
        var use = Foyer.Host.Lumen.LumenSettings.ADayOf(new("alpha.tips", "Tips", "T."));
        var other = Setting.Number("odd.d", null, "Seats", "D.", 4, 0, 500);
        string Of(Setting setting) => SettingRules.Work(setting, SettingRules.OnlyOff(setting, new(value, Most: most)) is { } left ? new Dictionary<Level, Said> { [(Level)at] = left } : []).Value;
        Assert.Equal(there, Of(use));
        // Nought of anything else is only a figure.
        Assert.Equal("4", Of(other));
        Assert.NotNull((Setting.Number("odd.d", null, "Seats", "D.", 4, 1, 12) with { NoneIsOff = true }).Fault);
    }

    [Fact]
    public async Task Whats_whoever_runs_foyers_is_only_a_value()
    {
        var seats = Setting.Number("odd.d", null, "Seats", "D.", 4, 1, 12) with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform };
        var row = await RunningAsync(Running(seats, "7", new() { Value = "7" }, theirs: true));
        Assert.DoesNotContain("name=\"least\"", row);
        Assert.DoesNotContain("name=\"locked\"", row);
        Assert.Equal(new RunningWord { Value = "7" }, RunningLook.Posted(Sent(row)));
        Assert.Contains("/running/back", row);
    }

    [Fact]
    public async Task A_change_being_tried_can_be_kept_and_says_until_when()
    {
        var tried = Running(Setting.Number("odd.d", null, "Seats", "D.", 4, 1, 12), "7", new() { Value = "7" }, theirs: true);
        tried.Trial = new() { Id = "one", Before = "4", Until = Timestamp.FromDateTimeOffset(new(2026, 12, 27, 7, 42, 0, TimeSpan.Zero)) };
        var row = await RunningAsync(tried);
        Assert.Contains("Being tried until 5:42 pm. Then it goes back to 4, unless you keep it.", Plain(row));
        Assert.Contains("name=\"trial\" value=\"one\"", row);
        Assert.Contains("<details class=\"running\" id=\"odd.d\" open", row);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("ignoring")]
    [InlineData("converts")]
    public async Task Whats_not_to_be_changed_there_has_nothing_to_change_it_with(string why)
    {
        var s = Running(Setting.Number("odd.d", null, "Seats", "D.", 4, 1, 12), "4");
        (s.FixedInFiles, s.Takes) = (why == "files", why == "converts" ? SettingTakes.Converts : SettingTakes.Live);
        Assert.DoesNotContain("<form", await RunningAsync(s, open: why != "ignoring"));
    }

    [Fact]
    public void Each_step_that_says_something_is_told()
    {
        var s = Running(Setting.Number("odd.d", null, "Seats", "D.", 4, 1, 12), "8", new() { Most = 8 });
        (s.InFiles, s.Household, s.AfterRestart, s.Takes, s.TriedFirst) = ("5", "9", "6", SettingTakes.Restart, true);
        Assert.Equal(["Built in: 4.", "The server's files: 5.", "Here: at most 8.", "The home chose: 9.", "In use: 8. After a restart: 6.", "A change is in use when Foyer next starts.", "It could shut people out, so a change is tried for ten minutes and goes back unless you keep it."], RunningLook.Steps(s));
    }

    [Fact]
    public void Off_stays_off_when_whats_stored_is_ignored()
    {
        var modules = new ModuleSet([new Alpha(), new ChoresPart()], new ConfigurationBuilder().Build());
        KeptSetting Home(string id, string value, From at = Level.Household, string subject = "") => new(id, at, null, subject, new(value));
        var robin = Guid.NewGuid();
        KeptSettings Kept() => new([Home("alpha.seats", "9"), Home("home.assistants", "false"), Home(ChoresPart.Rota, "false", Level.Subject, "1"), Home(ChoresPart.Stars, "true"), new("alpha.seats", Level.Platform, null, "", new(Most: 2)),
            new(HouseWeeks.Setting.Id, Level.Person, robin, "", new("Sunday"))], new Dictionary<string, Guid> { ["robin"] = robin });
        var (usual, ignoring) = (new SettingsReader(modules), new SettingsReader(modules, new Dictionary<string, Said> { ["alpha.seats"] = new("6") }, ignoring: true));
        foreach (var reader in new[] { usual, ignoring }) reader.TakeUp(Kept());
        string Of(SettingsReader reader, string id, Whom whom = default) => reader.Work(reader.Find(id)!, whom).Value;
        Assert.Equal(("2", "true"), (Of(usual, "alpha.seats"), Of(usual, ChoresPart.Stars)));
        // Neither the home's nine nor the cap counts, only the server's files.
        Assert.Equal(("6", "false"), (Of(ignoring, "alpha.seats"), Of(ignoring, ChoresPart.Stars)));
        // Nothing somebody turned off comes on by it, and what's a person's own is still theirs.
        Assert.Equal(("false", "false", "true"), (Of(ignoring, "home.assistants"), Of(ignoring, ChoresPart.Rota, Whom.For("1")), Of(ignoring, ChoresPart.Rota, Whom.For("2"))));
        Assert.Equal(DayOfWeek.Sunday, ignoring.Get(HouseWeeks.Setting, robin));
    }

    [Fact]
    public void Of_the_servers_files_only_whats_no_secret_is_told()
    {
        var files = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:foyer"] = "Host=secret-host;Password=hush", ["Foyer:RunBy"] = "alex", ["Remote:mise"] = "http://secret-host/", ["Camera:Password"] = "hush", ["Coles:Enabled"] = "",
        }).Build();
        var told = ServersOwn.InFiles(files).ToDictionary(f => f.Key, f => f.Says);
        Assert.Equal(("alex", "set", "set", "set", "", ""), (told["Foyer:RunBy"], told["ConnectionStrings"], told["Remote"], told["Camera"], told["Coles"], told["Foyer:Fixed"]));
        Assert.DoesNotContain(told.Values, v => v.Contains("hush", StringComparison.Ordinal) || v.Contains("secret", StringComparison.Ordinal));
    }
}
