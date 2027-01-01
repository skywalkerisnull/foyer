using Foyer;
using Foyer.Tests;
using Mise.Contracts.Household.V1;
using Mise.Server;
using Mise.Server.Web;

namespace Mise.UnitTests.Household;

/// <summary>What Mise asks while Foyer is being set up, from what's there.</summary>
public sealed class KitchenSetupTests
{
    private static HomePerson Home(string name, PersonKind kind = PersonKind.Adult) => new(Guid.NewGuid(), name, 1, kind, null, false);
    private static Person Eats(string name, bool said = false, params string[] allergies)
    {
        var person = new Person { Name = name, AllergiesSaid = said || allergies.Length > 0 };
        person.Allergies.AddRange(allergies);
        return person;
    }

    private static SetupStep Step(string id, IReadOnlyList<Person> people, IReadOnlyList<HomePerson>? missing = null, int recipes = 0, int meals = 0) =>
        KitchenSetup.Steps(people, missing ?? [], recipes, meals, new Chosen(), false).Single(s => s.Id == id);

    [Fact]
    public void None_and_nobody_has_asked_are_different()
    {
        Assert.Equal("Nobody has said if Juno or Kit has an allergy", Step(KitchenSetup.Allergies, [Eats("Alex", false, "peanuts"), Eats("Juno"), Eats("Kit")]).Must);
        Assert.Equal("Nobody has said if Juno has an allergy", Step(KitchenSetup.Allergies, [Eats("Alex", said: true), Eats("Juno")]).Must);
        var settled = Step(KitchenSetup.Allergies, [Eats("Alex", said: true), Eats("Juno", false, "sesame")]);
        Assert.True(settled.Done);
        Assert.Null(settled.Must);
    }

    [Fact]
    public void Those_foyer_knows_and_mise_doesnt_are_offered_but_not_guests()
    {
        var home = new HomePeople([Home("Alex"), Home("  juno ", PersonKind.Child), Home("Kit", PersonKind.Child), Home("Nan", PersonKind.Guest)], "1");
        var missing = KitchenSetup.NotHere(home, [Eats("Alex"), Eats("Juno")]);
        Assert.Equal(["Kit"], missing.Select(p => p.Name));
        Assert.Equal((false, "Kit isn’t in Mise yet"), (Step(KitchenSetup.Eating, [], missing).Done, Step(KitchenSetup.Eating, [], missing).Detail));
        Assert.True(Step(KitchenSetup.Eating, []).Done);
    }

    /// <summary>A home that searches needs a store of its own. Nobody is given one.</summary>
    [Theory]
    [InlineData(true, true, 0, true), InlineData(true, true, 7, false), InlineData(true, false, 0, false), InlineData(false, true, 0, false)]
    public void The_store_is_asked_for_where_products_are_looked_up(bool canSearch, bool coles, int store, bool asked)
    {
        var settings = new Chosen().With(MiseSettings.Coles, coles).With(MiseSettings.ColesStore, store);
        var shop = KitchenSetup.Steps([], [], 1, 0, settings, canSearch).Single(s => s.Id == KitchenSetup.Shop);
        Assert.Equal(asked, shop.Must is not null);
        Assert.True(shop.BySaying);
    }

    [Fact]
    public void Starters_are_asked_only_where_there_are_no_recipes() =>
        Assert.Equal((false, true), (Step(KitchenSetup.Starters, []).Done, Step(KitchenSetup.Starters, [], recipes: 1).Done));

    [Fact]
    public void Ready_made_meals_are_asked_only_where_there_are_none() =>
        Assert.Equal((false, true), (Step(KitchenSetup.Meals, []).Done, Step(KitchenSetup.Meals, [], meals: 1).Done));

    [Theory]
    [InlineData("None", 0), InlineData("nil.", 0), InlineData("peanuts, sesame", 2), InlineData("none, peanuts", 2)]
    public void None_typed_is_none(string typed, int foods) => Assert.Equal(foods, KitchenSetup.Said(typed)!.Count);

    [Theory, InlineData(""), InlineData(" , "), InlineData(null)]
    public void Nothing_typed_says_nothing(string? typed) => Assert.Null(KitchenSetup.Said(typed));
}
