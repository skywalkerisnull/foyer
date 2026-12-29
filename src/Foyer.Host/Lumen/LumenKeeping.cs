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

    /// <summary>Nothing goes sooner than this after it was chosen, so it can be put back.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromDays(7);

    /// <summary>How many a choice would delete, when the first of it goes: whatever nobody asks anything more in by then. None when it's no shorter than now.</summary>
    public static async Task<int> WouldGoAsync(HomeDbContext db, SettingsReader settings, string chosen, DateTimeOffset now, CancellationToken ct) =>
        Days(chosen) is { } days && !(InForce(settings) <= days) ? await Older(db, days, now + Grace).CountAsync(ct) : 0;

    public static string What(int n) => n == 1 ? "conversation with Lumen" : "conversations with Lumen";
    public static string Warns(int n) => $"That would delete {n} {What(n)}, so nothing was changed.";

    /// <summary>
    /// From when what's in force may delete anything: some days after anybody last changed it, the home or whoever runs Foyer. Null when nothing is to go, or it isn't known since when.
    /// </summary>
    public static async Task<(int Days, DateTimeOffset From)?> ComingAsync(HomeDbContext db, SettingsReader settings, CancellationToken ct) =>
        InForce(settings) is { } days && await db.Set<SettingValueEntity>().AsNoTracking().Where(v => v.Setting == LumenSettings.TalksKept.Id).MaxAsync(v => v.ChangedAt, ct) is { } at ? (days, at + Grace) : null;

    /// <summary>
    /// What's said under the bell to someone of whose own some would go, until it goes: they're private, and it was one adult's choice. Null when none of theirs would, or it's been put back.
    /// </summary>
    public static async Task<AttentionItem?> TellAsync(HomeDbContext db, SettingsReader settings, Guid person, DateTimeOffset now, TimeZoneInfo zone, CancellationToken ct)
    {
        if (InForce(settings) is null || await ComingAsync(db, settings, ct) is not var (days, from) || from <= now) return null;
        return await Older(db, days, from).CountAsync(c => c.PersonId == person, ct) is > 0 and var n ? Tells(n, from, zone) : null;
    }

    internal static AttentionItem Tells(int n, DateTimeOffset from, TimeZoneInfo zone) =>
        new(n == 1 ? "An old conversation with Lumen will be deleted" : $"{n} old conversations with Lumen will be deleted",
            $"On {On(from, zone)}, unless you ask something more in {(n == 1 ? "it" : "them")}. Conversations are kept for less time now. An adult can put that back in Settings until then.", "/lumen",
            Occasion: from.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), About: "lumen-talks");

    public static string On(DateTimeOffset at, TimeZoneInfo zone) => TimeZoneInfo.ConvertTime(at, zone).ToString("dddd d MMMM", CultureInfo.GetCultureInfo("en-AU"));

    public static async Task TidyAsync(HomeDbContext db, SettingsReader settings, DateTimeOffset now, CancellationToken ct)
    {
        if (InForce(settings) is not null && await ComingAsync(db, settings, ct) is var (days, from) && from <= now) await Older(db, days, now).ExecuteDeleteAsync(ct);
    }
}
