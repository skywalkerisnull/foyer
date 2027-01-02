using System.Security.Claims;
using Foyer.Chores;
using Foyer.Host.Home;
using Foyer.Host.Notifications;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Foyer.Tests;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>Asking what's in force, for whom, and taking up what the version before kept in its own places (ADR-0019).</summary>
public sealed class SettingsReaderTests
{
    private static readonly Guid Alex = Guid.NewGuid(), Robin = Guid.NewGuid();
    private static readonly Dictionary<string, Guid> People = new() { ["alex"] = Alex, ["robin"] = Robin };

    private static readonly Setting<int> Size = Setting.Number("odd.size", "Odd:Size", "Size", "How big.", 10, 1, 100) with { Lowest = SettingLevel.Person };
    private static readonly Setting<int> Photo = Setting.Number("odd.photo", "Odd:Photo", "Photo", "How big.", 5, 1, 100) with { Lowest = SettingLevel.Person, Follows = "odd.size" };
    private static readonly Setting<string> Look = Setting.Choice("odd.look", null, "Look", "Which.", "day", [("day", "Day"), ("night", "Night")]) with { Lowest = SettingLevel.Device, Cookie = "odd.look" };
    private static readonly Setting<TimeSpan> Wait = Setting.Duration("odd.wait", "Odd:Wait", "Wait", "How long.", TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(1), TimeSpan.FromHours(1)) with { Takes = Takes.Restart };

    private sealed class Odd(params Setting[] settings) : IModule
    {
        public ModuleInfo Info => new("odd", "Odd", "", "list", "#fff", [new("/odd/one", "One", "list")], [], Settings: settings);
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }
        public void Map(IEndpointRouteBuilder routes) { }
    }

    private static SettingsReader Reader(params KeptSetting[] rows)
    {
        var reader = new SettingsReader(new ModuleSet([new Odd(Size, Photo, Look, Wait), new Alpha(), new ChoresPart()], new ConfigurationBuilder().Build()));
        reader.TakeUp(new(rows, People, new(1, default)));
        return reader;
    }

    private static KeptSetting Home(string id, string? value) => new(id, From.Household, null, "", new(value));
    private static KeptSetting Of(Guid person, string id, string? value) => new(id, From.Person, person, "", new(value));
    private static ClaimsPrincipal SignedIn(string subject) => new(new ClaimsIdentity([new("sub", subject)], "test"));

    [Fact]
    public void Each_has_their_own_and_everyone_else_the_homes()
    {
        var reader = Reader(Home("odd.size", "20"), Of(Alex, "odd.size", "30"));
        Assert.Equal(20, reader.Get(Size));
        Assert.Equal(30, reader.Get(Size, Whom.Person(SignedIn("alex"))));
        Assert.Equal(30, reader.Get(Size, Alex));
        Assert.Equal(20, reader.Get(Size, Whom.Person("robin")));
        Assert.Equal(20, reader.Get(Size, Whom.Person("someone new")));
        Assert.Equal(20, reader.Get(Size, Whom.Person(new ClaimsPrincipal(new ClaimsIdentity()))));
        Assert.Equal(10, reader.Get(Size, Whom.Platform));
        // Asking about many who chose nothing keeps one answer, not one each.
        for (var i = 0; i < 100; i++) reader.Get(Size, Whom.Person("nobody" + i));
        Assert.Equal(2, reader.Kept.Answers.Count);
    }

    /// <summary>One that isn't on or off is a child's own, over the home's, and may be more than it.</summary>
    [Fact]
    public void A_child_may_have_a_number_of_their_own()
    {
        var most = Setting.Number("odd.most", null, "Most", "In a day.", 3, 1, 9) with { Lowest = SettingLevel.Subject };
        var modules = new ModuleSet([new Odd(most, Size), new Alpha()], new ConfigurationBuilder().Build());
        Assert.Equal((true, false), (modules.HasSubjects("odd"), modules.HasSubjects("alpha")));
        var reader = new SettingsReader(modules);
        reader.TakeUp(new([Home("odd.most", "4"), new("odd.most", From.Subject, null, "1", new("7"))], People, new(1, default)));
        Assert.Equal((7, 4, 4), (reader.Get(most, Whom.For("1")), reader.Get(most, Whom.For("2")), reader.Get(most)));
        // Capped above, theirs is held to that as the home's is.
        reader.TakeUp(new([new("odd.most", From.Platform, null, "", new(Most: 5)), new("odd.most", From.Subject, null, "1", new("7"))], People, new(2, default)));
        Assert.Equal((5, 3), (reader.Get(most, Whom.For("1")), reader.Get(most)));
    }

    [Fact]
    public void One_change_leaves_the_rest_and_is_in_use_at_the_next_question()
    {
        var reader = Reader(Home("odd.size", "20"), Of(Alex, "odd.size", "30"));
        Assert.Equal(30, reader.Get(Size, Alex));
        reader.TakeUp(reader.Kept.With([Of(Alex, "odd.size", null)], People, new(2, default)));
        Assert.Equal((20, 20), (reader.Get(Size, Alex), reader.Get(Size)));
    }

    /// <summary>A version number says nothing by itself: tables made again count from 1, and a container that has seen as many would never look.</summary>
    [Fact]
    public void Versions_count_only_against_the_same_tables()
    {
        var (these, others, its) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var kept = new KeptSettings([], People, new(5, these, 3, its));
        Assert.True(kept.GoesOnTo(new(5, these, 3, its)));
        Assert.True(kept.GoesOnTo(new(8, these, 3, its)));
        Assert.True(kept.GoesOnTo(new(5, these, 4, its)));
        Assert.False(kept.GoesOnTo(new(4, these, 3, its))); // a kept copy put back
        Assert.False(kept.GoesOnTo(new(8, these, 2, its)));
        Assert.False(kept.GoesOnTo(new(5, others, 3, its)));
        Assert.False(kept.GoesOnTo(new(8, others, 3, its)));
        Assert.False(kept.GoesOnTo(new(5, these, 3, others)));
        Assert.False(KeptSettings.Nothing.GoesOnTo(default));
        Assert.True(kept.With([], People, new(6, these, 3, its)).GoesOnTo(new(6, these, 3, its)));
        Assert.False(kept.With([], People, new(6, these, 3, its)).GoesOnTo(new(5, these, 3, its)));
    }

    [Fact]
    public void What_follows_goes_by_what_that_is_for_them()
    {
        var reader = Reader(Of(Alex, "odd.size", "30"), Of(Robin, "odd.photo", "7"));
        Assert.Equal((10, 30, 7), (reader.Get(Photo), reader.Get(Photo, Alex), reader.Get(Photo, Robin)));
    }

    [Fact]
    public void A_screens_own_is_its_cookies()
    {
        var reader = Reader(Home("odd.look", "night"));
        HttpContext On(string? cookie)
        {
            var context = new DefaultHttpContext { User = SignedIn("alex") };
            if (cookie is not null) context.Request.Headers.Cookie = "odd.look=" + cookie;
            return context;
        }

        Assert.Equal("day", reader.Get(Look, Whom.Asking(On("day"))));
        Assert.Equal("night", reader.Get(Look, Whom.Asking(On(null))));
        Assert.Equal("night", reader.Get(Look, Whom.Asking(On("nonsense"))));
    }

    [Fact]
    public void What_takes_a_restart_stays_as_it_began()
    {
        var reader = Reader(Home("odd.wait", "120"));
        reader.TakeUp(reader.Kept.With([Home("odd.wait", "240"), Home("odd.size", "20")], People, new(2, default)));
        Assert.Equal((TimeSpan.FromMinutes(2), 20), (reader.Get(Wait), reader.Get(Size)));
    }

    [Fact]
    public void Before_the_database_answers_the_servers_files_hold()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Odd:Size"] = "40", ["Odd:Photo"] = "huge", ["Odd:Wait"] = "00:02:00", ["Foyer:Fixed"] = "odd.size" }).Build();
        var modules = new ModuleSet([new Odd(Size, Photo, Look, Wait)], configuration);
        var reader = new SettingsReader(modules, HouseholdSettings.InFiles(modules, configuration));
        Assert.Equal((40, 40, TimeSpan.FromMinutes(2)), (reader.Get(Size), reader.Get(Photo), reader.Get(Wait)));
        reader.TakeUp(new([Home("odd.size", "20"), Home("odd.photo", "3")], People, new(1, default)));
        Assert.Equal((40, 3), (reader.Get(Size), reader.Get(Photo))); // the first is named in Foyer:Fixed
    }

    [Fact]
    public void One_no_part_declares_is_a_mistake() => Assert.Throws<ArgumentException>(() => Reader().Get(Setting.Number("odd.other", null, "Other", "None.", 1, 0, 2)));

    public static TheoryData<Setting[], string> Mistakes => new()
    {
        { [Photo], "follows 'odd.size'" },
        { [Photo, Size with { Follows = "odd.photo" }], "follows itself" },
        { [Size with { Lowest = SettingLevel.Household, Highest = SettingLevel.Person }], "no lower" },
        { [Size with { Highest = SettingLevel.Subject }], "not both" },
        { [Look with { Cookie = null }], "names its cookie" },
        { [Size with { Least = 11 }], "can't usually be '10'" },
        { [Size with { Narrowing = true }], "on or off" },
        { [Size with { Lowest = SettingLevel.Household, Children = true }], "isn't anyone's own" },
        { [Setting.Flag("odd.day.on", null, "On", "Taken.", true)], "notifications'" },
        { [Size with { Needs = "odd.change" }], "isn't a permission" },
    };

    [Theory, MemberData(nameof(Mistakes), DisableDiscoveryEnumeration = true)]
    public void A_mistake_in_one_stops_it_starting(Setting[] settings, string said) =>
        Assert.Contains(said, Assert.Throws<InvalidOperationException>(() => new ModuleSet([new Odd(settings)], new ConfigurationBuilder().Build())).Message);

    private static readonly DateTimeOffset Then = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static OldPlaces.Everything Old(OldPlaces.OldSetting[]? settings = null, OldPlaces.OldFeature[]? features = null, OldPlaces.OldNotification[]? notifications = null, OldPlaces.OldZone[]? zones = null) =>
        new(settings ?? [], features ?? [], notifications ?? [], zones ?? []);

    private static IReadOnlyList<OldPlaces.Change> Differences(OldPlaces.Everything old, params KeptSetting[] now) => OldPlaces.Differences(old, new(now, People), Reader());

    /// <summary>The first time: everything there is, with who said it and when; what no version knows any more too, in case one does again.</summary>
    [Fact]
    public void Everything_chosen_before_is_taken_up()
    {
        var old = Old([new("alpha.seats", "6", Alex, Then), new("alpha.style", null, null, null), new("retired.thing", "x", null, Then), new("home.model:alpha.tidy", "far", Alex, Then), new("home.agreed:alpha:1", "yes", Alex, Then)],
            [new(ChoresPart.Rota, "1", false, Alex, Then)], [new(Robin, "alpha.dinner", false, 3, new(18, 30), Then), new(Alex, "alpha.dinner", true, null, null, Then)], [new(Alex, "Australia/Perth")]);
        Assert.Equal(
        [
            new("alpha.seats", From.Household, null, "", "6", Alex, Then), new("retired.thing", From.Household, null, "", "x", null, Then), new(ChoresPart.Rota, From.Subject, null, "1", "false", Alex, Then),
            new("home.time_zone", From.Person, Alex, "", "Australia/Perth", Alex, null), new("alpha.dinner.on", From.Person, Robin, "", "false", Robin, Then),
            new("alpha.dinner.days_ahead", From.Person, Robin, "", "3", Robin, Then), new("alpha.dinner.at", From.Person, Robin, "", "18:30", Robin, Then), new("alpha.dinner.on", From.Person, Alex, "", "true", Alex, Then),
        ], Differences(old));
    }

    /// <summary>What this version wrote in both places is no news, or each start would undo something.</summary>
    [Fact]
    public void Nothing_is_taken_up_twice()
    {
        var old = Old([new("alpha.seats", "6", Alex, Then), new("alpha.style", null, null, null)], [new(ChoresPart.Rota, "1", false, Alex, Then)], [new(Robin, "alpha.dinner", true, 3, null, Then)], [new(Alex, "Australia/Perth")]);
        Assert.Empty(Differences(old, Home("alpha.seats", "6"), new(ChoresPart.Rota, From.Subject, null, "1", new("false")), Of(Robin, "alpha.dinner.days_ahead", "3"), Of(Alex, "home.time_zone", "Australia/Perth"),
            // And the home's own usual for a notification has no old place.
            Home("alpha.dinner.at", "18:00")));
    }

    /// <summary>Gone back a version and forward again: what was chosen meanwhile is what they want.</summary>
    [Fact]
    public void What_the_older_version_changed_meanwhile_wins()
    {
        KeptSetting[] now = [Home("alpha.seats", "6"), new(ChoresPart.Rota, From.Subject, null, "1", new("false")), Of(Robin, "alpha.dinner.on", "false"), Of(Alex, "home.time_zone", "Australia/Perth")];
        Assert.Equal([new("alpha.seats", From.Household, null, "", null, Alex, Then), new("alpha.dinner.on", From.Person, Robin, "", "true", Robin, Then),
                new(ChoresPart.Rota, From.Subject, null, "1", null, null, null), new("home.time_zone", From.Person, Alex, "", null, null, null)],
            Differences(Old([new("alpha.seats", null, Alex, Then)], notifications: [new(Robin, "alpha.dinner", true, null, null, Then)]), now).OrderBy(c => c.When is null).ThenBy(c => c.Setting == "home.time_zone").ThenBy(c => c.At == From.Person));
    }

    /// <summary>The old place always has on or off, so a row written there for a time alone says what held then. When what's usual has changed since, that isn't their choice; said by the older version, it is.</summary>
    [Fact]
    public void Who_chose_only_a_time_has_not_chosen_on_or_off()
    {
        KeptSetting[] now = [Of(Robin, "alpha.dinner.at", "18:30"), Of(Robin, "alpha.dinner.on", null) with { SaidOn = true }, Home("alpha.dinner.on", "false")];
        OldPlaces.Everything Said(bool on) => Old(notifications: [new(Robin, "alpha.dinner", on, null, new(18, 30), Then)]);
        Assert.Empty(Differences(Said(true), now));
        Assert.Equal([new("alpha.dinner.on", From.Person, Robin, "", "false", Robin, Then)], Differences(Said(false), now));
    }

    [Fact]
    public void One_without_a_key_can_be_fixed_too()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Foyer:Fixed"] = "odd.look, odd.typo" }).Build();
        var modules = new ModuleSet([new Odd(Look)], configuration);
        var reader = new SettingsReader(modules, HouseholdSettings.InFiles(modules, configuration));
        reader.TakeUp(new([Home("odd.look", "night")], People, new(1, default)));
        Assert.Equal("day", reader.Get(Look));
    }

    [Fact]
    public void Each_kind_of_notification_has_its_settings()
    {
        var reader = Reader(Of(Alex, "alpha.dinner.at", "18:30"), Of(Alex, "alpha.dinner.on", "false"));
        Assert.Equal((false, 1, new TimeOnly(18, 30)), (reader.Get(NotificationSettings.IsOn("alpha.dinner", Alpha.Dinner), Alex), reader.Get(NotificationSettings.DaysAhead("alpha.dinner", Alpha.Dinner), Alex), reader.Get(NotificationSettings.At("alpha.dinner", Alpha.Dinner), Alex)));
        Assert.True(reader.Get(NotificationSettings.IsOn("alpha.dinner", Alpha.Dinner), Robin));
        Assert.Single(NotificationSettings.Of("chores.turn", ChoresPart.Turn));
        Assert.Equal("alpha.dinner", NotificationSettings.KindOf("alpha.dinner.days_ahead"));
        Assert.Null(NotificationSettings.KindOf("alpha.seats"));
    }

    [Theory]
    [Setting("home.time_zone")]
    [InlineData(null, null, null, "Australia/Brisbane")]
    [InlineData("Australia/Perth", null, null, "Australia/Perth")]
    [InlineData("Australia/Perth", null, "Europe/Paris", "Europe/Paris")]
    [InlineData("Australia/Perth", "Asia/Tokyo", "Europe/Paris", "Asia/Tokyo")]
    [InlineData("Australia/Perth", "Mars/Olympus", null, "Australia/Perth")]
    public void Their_own_zone_then_their_browsers_then_the_homes(string? home, string? own, string? device, string zone) =>
        Assert.Equal(zone, Zones.Of(Reader(Home("home.time_zone", home), Of(Alex, "home.time_zone", own)).Work(HomeSettings.TimeZone, Alex), device).Id);

    /// <summary>What one home chose, its people and the companies it agreed to are nothing to another. What's Foyer's own is the same for both.</summary>
    [Fact]
    public void Each_home_has_its_own_choices()
    {
        var modules = new ModuleSet([new Alpha()], new ConfigurationBuilder().Build());
        var (reader, a, b, most) = (new SettingsReader(modules), Guid.NewGuid(), Guid.NewGuid(), Foyer.Host.Notifications.PagesSent.AnHour);
        var models = new Foyer.Host.Models.ModelChoices(modules, new ConfigurationBuilder().Build(), reader);
        T In<T>(Guid home, Func<T> what)
        {
            using var _ = CurrentHome.Be(home);
            return what();
        }

        foreach (var (home, zone, sent) in new[] { (a, "Europe/Oslo", "50"), (b, "Asia/Tokyo", "60") })
        {
            In(home, () =>
            {
                reader.TakeUp(new([new(HomeSettings.TimeZone.Id, From.Household, null, "", new(zone)), new(most.Id, From.Platform, null, "", new(sent))], new Dictionary<string, Guid>(), new(1, default, Servers: sent == "50" ? 1 : 2)));
                models.TakeUp(new Dictionary<string, string> { [Foyer.Host.Models.ModelChoices.RowOf(Foyer.Host.Models.ModelChoices.Home)] = zone });
                return true;
            });
        }

        foreach (var (home, zone) in new[] { (a, "Europe/Oslo"), (b, "Asia/Tokyo"), (a, "Europe/Oslo") })
        {
            Assert.Equal((zone, zone), In(home, () => (reader.Get(HomeSettings.TimeZone, Whom.Home), models.ChosenFor(Foyer.Host.Models.ModelChoices.Home))));
            Assert.Equal(zone, In(home == a ? b : a, () =>
            {
                // Asked for the one home, in the middle of something of the other's.
                var whom = In(home, () => Whom.Home);
                return reader.Get(HomeSettings.TimeZone, whom);
            }));
        }

        // The latest that anybody has read, in any home or none.
        using var nowhere = CurrentHome.None();
        Assert.Equal(60, reader.Get(most));
        // One who read before that change, and only now gets here, doesn't put it back.
        In(a, () =>
        {
            reader.TakeUp(new([new(most.Id, From.Platform, null, "", new("50"))], new Dictionary<string, Guid>(), new(1, default, Servers: 1)));
            return true;
        });
        Assert.Equal(60, reader.Get(most));
    }

    /// <summary>A home that isn't here is read, by whoever asks first. Nobody is told what's usual for want of knowing what was chosen.</summary>
    [Fact]
    public void One_that_was_forgotten_is_read_again()
    {
        var memory = new HomeMemory(1 << 20);
        var reader = new SettingsReader(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()), memory: memory);
        var read = 0;
        reader.Missing = () =>
        {
            read++;
            reader.TakeUp(new([new(HomeSettings.TimeZone.Id, From.Household, null, "", new("Asia/Tokyo"))], new Dictionary<string, Guid>(), new(1, default)));
            return reader.Mine;
        };
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        void Ask(Guid home)
        {
            using var _ = CurrentHome.Be(home);
            Assert.Equal("Asia/Tokyo", reader.Get(HomeSettings.TimeZone));
        }

        foreach (var home in new[] { a, a, b, b }) Ask(home);
        using (CurrentHome.Be(a)) Assert.True(memory.ForgetHomeAsync().IsCompletedSuccessfully);
        foreach (var home in new[] { a, a, b }) Ask(home);
        Assert.Equal(3, read);
    }

    /// <summary>Where the memory has no room it takes longer, and is as right.</summary>
    [Fact]
    public void One_that_cant_be_remembered_is_read_each_time()
    {
        var reader = new SettingsReader(new ModuleSet([new Alpha()], new ConfigurationBuilder().Build()), memory: new(1));
        reader.Missing = () => new() { Kept = new([new(HomeSettings.TimeZone.Id, From.Household, null, "", new("Asia/Tokyo"))], new Dictionary<string, Guid>(), new(1, default)) };
        using var _ = CurrentHome.Be(Guid.NewGuid());
        Assert.Equal("Asia/Tokyo", reader.Get(HomeSettings.TimeZone));
        Assert.Equal("Asia/Tokyo", reader.Get(HomeSettings.TimeZone));
    }
}
