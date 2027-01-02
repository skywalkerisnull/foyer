namespace Foyer;

/// <summary>What whoever runs Foyer says of the database, for every part: read where each question is asked.</summary>
public static class DatabaseSettings
{
    /// <summary>
    /// Said to PostgreSQL itself, in front of each question (<see cref="SaysTheHome"/>). Who asks gives up too, after 15 seconds: this also ends what nobody waits for any more, and can be less.
    /// What has a longer time of its own, as somebody thought about it, keeps that.
    /// </summary>
    public static Setting<int> QuestionLongest { get; } = Setting.Number("home.question_longest", "Home:QuestionLongest", "Longest a question to the database may take", "Then it's stopped, and the page says that something went wrong. At 0, nothing stops it there.", 0, 0, 120)
        with { Highest = SettingLevel.Platform, Lowest = SettingLevel.Platform, Group = "Limits for each home", Measure = "seconds", NoneIsOff = true, Risky = true };
}
