using Mise.Contracts.Recipes.V1;
using Mise.Server.Recipes;
using Mise.Server.Web;

namespace Mise.UnitTests;

/// <summary>Long waits said in a step's own words: offered, never assumed.</summary>
public class LongWaitPhrasesTests
{
    [Theory]
    [InlineData("Cover and refrigerate for 48 hours.", "2 days in the fridge")]
    [InlineData("Prove the balls in the fridge for 3 to 5 days.", "3 to 5 days in the fridge")]
    [InlineData("Prove for two to three days in the fridge.", "2 to 3 days in the fridge")]
    [InlineData("Marinate overnight.", "8 to 12 hours")]
    [InlineData("Chill for at least 4 hours, or overnight.", "4 to 12 hours in the fridge")]
    [InlineData("Leave the brine for 12-24 hours.", "12 to 24 hours")]
    [InlineData("Leave it to rise at room temperature for 18 hours.", "18 hours on the bench")]
    [InlineData("Rest in the fridge 24 hours to 3 days.", "1 to 3 days in the fridge")]
    [InlineData("Freeze for 24 hours.", "1 day in the freezer")]
    [InlineData("Pour into the tub and freeze overnight.", "8 to 12 hours in the freezer")]
    public void Said_plainly_its_offered(string step, string wait) => Assert.Equal(wait, WaitText.Length(LongWaitPhrases.In(step)!));

    [Theory]
    [InlineData("Rest for 20 minutes.")]
    [InlineData("Leave to rise for 1 hour.")]
    [InlineData("Slow cook for 8 hours.")]
    [InlineData("Bake for 10 hours, then rest.")]
    [InlineData("Leftovers keep in the fridge for 3 days.")]
    [InlineData("Store in the fridge for up to 5 days.")]
    [InlineData("Can be made up to 2 days ahead; leave in the fridge.")]
    [InlineData("Mix the flour and water.")]
    [InlineData("Leave to cool, then freeze what's left within 2 days.")]
    [InlineData("Freezes well for 60 days.")]
    [InlineData("Chill for 40 days.")]
    public void Anything_else_isnt(string step) => Assert.Null(LongWaitPhrases.In(step));

    [Fact]
    public void Whats_best_is_the_middle_and_can_be_left_that_long()
    {
        var wait = LongWaitPhrases.In("Refrigerate for 2 to 3 days.")!;
        Assert.Equal((4320, 2880, 4320, WaitPlace.Fridge), (wait.WaitMinutes, wait.ShortestMinutes, wait.LongestMinutes, wait.WaitPlace));
        Assert.Equal(600, LongWaitPhrases.In("Marinate overnight.")!.WaitMinutes);
    }
}
