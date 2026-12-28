using System.Globalization;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Lumen;

/// <summary>Deletes conversations nobody has asked anything in for as long as the home keeps them (<see cref="LumenSettings.TalksKept"/>).</summary>
internal static class LumenKeeping
{
    /// <summary>Null is for good.</summary>
    public static int? Days(string kept) => int.TryParse(kept, NumberStyles.None, CultureInfo.InvariantCulture, out var days) ? days : null;

    /// <summary>
    /// How long, or null when nothing is to go. Only what an adult here chose ever deletes: not what's fixed by whoever runs Foyer, unless it's longer, nor anything while what's chosen is ignored.
    /// </summary>
    public static int? InForce(SettingsReader settings) =>
        Days(settings.Get(LumenSettings.TalksKept)) is { } now && settings.Kept.Says(LumenSettings.TalksKept.Id, From.Household)?.Value is { } chosen && Days(chosen) is { } theirs ? Math.Max(now, theirs) : null;

    public static IQueryable<LumenConversationEntity> Older(HomeDbContext db, int days, DateTimeOffset now)
    {
        var before = now.AddDays(-days);
        return db.LumenConversations.Where(c => c.AskedAt < before);
    }

    /// <summary>How many a choice would delete at once. None when it's no shorter than now.</summary>
    public static async Task<int> WouldGoAsync(HomeDbContext db, SettingsReader settings, string chosen, DateTimeOffset now, CancellationToken ct) =>
        Days(chosen) is { } days && !(InForce(settings) <= days) ? await Older(db, days, now).CountAsync(ct) : 0;

    public static string What(int n) => n == 1 ? "conversation with Lumen" : "conversations with Lumen";
    public static string Warns(int n) => $"That would delete {n} {What(n)}, so nothing was changed.";

    public static async Task TidyAsync(HomeDbContext db, SettingsReader settings, DateTimeOffset now, CancellationToken ct)
    {
        if (InForce(settings) is { } days) await Older(db, days, now).ExecuteDeleteAsync(ct);
    }
}
