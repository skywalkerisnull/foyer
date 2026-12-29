namespace Foyer.Host.Notifications;

/// <summary>
/// The settings each kind of notification has, made from what its part lists (<see cref="NotificationKind"/>): whether it's on, and for one that comes ahead of its day, how many days before and at what time.
/// The home may set them, and each person their own, children too.
/// </summary>
internal static class NotificationSettings
{
    public const string On = ".on", Days = ".days_ahead", Time = ".at";

    /// <param name="key">"mise.start_by".</param>
    public static Setting<bool> IsOn(string key, NotificationKind kind) => Own(Setting.Flag(key + On, null, kind.Title, kind.Description, kind.DefaultOn), kind);
    public static Setting<int> DaysAhead(string key, NotificationKind kind) => Own(Setting.Number(key + Days, null, kind.Title + ": days ahead", "How many days before.", kind.Lead!.DaysBefore, 0, NotificationLead.MaxDays) with { Measure = "days" }, kind);
    public static Setting<TimeOnly> At(string key, NotificationKind kind) => Own(Setting.TimeOfDay(key + Time, null, kind.Title + ": at", "What time of day.", kind.Lead!.Time), kind);

    public static IEnumerable<Setting> Of(string key, NotificationKind kind) => kind.Lead is null ? [IsOn(key, kind)] : [IsOn(key, kind), DaysAhead(key, kind), At(key, kind)];

    /// <summary>The kind a setting is of, or null when it's some other.</summary>
    public static string? KindOf(string? id) => new[] { On, Days, Time }.FirstOrDefault(end => id?.EndsWith(end, StringComparison.Ordinal) == true) is { } its ? id![..^its.Length] : null;

    private static T Own<T>(T setting, NotificationKind kind) where T : Setting => (T)(setting with { Lowest = SettingLevel.Person, Children = true, Group = "Notifications", Feature = kind.Feature });
}
