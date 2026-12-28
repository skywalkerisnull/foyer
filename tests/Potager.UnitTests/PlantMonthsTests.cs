using Potager.Rules;

namespace Potager.UnitTests;

public class PlantMonthsTests
{
    private static readonly MonthsFor North = new(Climate.Subtropical, new(8, 3), "A northern guide", "Seedlings can go in until April."), South = new(Climate.WarmTemperate, new(9, 1), "Two southern guides", "It can be sown in March too.");

    [Fact]
    public void Months_are_a_climates_until_the_family_changes_them()
    {
        Assert.Equal(Climate.Subtropical, PlantMonths.Of(new(8, 3), Climate.Subtropical, [South], Climate.WarmTemperate));
        Assert.Null(PlantMonths.Of(new(9, 1), null, [South], Climate.WarmTemperate));
        Assert.Equal(Climate.WarmTemperate, PlantMonths.Of(new(9, 1), Climate.Subtropical, [South], Climate.WarmTemperate));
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
    public void Where_none_have_been_read_it_says_so_and_whose_these_are()
    {
        Assert.Equal("We have no months for a cool temperate climate yet: these are for the subtropics, so go by what does well near you.", PlantMonths.NoneYet(Climate.CoolTemperate, [South], [Climate.Subtropical, Climate.Subtropical]));
        Assert.Contains("these are for the subtropics and a warm temperate climate,", PlantMonths.NoneYet(Climate.Tropical, [South], [Climate.WarmTemperate, Climate.Subtropical]), StringComparison.Ordinal);
        Assert.Equal("", PlantMonths.NoneYet(Climate.WarmTemperate, [South], [Climate.Subtropical]));
        Assert.Equal("", PlantMonths.NoneYet(Climate.Subtropical, [South], [Climate.Subtropical]));
        Assert.Equal("", PlantMonths.NoneYet(Climate.Arid, [South], []));
        Assert.Equal("", PlantMonths.NoneYet(Climate.Unknown, [South], [Climate.Subtropical]));
    }

    [Fact]
    public void Months_nobody_has_a_source_for_say_so()
    {
        Assert.Equal("We couldn't check these months, so go by what does well near you.", PlantMonths.Unchecked(new(8, 3), Climate.Subtropical, [South]));
        Assert.Equal("We've found no months for it in the subtropics, so go by what does well near you.", PlantMonths.Unchecked(null, Climate.Subtropical, [South]));
        // The old ones aren't the ones that were read.
        Assert.NotEqual("", PlantMonths.Unchecked(new(8, 3), Climate.WarmTemperate, [South]));
        Assert.Equal("", PlantMonths.Unchecked(South.Window, Climate.WarmTemperate, [South]));
        Assert.Equal("", PlantMonths.Unchecked(new(8, 3), null, [South]));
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
        Assert.Equal("By the shed.", PlantMonths.Note("Seedlings can go in until May. By the shed. It can be sown again in August.", [], South with { Note = "" }, 500));
        Assert.Equal("", PlantMonths.Note("Seedlings can go in until April.", [North, South], South with { Note = "" }, 500));
    }
}
