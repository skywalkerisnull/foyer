namespace Mise.Server.Notifications;

/// <summary>What a cook session's own timers and heat changes are told as (<see cref="Notice.About"/>): withdrawn when they're dealt with, and all of them when the cooking's finished.</summary>
public static class CookNotices
{
    public static string About(Guid session) => $"cook:{session}";

    public static string Timer(Guid timer, DateTimeOffset end) => At($"timer:{timer}", end);

    public static string At(string which, DateTimeOffset at) => $"{which}@{at.UtcDateTime:O}";
}
