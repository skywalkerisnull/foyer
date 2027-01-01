using System.Globalization;
using Foyer.Host.Data;
using Foyer.Host.Models;
using Foyer.Host.Notifications;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Home;

/// <summary>
/// Where choices were kept before <c>home.setting_values</c>: <c>home.settings</c>, <c>home.feature_choices</c>, <c>home.notification_choices</c> and a person's own time zone. For as long as Foyer may go back
/// a version, each change is written there too, in the same transaction. So the older version finds everything as it was left; and where the two differ as this one starts, it's the older that changed it
/// since, and that's taken up. A later release drops them and this.
/// </summary>
internal static class OldPlaces
{
    internal sealed record OldSetting(string Id, string? Value, Guid? By, DateTimeOffset? At);
    internal sealed record OldFeature(string Feature, string Subject, bool On, Guid? By, DateTimeOffset At);
    internal sealed record OldNotification(Guid Person, string Kind, bool On, int? Days, TimeOnly? Time, DateTimeOffset At);
    internal sealed record OldZone(Guid Person, string Zone);
    internal sealed record Everything(IReadOnlyList<OldSetting> Settings, IReadOnlyList<OldFeature> Features, IReadOnlyList<OldNotification> Notifications, IReadOnlyList<OldZone> Zones);

    /// <summary>A value to take up from an old place, and who said it when, where that was kept.</summary>
    internal sealed record Change(string Setting, From At, Guid? Person, string Subject, string? Value, Guid? By, DateTimeOffset? When);

    /// <summary>Whether what's chosen here has an old place to be written to as well.</summary>
    private static bool HasPlace(Setting? setting, From at) => at switch
    {
        From.Household => setting?.Key is not null,
        From.Subject => IsFeature(setting),
        From.Person => setting?.Id == HomeSettings.TimeZone.Id || NotificationSettings.KindOf(setting?.Id) is not null,
        _ => false,
    };

    private static bool IsFeature(Setting? setting) => setting is { Narrowing: true, Lowest: SettingLevel.Subject, Key: not null };

    /// <summary>What the old places say that isn't what's kept: all of it, the first time.</summary>
    public static IReadOnlyList<Change> Differences(Everything old, KeptSettings now, SettingsReader reader)
    {
        var changes = new List<Change>();
        void Compare(string setting, From at, Guid? person, string subject, string? value, Guid? by, DateTimeOffset? when)
        {
            if (now.Says(setting, at, person, subject)?.Value != value) changes.Add(new(setting, at, person, subject, value, by, when));
        }

        // Which model answers and who was agreed to aren't settings, and stay where they are.
        foreach (var s in old.Settings.Where(s => !ModelChoices.IsOne(s.Id) && s.Id != Services.ServiceChanges.GatewayFor)) Compare(s.Id, From.Household, null, "", s.Value, s.By, s.At);
        foreach (var f in old.Features) Compare(f.Feature, From.Subject, null, f.Subject, f.On ? "true" : "false", f.By, f.At);
        foreach (var z in old.Zones) Compare(HomeSettings.TimeZone.Id, From.Person, z.Person, "", z.Zone, z.Person, null);
        foreach (var n in old.Notifications)
        {
            string on = n.Kind + NotificationSettings.On, days = n.Kind + NotificationSettings.Days, time = n.Kind + NotificationSettings.Time;
            string? Mine(string id) => now.Says(id, From.Person, n.Person)?.Value;
            // The old place always says on or off, so when only the time was chosen it has what held then: that's nobody's choice.
            // (That version doesn't move the row's own time when it changes one, so what it was given is kept here.)
            if (Mine(on) is not null || (Mine(days) ?? Mine(time)) is null || (now.Row(on, From.Person, n.Person)?.SaidOn ?? (reader.Find(on) is { } setting ? OnOf(setting, now, n.Person) : null)) != n.On)
                Compare(on, From.Person, n.Person, "", n.On ? "true" : "false", n.Person, n.At);
            Compare(days, From.Person, n.Person, "", n.Days?.ToString(CultureInfo.InvariantCulture), n.Person, n.At);
            Compare(time, From.Person, n.Person, "", n.Time?.ToString("HH:mm", CultureInfo.InvariantCulture), n.Person, n.At);
        }

        // And what the older version forgot: a child who's gone, or a zone no longer chosen. It keeps a row for a setting, chosen or not, so those are above.
        var features = old.Features.Select(f => (f.Feature, f.Subject)).ToHashSet();
        var zones = old.Zones.Select(z => z.Person).ToHashSet();
        var kinds = old.Notifications.Select(n => (n.Kind, n.Person)).ToHashSet();
        foreach (var row in now.Rows.Where(r => r.Says.Value is not null && r.At is From.Subject or From.Person && HasPlace(reader.Find(r.Setting), r.At)))
        {
            var there = row.At == From.Subject ? features.Contains((row.Setting, row.Subject))
                : NotificationSettings.KindOf(row.Setting) is { } kind ? kinds.Contains((kind, row.Person!.Value)) : zones.Contains(row.Person!.Value);
            if (!there) changes.Add(new(row.Setting, row.At, row.Person, row.Subject, null, null, null));
        }

        return changes;
    }

    private static bool OnOf(Setting setting, KeptSettings now, Guid person)
    {
        var said = new Dictionary<From, Said>();
        if (now.Says(setting.Id, From.Household) is { } home) said[From.Household] = home;
        if (now.Says(setting.Id, From.Person, person) is { } own) said[From.Person] = own;
        return SettingRules.Work(setting, said).Value == "true";
    }

    public static async Task<Everything> ReadAsync(HomeDbContext db, CancellationToken ct) => new(
        await db.Set<SettingEntity>().Select(s => new OldSetting(s.Id, s.Value, s.ChangedBy, s.ChangedAt)).ToListAsync(ct),
        await db.Set<FeatureChoiceEntity>().Select(f => new OldFeature(f.Feature, f.Subject, f.On, f.ChangedBy, f.ChangedAt)).ToListAsync(ct),
        await db.NotificationChoices.Select(n => new OldNotification(n.PersonId, n.Kind, n.Enabled, n.LeadDays, n.LeadTime, n.UpdatedAt)).ToListAsync(ct),
        await db.People.Where(p => p.TimeZone != null).Select(p => new OldZone(p.Id, p.TimeZone!)).ToListAsync(ct));

    /// <summary>Writes what's now kept to where the older version looks. The new rows are already in, in the same transaction.</summary>
    public static async Task WriteAsync(HomeDbContext db, IReadOnlyCollection<KeptSetting> changed, SettingsReader reader, long version, Guid? by, DateTimeOffset at, CancellationToken ct)
    {
        var kinds = new HashSet<(string, Guid)>();
        foreach (var row in changed)
        {
            var setting = reader.Find(row.Setting);
            if (row.At == From.Household && HasPlace(setting, row.At))
            {
                await db.UpsertAsync(new SettingEntity { Id = row.Setting, Value = row.Says.Value, ChangedBy = by, ChangedAt = at }, ct, change: s => new { s.Value, s.ChangedBy, s.ChangedAt });
            }
            else if (row.At == From.Subject && row.Says.Value is null)
            {
                await db.Set<FeatureChoiceEntity>().Where(f => f.Feature == row.Setting && f.Subject == row.Subject).ExecuteDeleteAsync(ct);
            }
            else if (row.At == From.Subject && IsFeature(setting))
            {
                await db.UpsertAsync(new FeatureChoiceEntity { Feature = row.Setting, Subject = row.Subject, On = row.Says.Value == "true", ChangedBy = by, ChangedAt = at }, ct);
            }
            else if (row.At == From.Person && NotificationSettings.KindOf(row.Setting) is { } kind)
            {
                kinds.Add((kind, row.Person!.Value));
            }
            else if (row.At == From.Person && row.Setting == HomeSettings.TimeZone.Id)
            {
                await db.People.Where(p => p.Id == row.Person).ExecuteUpdateAsync(p => p.SetProperty(x => x.TimeZone, row.Says.Value), ct);
            }
        }

        // One row there for a kind, whichever of its three was changed.
        foreach (var (kind, person) in kinds)
        {
            string[] three = [kind + NotificationSettings.On, kind + NotificationSettings.Days, kind + NotificationSettings.Time];
            var rows = (await db.Set<SettingValueEntity>().Where(v => three.Contains(v.Setting) && (v.PersonId == person || v.Level == (short)From.Household)).Select(v => new { v.Setting, v.PersonId, v.Value }).ToListAsync(ct))
                .Select(v => new KeptSetting(v.Setting, v.PersonId is null ? From.Household : From.Person, v.PersonId, "", new(v.Value)));
            var now = new KeptSettings([.. rows], new Dictionary<string, Guid>());
            string? Mine(string id) => now.Says(kind + id, From.Person, person)?.Value;
            if ((Mine(NotificationSettings.On) ?? Mine(NotificationSettings.Days) ?? Mine(NotificationSettings.Time)) is null)
            {
                await db.NotificationChoices.Where(c => c.PersonId == person && c.Kind == kind).ExecuteDeleteAsync(ct);
                continue;
            }

            var said = reader.Find(kind + NotificationSettings.On) is { } on && OnOf(on, now, person);
            if (Mine(NotificationSettings.On) is null)
            {
                await db.UpsertAsync(new SettingValueEntity { Setting = kind + NotificationSettings.On, Level = (short)From.Person, PersonId = person, Version = version, SaidOn = said }, ct,
                    on: v => new { v.Setting, v.Level, v.PersonId, v.Subject }, change: v => new { v.SaidOn, v.Version });
            }

            await db.UpsertAsync(new NotificationChoiceEntity
            {
                PersonId = person, Kind = kind, Enabled = said, UpdatedAt = at,
                LeadDays = Mine(NotificationSettings.Days) is { } days ? short.Parse(days, CultureInfo.InvariantCulture) : null,
                LeadTime = Mine(NotificationSettings.Time) is { } time ? TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture) : null,
            }, ct);
        }
    }
}
