using Foyer.Chores;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>ADR-0012: what's on, and what stops a container starting. The rest needs a database: FeaturesTests, among the integration tests.</summary>
public class FeatureRulesTests
{
    private const string Rota = ChoresPart.Rota, Stars = ChoresPart.Stars;

    /// <param name="chosen">"chores.rota" for the household, with ":1" after it for one child.</param>
    private static HouseholdFeatures Of(Dictionary<string, string?>? chosen = null, Dictionary<string, string?>? given = null) => new(Modules(given), Reader(chosen, given), null!);

    private static ModuleSet Modules(Dictionary<string, string?>? given = null) => new([new Alpha(), ChoresPart.Asking()], new ConfigurationBuilder().AddInMemoryCollection(given ?? []).Build());

    private static SettingsReader Reader(Dictionary<string, string?>? chosen = null, Dictionary<string, string?>? given = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(given ?? []).Build();
        var modules = Modules(given);
        var settings = new SettingsReader(modules, HouseholdSettings.InFiles(modules, configuration));
        settings.TakeUp(new((chosen ?? []).Select(c => c.Key.Split(':') is [var feature, var subject] ? new KeptSetting(feature, From.Subject, null, subject, new(c.Value)) : new(c.Key, From.Household, null, "", new(c.Value))), new Dictionary<string, Guid>()));
        return settings;
    }

    [Theory]
    [InlineData(null, null, true)]       // nothing said
    [InlineData(null, "false", false)]   // this one narrowed
    [InlineData("true", null, true)]
    [InlineData("true", "false", false)]
    [InlineData("false", null, false)]   // unsaid follows the household
    [InlineData("false", "true", false)] // the household's off beats a child's on
    [InlineData("false", "false", false)]
    public void A_child_can_only_narrow_what_the_household_has(string? household, string? child, bool on)
    {
        var chosen = new Dictionary<string, string?>();
        if (household is not null) chosen[Rota] = household;
        if (child is not null) chosen[$"{Rota}:1"] = child;
        var features = Of(chosen);
        Assert.Equal(on, features.On(Rota, "1"));
        // Nothing said of one is anything to another.
        Assert.Equal(household != "false", features.On(Rota));
        Assert.Equal(household != "false", features.On(Rota, "2"));
    }

    [Fact]
    public void Unsaid_it_is_what_the_part_or_the_container_says()
    {
        Assert.True(Of().On(Rota));
        Assert.False(Of().On(Stars));
        Assert.True(Of(given: new() { ["Features:" + Stars] = "true" }).On(Stars));
        Assert.False(Of(new() { [Stars] = "false" }, new() { ["Features:" + Stars] = "true" }).On(Stars));
    }

    /// <summary>One that's for everyone alone has no answer of a child's, whatever was once kept; nor can a container be given one the settings page wouldn't show.</summary>
    [Fact]
    public void Only_what_can_be_chosen_for_each_is()
    {
        Assert.True(Of(new() { [Stars] = "true", [$"{Stars}:1"] = "false" }).On(Stars, "1"));
        Assert.True(Of(given: new() { [$"Features:{Rota}:1"] = "false" }).On(Rota, "1"));
    }

    [Fact]
    public void A_setting_goes_with_its_feature_and_comes_back_as_it_was()
    {
        (string, Setting)[] all = [("chores", ChoresPart.Most), ("alpha", Setting.Flag("alpha.s", null, "S", "", true))];
        var on = Of(new() { [ChoresPart.Most.Id] = "5" }).Sort(all);
        Assert.Equal(2, on.Shown.Count);
        Assert.Empty(on.Hidden);

        var off = Of(new() { [ChoresPart.Most.Id] = "5", [Rota] = "false" });
        var (shown, hidden) = off.Sort(all);
        Assert.Equal("alpha.s", Assert.Single(shown).Setting.Id);
        var one = Assert.Single(hidden);
        Assert.Equal(("chores", Rota, "Rota", "Most jobs", ""), (one.Part, one.Feature, one.Title, Assert.Single(one.Settings), one.Subject));
        Assert.Contains("Rota", Assert.Throws<Grpc.Core.RpcException>(() => off.Check(ChoresPart.Most)).Status.Detail);
    }

    /// <summary>A part is asked about what would be in force, and not at all when nothing would be different.</summary>
    [Theory]
    [InlineData("false", null, "1", "true", "false", "false")]  // off for the home, whatever is said of a child
    [InlineData("true", "false", "1", "true", "false", "true")]
    [InlineData("true", "false", "1", null, "false", "true")]    // put back
    [InlineData("true", null, "1", "true", "true", "true")]
    [InlineData("false", null, null, null, "false", "true")]     // the home's put back
    [InlineData("true", null, null, "false", "true", "false")]
    public void What_a_change_comes_to_is_what_would_be_in_force(string home, string? child, string? subject, string? value, string now, string then)
    {
        var chosen = new Dictionary<string, string?> { [Rota] = home };
        if (child is not null) chosen[$"{Rota}:1"] = child;
        var reader = Reader(chosen);
        Assert.Equal((now, then), reader.Change(reader.Find(Rota)!, value, subject));
        // Only worked out: nothing is changed by asking.
        Assert.Equal(now, reader.Work(reader.Find(Rota)!, subject is null ? Whom.Home : Whom.For(subject)).Value);
    }

    [Fact]
    public void Off_for_one_child_a_setting_is_hidden_for_that_one_alone()
    {
        var features = Of(new() { [$"{Rota}:1"] = "false" });
        Assert.Equal("Rota", features.Hides(ChoresPart.Most, "1"));
        Assert.Null(features.Hides(ChoresPart.Most, "2"));
        Assert.Null(features.Hides(ChoresPart.Most));
    }

    [Fact]
    public void What_a_kind_of_notification_is_chosen_with_goes_with_its_feature() =>
        Assert.All(Host.Notifications.NotificationSettings.Of("chores.turn", ChoresPart.Turn), s => Assert.Equal(Rota, s.Feature));

    [Theory]
    [InlineData("chores.rotas")]
    [InlineData("Chores.rota")]
    [InlineData("")]
    public void An_unknown_feature_throws(string id)
    {
        Assert.Throws<ArgumentException>(() => Of().On(id));
        Assert.Throws<ArgumentException>(() => Of().On(id, "1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1:2")]
    [InlineData("Robin")]
    public void What_cant_be_a_childs_id_throws(string child) => Assert.Throws<ArgumentException>(() => Of().On(Rota, child));

    private sealed class Odd(params Feature[] switches) : IModule
    {
        public IReadOnlyList<Tab> Tabs { get; init; } = [new("/odd/one", "One", "list")];
        public NotificationKind[] Kinds { get; init; } = [];
        public Setting[] Settings { get; init; } = [];
        public ModuleInfo Info => new("odd", "Odd", "", "list", "#fff", Tabs, [], Switches: switches, Notifications: Kinds, Settings: Settings);
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }
        public void Map(IEndpointRouteBuilder routes) { }
    }

    private static Feature A(string id) => new(id, "A", "");

    public static TheoryData<IModule, string> Mistakes => new()
    {
        { new Odd(A("other.thing")), "can't be called 'other.thing'" },
        { new Odd(A("odd.Thing")), "can't be called 'odd.Thing'" },
        { new Odd(A("odd.a:b")), "can't be called 'odd.a:b'" },
        { new Odd(A("odd.a"), A("odd.a")), "Two settings are 'odd.a'" },
        { new Odd(A("odd.a")) { Tabs = [new("/odd/one", "One", "list", Feature: "odd.a")] }, "first tab" },
        { new Odd(A("odd.a")) { Tabs = [new("/odd/one", "One", "list"), new("/odd/two", "Two", "list", Feature: "odd.b")] }, "no feature called 'odd.b'" },
        { new Odd(A("odd.a")) { Tabs = [new("/odd/one", "One", "list"), new("/odd/two", "Two", "list", Feature: Rota)] }, "no feature called 'chores.rota'" },
        { new Odd(A("odd.a")) { Kinds = [new("k", "K", "", Feature: "odd.b")] }, "no feature called 'odd.b'" },
        { new Odd { Settings = [Setting.Flag("odd.s", "Features:odd.s", "S", "", true)] }, "isn't the household's to set" },
        { new Odd(A("odd.a")) { Settings = [Setting.Flag("odd.s", null, "S", "", true) with { Feature = "odd.b" }] }, "odd.s goes with a feature, and its part has no feature called 'odd.b'" },
        { new Odd(A("odd.a")) { Settings = [Setting.Flag("odd.s", null, "S", "", true) with { Feature = Rota }] }, "no feature called 'chores.rota'" },
        { new Odd(A("odd.a")) { Settings = [Setting.Flag("odd.s", null, "S", "", true) with { Lowest = SettingLevel.Person, AsksFirst = true }] }, "asks what it changes" },
    };

    [Theory, MemberData(nameof(Mistakes), DisableDiscoveryEnumeration = true)]
    public void A_mistake_in_what_a_part_lists_stops_it_starting(IModule part, string said) =>
        Assert.Contains(said, Assert.Throws<InvalidOperationException>(() => new ModuleSet([part, new ChoresPart()], new ConfigurationBuilder().Build())).Message);

    /// <summary>Taken for the usual, a mistyped "off" would leave it on.</summary>
    [Theory]
    [InlineData("off")]
    [InlineData("0")]
    [InlineData("")]
    public void What_a_container_is_given_is_true_or_false_or_it_doesnt_start(string given)
    {
        var said = Assert.Throws<InvalidOperationException>(() => Of(given: new() { ["Features:" + Rota] = given })).Message;
        Assert.Contains("Features:chores.rota", said);
        Assert.Contains("true or false", said);
    }

    [Theory]
    [InlineData("True", true)] // as JSON's true is read
    [InlineData(" false ", false)]
    public void What_a_container_is_given_can_be_written_loosely(string given, bool on) => Assert.Equal(on, Of(given: new() { ["Features:" + Rota] = given }).On(Rota));

    /// <summary>A name mistyped where an address asks for it, or features for each of nothing: found as it starts, before the database.</summary>
    [Theory]
    [InlineData(true, "needs a feature called 'mistake.typo'")]
    [InlineData(false, "registers one IFeatureSubjects")]
    public async Task A_mistake_stops_the_container_starting(bool typo, string said)
    {
        var app = Host.FoyerApp.Create(["--environment=Testing", "--Auth:Authority=http://localhost:1/foyer", "--ConnectionStrings:foyer=Host=unused", "--Logging:LogLevel:Default=None"], [new Mistaken(typo)]);
        await using var _ = app;
        Assert.Contains(said, (await Assert.ThrowsAsync<InvalidOperationException>(() => Host.FoyerApp.StartFoyerAsync(app, TestContext.Current.CancellationToken))).Message);
    }

    private sealed class Mistaken(bool typo) : IModule
    {
        public ModuleInfo Info => new("mistake", "Mistake", "", "list", "#fff", [new("/mistake/one", "One", "list")], [], Switches: [new("mistake.thing", "Thing", "", ForEach: !typo)]);
        public System.Reflection.Assembly Pages => typeof(Feature).Assembly;
        public void AddServices(IServiceCollection services, IConfiguration configuration) { }
        public void Map(IEndpointRouteBuilder routes)
        {
            if (typo) routes.MapGet("/v1/thing", [NeedsFeature("mistake.typo")] () => "");
        }
    }
}
