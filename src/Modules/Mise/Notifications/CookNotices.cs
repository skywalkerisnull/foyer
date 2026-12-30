namespace Mise.Server.Notifications;

/// <summary>What a planned meal's reminders are told as (<see cref="Notice.About"/>): withdrawn when it's off the plan, skipped, cooked or being cooked, and when its day or time changes.</summary>
public static class MealNotices
{
    public static string Start(Guid meal) => $"start:{meal}";

    public static string Thaw(Guid meal) => $"thaw:{meal}";

    /// <summary>Its hands-on parts on earlier days, all of them: when one's done or moved, those after it are at another time too.</summary>
    public static string Part(Guid meal) => $"part:{meal}";
}

/// <summary>What a cook session's own timers and heat changes are told as (<see cref="Notice.About"/>): withdrawn when they're dealt with, and all of them when the cooking's finished.</summary>
public static class CookNotices
{
    public static string About(Guid session) => $"cook:{session}";

    /// <summary>That it's time for the next part of one resting with no planned meal: withdrawn once anything of it is done, taken or undone.</summary>
    public static string Next(Guid session) => $"next:{session}";

    public static string Timer(Guid timer, DateTimeOffset end) => At($"timer:{timer}", end);

    public static string At(string which, DateTimeOffset at) => $"{which}@{at.UtcDateTime:O}";
}
