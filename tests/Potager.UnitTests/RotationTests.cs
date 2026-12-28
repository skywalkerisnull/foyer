using Potager.Contracts.Garden.V1;
using Potager.Rules;

namespace Potager.UnitTests;

public class RotationTests
{
    private static readonly DateOnly Out = new(2026, 4, 12);
    private static Grown Was(Family family = Family.Tomato, string plant = "Tomatoes", DateOnly? from = null, DateOnly? to = null, Plot? area = null) => new(family, plant, from ?? Out.AddMonths(-5), to ?? Out, area);
    private static string? Says(Family family, DateOnly start, Plot? area = null, params Grown[] there) => Rotation.Before(family, start, area, there, 3) is { } before ? Rotation.Says(before, 3) : null;

    [Fact]
    public void The_same_family_within_three_years_is_warned()
    {
        // Capsicums after tomatoes.
        Assert.Equal("Tomato family was here until April 2026 (tomatoes). Best to wait until April 2029, or use another bed.", Says(Family.Tomato, new(2026, 9, 1), null, Was()));
        Assert.NotNull(Says(Family.Tomato, Out, null, Was()));
        Assert.Null(Says(Family.Pea, new(2026, 9, 1), null, Was()));
        // The latest is what the wait is from.
        Assert.Contains("(potatoes)", Says(Family.Tomato, new(2026, 9, 1), null, Was(plant: "Potatoes"), Was(from: new(2024, 9, 1), to: new(2025, 2, 1))));
    }

    [Fact]
    public void Three_years_on_its_clear()
    {
        Assert.NotNull(Says(Family.Tomato, Out.AddYears(3).AddDays(-1), null, Was()));
        Assert.Null(Says(Family.Tomato, Out.AddYears(3), null, Was()));
    }

    [Fact, Setting("potager.rotation_rest")]
    public void A_home_may_rest_a_bed_for_four_years()
    {
        Assert.Null(Rotation.Before(Family.Tomato, Out.AddYears(3), null, [Was()], 3));
        Assert.Contains("until April 2030", Rotation.Says(Rotation.Before(Family.Tomato, Out.AddYears(3), null, [Was()], 4)!, 4), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Family.Daisy), InlineData(Family.Grass), InlineData(Family.Mint), InlineData(Family.Rose), InlineData(Family.MorningGlory), InlineData(Family.Other)]
    public void Lettuce_and_corn_go_anywhere(Family family) => Assert.Null(Says(family, new(2026, 9, 1), null, Was(family)));

    [Fact]
    public void Places_that_dont_overlap_dont_warn()
    {
        var (left, right) = (new Plot(0, 0, 100, 100), new Plot(100, 0, 100, 100));
        Assert.Null(Says(Family.Tomato, new(2026, 9, 1), right, Was(area: left)));
        Assert.NotNull(Says(Family.Tomato, new(2026, 9, 1), left, Was(area: left)));
        // Nobody said where one of them was.
        Assert.NotNull(Says(Family.Tomato, new(2026, 9, 1), null, Was(area: left)));
        Assert.NotNull(Says(Family.Tomato, new(2026, 9, 1), left, Was()));
    }

    [Fact]
    public void A_pot_is_never_warned() => Assert.Equal([true, true, false, false], new[] { BedKind.Bed, BedKind.Raised, BedKind.Pot, BedKind.Tree }.Select(Rotation.In));

    [Fact]
    public void A_plant_with_no_family_says_nothing() => Assert.Null(Says(Family.Unspecified, new(2026, 9, 1), null, Was(Family.Unspecified)));

    [Fact]
    public void What_never_took_or_is_beside_it_isnt_what_was_there_before()
    {
        // Sown, didn't come up, sown again.
        Assert.Null(Says(Family.Carrot, Out, null, Was(Family.Carrot, "Carrots", from: Out.AddDays(-29))));
        Assert.NotNull(Says(Family.Carrot, Out, null, Was(Family.Carrot, "Carrots", from: Out.AddDays(-30))));
        // Growing together, and what came after.
        Assert.Null(Says(Family.Tomato, Out.AddDays(-1), null, Was()));
    }
}
