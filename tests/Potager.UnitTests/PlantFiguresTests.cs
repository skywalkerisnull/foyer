using Potager.Rules;

namespace Potager.UnitTests;

public class PlantFiguresTests
{
    private const string Now = "Two extensions";
    private static readonly FiguresOf Known = new(new(60, 70), new(15, 30), Now);

    [Fact]
    public void Only_what_nobody_changed_is_offered_another()
    {
        Assert.Equal((new Span(60, 70), new Span(15, 30)), PlantFigures.Instead(new(60, 90), true, new(10, 20), true, Known));
        Assert.Equal((new Span(60, 70), null), PlantFigures.Instead(new(60, 90), true, new(10, 20), false, Known));
        Assert.Null(PlantFigures.Instead(new(60, 90), false, new(10, 20), false, Known));
        Assert.Null(PlantFigures.Instead(new(60, 70), true, new(15, 30), true, Known));
        Assert.Null(PlantFigures.Instead(new(60, 90), true, new(10, 20), true, null));
    }

    [Fact]
    public void One_with_no_source_would_be_left_empty() =>
        Assert.Equal((new Span(null, null), null), PlantFigures.Instead(new(60, 90), true, new(30, null), true, new(default, new(30, null), Now)));

    [Theory]
    [InlineData("Gardenate, sub-tropical Australia", "Two extensions")]
    [InlineData("Health and Wellbeing Queensland, school veggie gardens factsheet, and Gardenate, sub-tropical Australia", "Months: Health and Wellbeing Queensland, school veggie gardens factsheet. Other figures: Two extensions")]
    [InlineData("Months: Two southern guides. Other figures: Gardenate, sub-tropical Australia", "Months: Two southern guides. Other figures: Two extensions")]
    [InlineData("Grandad", "Grandad")]
    [InlineData("", "Two extensions")]
    public void The_months_keep_their_source_and_the_familys_words_stay(string before, string after) => Assert.Equal(after, PlantFigures.Source(before, Now, 200));
}
