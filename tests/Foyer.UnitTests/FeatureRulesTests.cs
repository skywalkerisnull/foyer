using Foyer.Chores;
using Foyer.Host.Home;
using Foyer.Host.Parts;
using Foyer.StandIns;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foyer.UnitTests;

/// <summary>ADR-0012: what's on, and what stops a container starting. The rest needs a database (FeaturesTests).</summary>
public class FeatureRulesTests
{
    private const string Rota = ChoresPart.Rota, Stars = ChoresPart.Stars;

    /// <param name="chosen">As kept: "Features:chores.rota" for the household, with ":1" after it for one child.</param>
    private static IFeatures Of(Dictionary<string, string?>? chosen = null, Dictionary<string, string?>? given = null)
    {
        var live = new LiveSettings();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(given ?? []).Add(live).Build();
        live.Apply(new(chosen ?? [], StringComparer.OrdinalIgnoreCase));
        return new HouseholdFeatures(new ModuleSet([new Alpha(), new ChoresPart()], configuration), configuration, live, null!);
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
        if (household is not null) chosen["Features:" + Rota] = household;
        if (child is not null) chosen[$"Features:{Rota}:1"] = child;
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
        Assert.False(Of(new() { ["Features:" + Stars] = "false" }, new() { ["Features:" + Stars] = "true" }).On(Stars));
    }

    /// <summary>One that's for everyone alone has no answer of a child's, whatever was once kept; nor can a container be given one the settings page wouldn't show.</summary>
    [Fact]
    public void Only_what_can_be_chosen_for_each_is()
    {
        Assert.True(Of(new() { ["Features:" + Stars] = "true", [$"Features:{Stars}:1"] = "false" }).On(Stars, "1"));
        Assert.True(Of(given: new() { [$"Features:{Rota}:1"] = "false" }).On(Rota, "1"));
    }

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
    };

    [Theory, MemberData(nameof(Mistakes), DisableDiscoveryEnumeration = true)]
    public void A_mistake_in_what_a_part_lists_stops_it_starting(IModule part, string said) =>
        Assert.Contains(said, Assert.Throws<InvalidOperationException>(() => new ModuleSet([part, new ChoresPart()], new ConfigurationBuilder().Build())).Message);
}
