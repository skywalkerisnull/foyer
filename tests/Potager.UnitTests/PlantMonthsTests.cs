using Potager.Rules;

namespace Potager.UnitTests;

public class PlantMonthsTests
{
    private static readonly MonthsFor North = new(Climate.Subtropical, new(8, 3), "A northern guide", "Seedlings can go in until April."), South = new(Climate.WarmTemperate, new(9, 1), "Two southern guides", "It can be sown in March too.");

    [Fact]
    public void Months_are_a_climates_until_the_family_changes_them()
    {
        Assert.Equal(Climate.Subtropical, PlantMonths.Of(new(8, 3), [North, South], Climate.WarmTemperate));
        Assert.Null(PlantMonths.Of(new(8, 2), [North, South], Climate.WarmTemperate));
        Assert.Null(PlantMonths.Of(null, [North, South], Climate.WarmTemperate));
        Assert.Equal(Climate.WarmTemperate, PlantMonths.Of(new(8, 3), [North, South with { Window = new(8, 3) }], Climate.WarmTemperate));
    }

    [Fact]
    public void Theres_nothing_to_offer_when_theyre_right_or_nobody_has_said()
    {
        Assert.Equal(South, PlantMonths.Instead(new(8, 3), [North, South], Climate.WarmTemperate));
        Assert.Null(PlantMonths.Instead(new(9, 1), [North, South], Climate.WarmTemperate));
        Assert.Null(PlantMonths.Instead(new(8, 3), [North, South], Climate.CoolTemperate));
        Assert.Null(PlantMonths.Instead(new(8, 3), [North, South], Climate.Unknown));
    }

    [Fact]
    public void The_source_says_which_figures_are_whose()
    {
        var once = PlantMonths.Source("A northern guide", South, 200);
        Assert.Equal("Months: Two southern guides. Other figures: A northern guide", once);
        Assert.Equal("Months: A northern guide. Other figures: A northern guide", PlantMonths.Source(once, North, 200));
        Assert.Equal("Months: Two southern guides", PlantMonths.Source("", South, 200));
        Assert.Equal(200, PlantMonths.Source(new string('x', 200), South, 200).Length);
    }

    [Fact]
    public void What_the_note_said_of_other_months_goes_and_the_familys_words_stay()
    {
        Assert.Equal("Climbing ones. By the shed. It can be sown in March too.", PlantMonths.Note("Climbing ones. Seedlings can go in until April. By the shed.", [North, South], South, 500));
        Assert.Equal("", PlantMonths.Note("Seedlings can go in until April.", [North, South], South with { Note = "" }, 500));
    }
}
