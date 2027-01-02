using Foyer.Host.Data;
using Foyer.Host.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>What one person had chosen, and what was chosen for them as one of a part's children, when it becomes another's.</summary>
internal static class SettingsFollow
{
    /// <summary>
    /// What's to be kept: the second takes what they hadn't chosen themselves, and nothing is left with the first. Where both chose, the second's holds; those are the clashes, with what the first had
    /// chosen. The home's own choices aren't touched, nor is what a part keeps by an id of its own, which a child has still.
    /// </summary>
    public static (IReadOnlyList<KeptSetting> Rows, IReadOnlyList<(KeptSetting Kept, string? Lost)> Clashes) Between(IReadOnlyCollection<KeptSetting> kept, Guid from, Guid to)
    {
        var (rows, clashes) = (new List<KeptSetting>(), new List<(KeptSetting, string?)>());
        foreach (var row in kept.Where(r => !r.Says.IsNothing))
        {
            KeptSetting? theirs = row.At switch
            {
                From.Person when row.Person == from => row with { Person = to },
                From.Subject when row.Subject == from.ToString() => row with { Subject = to.ToString() },
                _ => null,
            };
            if (theirs is null) continue;
            var own = kept.FirstOrDefault(r => r.Key == theirs.Key && !r.Says.IsNothing);
            if (own is null) rows.Add(theirs);
            else if (own.Says != row.Says) clashes.Add((own, row.Says.Value));
            rows.Add(row with { Says = new(), SaidOn = null });
        }

        return (rows, clashes);
    }
}

internal sealed partial class HouseholdSettings
{
    /// <summary>Besides what was chosen for a person, where it's kept who changed something. <see cref="FollowAsync"/> sees to these too.</summary>
    internal static readonly IReadOnlyList<Type> ChangedBy = [typeof(SettingEntity), typeof(FeatureChoiceEntity)];

    /// <summary>
    /// Takes the settings' turn in a caller's own transaction, before it locks anybody's row: whoever changes a setting takes this first and the person after, so the other way round each could wait for the
    /// other. What an older version was told is taken up, as before any change.
    /// </summary>
    /// <returns>The version its changes have.</returns>
    public async Task<long> HoldAsync(HomeDbContext db, CancellationToken ct)
    {
        var version = await NextAsync(db, ct);
        await TakeUpOldAsync(db, new(await RowsAsync(db, _ => true, ct), new Dictionary<string, Guid>()), version, ct);
        return version;
    }

    /// <summary>Makes one person's choices, and what was chosen for them, another's, with their history (<see cref="SettingsFollow"/>). Say <see cref="FollowedAsync"/> once it's saved.</summary>
    /// <param name="version">From <see cref="HoldAsync"/>, in the same transaction.</param>
    /// <param name="same">The first is about to go, being the second: what they changed for others was changed by the second.</param>
    /// <param name="by">Who says so.</param>
    public async Task FollowAsync(HomeDbContext db, long version, Guid from, Guid to, bool same, Guid by, CancellationToken ct)
    {
        var (at, was, now) = (clock.GetUtcNow(), from.ToString(), to.ToString());
        // Only what a part looks after has a subject.
        var said = await db.Set<SettingValueEntity>().AsNoTracking().Where(v => v.PersonId == from || v.Subject == was).ToDictionaryAsync(v => (v.Setting, (From)v.Level), v => (v.ChangedBy, v.ChangedAt), ct);
        var (rows, clashes) = SettingsFollow.Between(await RowsAsync(db, v => v.PersonId == from || v.PersonId == to || v.Subject == was || v.Subject == now, ct), from, to);
        foreach (var row in rows)
        {
            // It was said when it was said, by whom it was.
            var (who, when) = row.Says.IsNothing ? (by, at) : said[(row.Setting, row.At)];
            await KeepAsync(db, row, version, who == from ? to : who, when, ct);
        }

        var changes = db.Set<SettingChangeEntity>();
        await changes.Where(c => c.PersonId == from).ExecuteUpdateAsync(c => c.SetProperty(x => x.PersonId, to), ct);
        await changes.Where(c => c.Subject == was).ExecuteUpdateAsync(c => c.SetProperty(x => x.Subject, now), ct);
        // The history has both now, so it ends with what holds.
        foreach (var (kept, lost) in clashes) await NoteAsync(db, kept, lost, by, at, ct);
        if (same)
        {
            await changes.Where(c => c.ChangedBy == from).ExecuteUpdateAsync(c => c.SetProperty(x => x.ChangedBy, to), ct);
            await db.Set<SettingValueEntity>().Where(v => v.ChangedBy == from).ExecuteUpdateAsync(v => v.SetProperty(x => x.ChangedBy, to), ct);
            await db.Set<SettingEntity>().Where(s => s.ChangedBy == from).ExecuteUpdateAsync(s => s.SetProperty(x => x.ChangedBy, to), ct);
            await db.Set<FeatureChoiceEntity>().Where(f => f.ChangedBy == from).ExecuteUpdateAsync(f => f.SetProperty(x => x.ChangedBy, to), ct);
        }
        else
        {
            await changes.Where(c => c.PersonId == to && c.ChangedBy == from).ExecuteUpdateAsync(c => c.SetProperty(x => x.ChangedBy, to), ct);
        }

        await OldPlaces.WriteAsync(db, rows, reader, version, by, at, ct);
    }

    /// <summary>What someone was to be told of is private to whoever chose it: none is left as somebody else takes the place.</summary>
    /// <param name="version">From <see cref="HoldAsync"/>, in the same transaction.</param>
    public async Task ForgetNoticesOfAsync(HomeDbContext db, long version, Guid person, CancellationToken ct)
    {
        var at = clock.GetUtcNow();
        var gone = (await RowsAsync(db, v => v.Level == (short)From.Person && v.PersonId == person, ct))
            .Where(r => NotificationSettings.KindOf(r.Setting) is not null).Select(r => r with { Says = new(), SaidOn = null }).ToList();
        foreach (var row in gone) await KeepAsync(db, row, version, null, at, ct);
        await OldPlaces.WriteAsync(db, gone, reader, version, null, at, ct);
    }

    /// <summary>It's saved: in use here at once, and in the other containers in a moment.</summary>
    public Task FollowedAsync() => AfterwardsAsync([]);
}
