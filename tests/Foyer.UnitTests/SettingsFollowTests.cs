using Foyer.Host.Home;

namespace Foyer.Tests;

public class SettingsFollowTests
{
    private static readonly Guid Keep = Guid.Parse("00000000-0000-0000-0000-000000000001"), Other = Guid.Parse("00000000-0000-0000-0000-000000000002"), Third = Guid.Parse("00000000-0000-0000-0000-000000000003");

    private static KeptSetting Own(string setting, Guid person, string? value) => new(setting, From.Person, person, "", new(value));
    private static KeptSetting Of(string setting, string subject, string? value) => new(setting, From.Subject, null, subject, new(value));

    [Fact]
    public void What_only_the_other_chose_is_the_kept_ones_now()
    {
        var (rows, clashes) = SettingsFollow.Between([Own("home.time_zone", Other, "Australia/Perth"), Own("home.time_zone", Third, "Asia/Tokyo")], Other, Keep);
        Assert.Equal([Own("home.time_zone", Keep, "Australia/Perth"), Own("home.time_zone", Other, null)], rows);
        Assert.Empty(clashes);
    }

    [Fact]
    public void Where_both_chose_the_kept_ones_choice_holds_and_what_was_lost_is_known()
    {
        var mine = Own("home.time_zone", Keep, "Asia/Tokyo");
        var (rows, clashes) = SettingsFollow.Between([mine, Own("home.time_zone", Other, "Australia/Perth")], Other, Keep);
        Assert.Equal([Own("home.time_zone", Other, null)], rows);
        Assert.Equal([(mine, "Australia/Perth")], clashes);
    }

    [Fact]
    public void The_same_choice_is_no_clash()
    {
        var (rows, clashes) = SettingsFollow.Between([Own("a.b", Keep, "3"), Own("a.b", Other, "3")], Other, Keep);
        Assert.Equal([Own("a.b", Other, null)], rows);
        Assert.Empty(clashes);
    }

    /// <summary>A row is left when a choice is taken back, and one that only says what an older version was told.</summary>
    [Fact]
    public void A_row_that_says_nothing_is_no_choice()
    {
        var (rows, clashes) = SettingsFollow.Between([Own("a.b", Keep, null) with { SaidOn = true }, Own("a.b", Other, "3"), Own("a.c", Keep, "1"), Own("a.c", Other, null)], Other, Keep);
        Assert.Equal([Own("a.b", Keep, "3"), Own("a.b", Other, null)], rows);
        Assert.Empty(clashes);
    }

    [Fact]
    public void What_was_chosen_for_a_child_follows_them_and_other_subjects_stay()
    {
        var (keep, other) = (Keep.ToString(), Other.ToString());
        var (rows, clashes) = SettingsFollow.Between([Of("a.solids", other, "false"), Of("a.sleep", other, "false"), Of("a.sleep", keep, "true"), Of("a.solids", "baby-7", "false")], Other, Keep);
        Assert.Equal([Of("a.solids", keep, "false"), Of("a.solids", other, null), Of("a.sleep", other, null)], rows);
        Assert.Equal([(Of("a.sleep", keep, "true"), "false")], clashes);
    }

    [Fact]
    public void The_homes_own_and_the_platforms_stay_where_they_are() =>
        Assert.Empty(SettingsFollow.Between([new("a.b", From.Household, null, "", new("3")), new("a.b", From.Platform, null, "", new(null, Most: 5))], Other, Keep).Rows);
}
