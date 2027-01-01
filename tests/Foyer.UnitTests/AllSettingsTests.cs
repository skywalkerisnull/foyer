using System.Globalization;
using System.Text.RegularExpressions;
using Foyer.Chores;
using Foyer.Host.Calendar;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.Extensions.Configuration;

namespace Foyer.UnitTests;

/// <summary>What holds of every setting there is, by its declaration alone (ADR-0019): those of this build, and the stand-ins'. What needs a database is in the integration tests' SettingsTests.</summary>
public sealed partial class AllSettingsTests
{
    private static readonly ModuleSet Real = new([new Mise.Server.MiseModule(), new Potager.PotagerModule(), new Feeding.Module.FeedingModule(), new Prospera.Server.ProsperaModule(), new Tablinum.TablinumModule()], new ConfigurationBuilder().Build());
    private static readonly ModuleSet StandIns = new([new Alpha(), new Beta(), new Gamma(), new ChoresPart()], new ConfigurationBuilder().Build());
    private static readonly IReadOnlyList<(string Part, Setting Setting)> Everything = [.. Real.Settings.Concat(StandIns.Settings).DistinctBy(s => s.Setting.Id)];

    private static readonly HashSet<string> All = [.. Real.Known.Concat(StandIns.Known).SelectMany(m => m.Permissions ?? []).Select(p => p.Id)];

    public static TheoryData<string> Ids => [.. Everything.Select(s => s.Setting.Id)];

    // Lumen's are shown only where there's a gateway to ask.
    private static readonly IConfiguration WithLumen = new ConfigurationBuilder().AddInMemoryCollection([new("Lumen:LiteLlm:BaseUrl", "http://gateway.example:4000"), new("Lumen:LiteLlm:DefaultModel", "mock"), new("Lumen:SentTo", "Nobody Pty Ltd")]).Build();

    private static Setting Of(string id) => Everything.Single(s => s.Setting.Id == id).Setting;

    /// <summary>As many good values as show its least, its most and something between.</summary>
    private static string[] Good(Setting s) => s.Kind switch
    {
        SettingKind.Flag => ["true", "false"],
        SettingKind.Choice or SettingKind.Weekday => [.. s.Choices!.Select(c => c.Value)],
        SettingKind.Text => [s.Usual, "Something else"[..Math.Min(14, s.Most)], new('x', s.Most)],
        SettingKind.TimeZone => ["Australia/Perth", "UTC", "Pacific/Kiritimati"],
        SettingKind.Order => [s.Usual, string.Join(',', s.Usual.Split(',').Reverse())],
        SettingKind.TimeOfDay => [.. new[] { s.Least, (s.Least + s.Most) / 2, s.Most }.Select(m => TimeOnly.MinValue.AddMinutes(m).ToString("HH:mm", CultureInfo.InvariantCulture))],
        _ => [.. new[] { s.Least, s.Least + (s.Most - s.Least) / 2, s.Most }.Select(n => n.ToString(CultureInfo.InvariantCulture))],
    };

    private static string[] Bad(Setting s) => s.Kind switch
    {
        SettingKind.Text => [new('x', s.Most + 1), "two\nlines"],
        SettingKind.TimeOfDay => ["24:00", "five", ""],
        SettingKind.Flag or SettingKind.Choice or SettingKind.Weekday or SettingKind.TimeZone or SettingKind.Order => ["perhaps", ""],
        _ => [((long)s.Least - 1).ToString(CultureInfo.InvariantCulture), ((long)s.Most + 1).ToString(CultureInfo.InvariantCulture), "many", ""],
    };

    private static readonly From[] Levels = [From.Platform, From.Household, From.Subject, From.Person, From.Device];

    /// <summary>In search, among what was changed and in a refusal there's no group beside a title to say what it's about.</summary>
    [Theory]
    [InlineData("home.currency_sign", "Currency"), InlineData("home.model_answer", "AI models"), InlineData("home.yes_lasts", "assistant"), InlineData("home.asks_waiting", "assistant"), InlineData("home.between_asks", "assistant")]
    [InlineData("home.offline_send", "offline"), InlineData("home.notices_sent_kept", "notifications"), InlineData("mise.week_starts", "Meal plan"), InlineData("mise.chime_loud", "cooking"), InlineData("mise.new_meal_slot", "planning")]
    [InlineData("potager.rotation_rest", "plant"), InlineData("potager.planting_day", "planted"), InlineData("potager.spray_waits", "spray"), InlineData("potager.look_again", "harvest"), InlineData("potager.sow_soon", "sow")]
    [InlineData("prospera.bills_whose", "bills"), InlineData("prospera.match_amount", "bill"), InlineData("prospera.settle_older", "card"), InlineData("prospera.settle_after", "card"), InlineData("prospera.index_day", "prices")]
    [InlineData("prospera.what_if_rate", "What if"), InlineData("prospera.what_if_deposit", "What if"), InlineData("prospera.changes_shown", "Past changes"), InlineData("prospera.likely_range", "money at hand"), InlineData("prospera.old_valuation", "Values")]
    [InlineData("tablinum.search_shows", "House"), InlineData("tablinum.card_shows", "House"), InlineData("tablinum.still_worth", "house"), InlineData("tablinum.reminders_look", "house")]
    [InlineData("tablinum.calendar_bins", "Calendar"), InlineData("prospera.calendar_bills", "Calendar"), InlineData("prospera.calendar_paid", "Calendar"), InlineData("prospera.calendar_income", "Calendar"), InlineData("prospera.calendar_transfers", "Calendar")]
    public void A_title_says_by_itself_what_its_about(string id, string about) => Assert.Contains(about, Real.Settings.Single(s => s.Setting.Id == id).Setting.Title, StringComparison.Ordinal);

    [Fact]
    public void No_two_settings_have_the_same_title() => Assert.Empty(Real.Settings.GroupBy(s => s.Setting.Title, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key));

    /// <summary>Each real one has a page of its own to be found on, and only whoever runs Foyer is told of what's only theirs.</summary>
    [Fact]
    public void Each_has_its_place()
    {
        foreach (var (part, setting) in Real.Settings)
        {
            var (theirs, runs) = (SettingsPlace.Of(setting.Id, Real, adult: true, runs: false), SettingsPlace.Of(setting.Id, Real, adult: true, runs: true));
            if (NotificationSettings.KindOf(setting.Id) is not null) Assert.Equal("/notifications", theirs?.Page);
            else if (SettingRules.Holds(setting, From.Household)) Assert.Equal((part == ModuleSet.Home ? "/settings/shared" : "/settings/apps/" + part, setting.Id), theirs);
            else if (SettingRules.Holds(setting, From.Person))
            {
                // Nobody's but each person's: on their own page, whoever they are.
                Assert.Equal(("/settings", "yours-" + setting.Id), theirs);
                Assert.Equal(theirs, runs);
            }
            else
            {
                Assert.Equal(("/running", setting.Id), runs);
                // As one there never was.
                Assert.Equal(SettingsPlace.Of(part + ".nothing", Real, adult: true, runs: false)?.Page, theirs?.Page);
                Assert.NotEqual("/running", theirs?.Page);
            }
        }
    }

    /// <summary>Every address of a setting or an app's settings that's written in Foyer or a part leads to one there is.</summary>
    [Fact]
    public void Every_written_link_finds_its_setting()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        var links = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".razor" or ".cs" && !f.Replace('\\', '/').Contains("/obj/", StringComparison.Ordinal))
            .SelectMany(f => WrittenLink().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Kind: m.Groups[1].Value, To: m.Groups[2].Value))).ToList();
        Assert.Contains(links, l => l.To == "mise.week_starts");
        Assert.Contains(links, l => l.To == "feeding");
        Assert.All(links, l => Assert.True(l.Kind == "apps" ? Real.Known.Any(m => m.Id == l.To) : SettingsPlace.Of(l.To, Real, adult: true, runs: false) is not null, $"{l.File} links to {l.To}"));
    }

    [GeneratedRegex("(?:/settings/(at|apps)/|SettingsPlace\\.To\\(\")([a-z][a-z0-9_.]*)")] private static partial Regex WrittenLink();

    [Theory, MemberData(nameof(Ids))]
    public void The_declaration_is_sound(string id)
    {
        var (part, setting) = Everything.Single(s => s.Setting.Id == id);
        Assert.Null(setting.Fault);
        Assert.StartsWith(part + ".", setting.Id);
        Assert.False(string.IsNullOrWhiteSpace(setting.Title));
        Assert.False(string.IsNullOrWhiteSpace(setting.Description));
        Assert.All(setting.Choices ?? [], c => Assert.False(string.IsNullOrWhiteSpace(c.Name)));
        Assert.Contains(Levels, l => SettingRules.Holds(setting, l));
        Assert.True(Everything.Count(s => s.Part == part && s.Setting.Everyday) <= 8, $"{part} has more than eight shown first.");
    }

    [Theory, MemberData(nameof(Ids))]
    public void What_it_can_be_is_read_back_and_nothing_else_is(string id)
    {
        var setting = Of(id);
        foreach (var good in Good(setting))
        {
            Assert.Equal(good, setting.Read(good));
            // And from configuration, by the key code still reads.
            Assert.Equal(good, setting.Read(setting.InConfiguration(good)));
        }

        Assert.All(Bad(setting), bad => Assert.Null(setting.Read(bad)));
    }

    [Theory, MemberData(nameof(Ids))]
    public void Each_level_it_has_is_heard_and_no_other(string id)
    {
        var setting = Of(id);
        foreach (var level in Levels)
        {
            foreach (var good in Good(setting))
            {
                // Under one that narrows, a lower level's "on" is nothing new.
                var above = setting.Narrowing && level > From.Household ? new Dictionary<From, Said> { [From.Household] = new("true") } : [];
                var without = SettingRules.Work(setting, above).Value;
                above[level] = new(good);
                Assert.Equal(SettingRules.Holds(setting, level) ? good : without, SettingRules.Work(setting, above).Value);
                Assert.Equal(SettingRules.Holds(setting, level) && setting.Takes != Takes.Converts, SettingRules.Refusal(setting, level, good, above) is null);
            }

            foreach (var bad in Bad(setting))
            {
                Assert.Equal(setting.Usual, SettingRules.Work(setting, new Dictionary<From, Said> { [level] = new(bad) }).Value);
                Assert.NotNull(SettingRules.Refusal(setting, level, bad, new Dictionary<From, Said>()));
            }
        }
    }

    [Theory, MemberData(nameof(Ids))]
    public void Nobody_sets_what_isnt_theirs(string id)
    {
        var setting = Of(id);
        Asker Who(Standing standing, bool runs = false, bool assistant = false) => new(standing, runs, assistant, All);
        foreach (var level in Levels)
        {
            foreach (var (own, childs) in new[] { (false, false), (true, false), (false, true), (true, true) })
            {
                Assert.False(SettingRules.MaySet(setting, level, Who(Standing.Adult, runs: true, assistant: true), own, childs));
                Assert.False(level != From.Person && SettingRules.MaySet(setting, level, Who(Standing.Child), own, childs));
                Assert.False(level != From.Person && SettingRules.MaySet(setting, level, Who(Standing.Guest), own, childs));
                if (!SettingRules.Holds(setting, level)) Assert.False(SettingRules.MaySet(setting, level, Who(Standing.Adult, runs: true), own, childs));
            }
        }

        Assert.False(SettingRules.MaySet(setting, From.Platform, Who(Standing.Adult)));
        Assert.Equal(setting.Children, SettingRules.MaySet(setting, From.Person, Who(Standing.Child), own: true, childs: true));
        Assert.Equal(setting.Guests, SettingRules.MaySet(setting, From.Person, Who(Standing.Guest), own: true));
    }

    [Theory, MemberData(nameof(Ids))]
    public void A_cap_or_a_lock_above_holds_and_nothing_is_lost(string id)
    {
        var setting = Of(id);
        foreach (var level in Levels.Where(l => l > From.Platform && SettingRules.Holds(setting, l)))
        {
            foreach (var good in Good(setting))
            {
                var said = new Dictionary<From, Said> { [From.Platform] = new(Locked: true), [level] = new(good) };
                // What narrows may still be turned off below: a lock never gives anyone more.
                var off = setting.Narrowing && good == "false";
                Assert.Equal((off ? good : setting.Usual, From.Platform), SettingRules.Work(setting, said) is var w ? (w.Value, w.Locked!.Value) : default);
                Assert.Equal(off || setting.Narrowing && setting.Usual == "true", SettingRules.Refusal(setting, level, good, said) is null);
                if (!setting.IsFigure || setting.Least == setting.Most) continue;
                said[From.Platform] = new(Most: setting.Most - 1);
                var capped = SettingRules.Work(setting, said);
                Assert.Equal(setting.Nearest(good, setting.Least, setting.Most - 1), capped.Value);
                Assert.Equal(capped.Value == good ? null : good, capped.Asked);
            }
        }
    }

    /// <summary>Whatever the levels say, together and badly, there's a value it can be.</summary>
    [Theory, MemberData(nameof(Ids))]
    public void No_mix_leaves_it_without_a_value(string id)
    {
        var setting = Of(id);
        var random = new Random(19);
        string? Any() => random.Next(4) switch { 0 => null, 1 => Bad(setting)[random.Next(Bad(setting).Length)], _ => Good(setting)[random.Next(Good(setting).Length)] };
        int? Bound() => random.Next(3) == 0 ? random.Next(-5, 2000) : null;
        for (var i = 0; i < 500; i++)
        {
            var said = Levels.Append(From.Files).Where(_ => random.Next(3) > 0).ToDictionary(l => l, _ => new Said(Any(), Bound(), Bound(),
                random.Next(4) == 0 ? [.. (setting.Choices ?? []).Select(c => c.Value).Where(_ => random.Next(2) == 0)] : null, random.Next(8) == 0));
            var worked = SettingRules.Work(setting, said, Any());
            Assert.Equal(worked.Value, setting.Read(worked.Value));
            if (!setting.Narrowing) Assert.Equal(worked.Value, worked.Bounds.Fit(setting, worked.Value));
        }
    }

    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at.FullName, "Foyer.slnx"))) at = at.Parent!;
        return at.FullName;
    }

    private static IEnumerable<string> Sources(string under) => Directory.EnumerateFiles(Path.Combine(Root(), under), "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/Migrations/", StringComparison.Ordinal));

    /// <summary>Settings made from something else a part lists are each made the same way, so one test of that is enough.</summary>
    private static bool IsMade(Setting setting) => NotificationSettings.KindOf(setting.Id) is not null || setting.Id.EndsWith(CalendarShown.Ends, StringComparison.Ordinal) || Real.Features.ContainsKey(setting.Id) || setting.Id.EndsWith("_daily", StringComparison.Ordinal) && Real.ModelUses.Any(u => u.Id + "_daily" == setting.Id);

    [GeneratedRegex("""[\[ .]Setting\("([^"]+)"\)""")]
    private static partial Regex Named();

    [Fact]
    public void Every_setting_has_a_test_that_shows_what_it_does()
    {
        var named = Sources("tests").SelectMany(f => Named().Matches(File.ReadAllText(f))).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Assert.Empty(Real.Settings.Select(s => s.Setting).Where(s => !IsMade(s) && !named.Contains(s.Id)).Select(s => s.Id));
        // One that's gone takes its mark along.
        Assert.Empty(named.Except(Everything.Select(s => s.Setting.Id)));
    }

    /// <summary>
    /// Reads of a declared key that don't go through the reader, from before there was one. Configuration has the home's value for them (<see cref="LiveSettings"/>), so they're right for as long as nobody may
    /// differ from the home. They've all gone; none may be added.
    /// </summary>
    private static readonly string[] Before = [];

    [Fact]
    public void Nothing_new_reads_a_setting_round_the_reader()
    {
        // By its key in so many words, or by the name a class gives it.
        var keys = Real.Settings.Select(s => s.Setting.Key).OfType<string>().Select(k => $"\"{k}\"").Concat(["HomeSettings.AssistantsOn", "OnKey", "LogLevels.InFiles"]).ToArray();
        var reads = new Regex($@"(\[|GetValue(<[^>]+>)?\(|GetSection\()\s*(\w+\.)*({string.Join('|', keys.Select(Regex.Escape))})\b*");
        var found = Sources("src").Where(f => reads.IsMatch(File.ReadAllText(f))).Select(f => Path.GetRelativePath(Root(), f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(Before, found);
    }

    /// <summary>What the home chooses is on Settings, what each person does is under "Yours" or with their notifications, and the rest is on Running Foyer.</summary>
    [Theory, MemberData(nameof(Ids))]
    public void Each_is_on_a_page(string id)
    {
        var setting = Of(id);
        var modules = Real.Settings.Any(s => s.Setting.Id == id) ? Real : StandIns;
        var reader = new SettingsReader(modules, HouseholdSettings.InFiles(modules, WithLumen));
        var onSettings = SettingsGrpcService.Theirs(modules, new HashSet<string>(), WithLumen).Any(s => s.Setting.Id == id) && HouseholdSettings.HasStarted(reader, setting);
        if (NotificationSettings.KindOf(id) is null && setting.Highest is SettingLevel.Household) Assert.True(onSettings, $"{id} is the home's to choose, and isn't on Settings.");
        else Assert.True(NotificationSettings.KindOf(id) is not null || setting.Highest is SettingLevel.Platform or SettingLevel.Person, $"{id} is on no page.");
    }

    /// <summary>Whoever runs Foyer can fix any of them at anything it can be, and what's below is only kept.</summary>
    [Theory, MemberData(nameof(Ids))]
    public void Any_can_be_fixed_at_anything_it_can_be(string id)
    {
        var setting = Of(id);
        if (setting.Lowest == SettingLevel.Platform || setting.Takes == Takes.Converts) return;
        foreach (var good in Good(setting))
        {
            var says = new Said(good, Locked: true);
            Assert.Null(SettingRules.Refusal(setting, From.Platform, good, new Dictionary<From, Said> { [From.Platform] = says }));
            Assert.Null(SettingRules.Unfit(setting, From.Platform, says));
            foreach (var other in Good(setting))
            {
                var worked = SettingRules.Work(setting, new Dictionary<From, Said> { [From.Platform] = says, [From.Household] = new(other) });
                // Off below still counts under what narrows.
                Assert.Equal(setting.Narrowing && other == "false" ? "false" : good, worked.Value);
            }
        }
    }
}
