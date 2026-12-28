using System.Globalization;
using Foyer.Host.Models;
using Foyer.Host.Notifications;
using Npgsql;
using NpgsqlTypes;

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
        foreach (var s in old.Settings.Where(s => !ModelChoices.IsOne(s.Id))) Compare(s.Id, From.Household, null, "", s.Value, s.By, s.At);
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

    /// <summary>Marks the old places as they are, in one column: another, and somebody changed something there.</summary>
    public const string Mark = """
        md5(concat(
            (SELECT string_agg(concat(id, '=' || value), ',' ORDER BY id) FROM home.settings), '/',
            (SELECT string_agg(concat_ws('=', feature, subject, on_), ',' ORDER BY feature, subject) FROM home.feature_choices), '/',
            (SELECT string_agg(concat(person_id, kind, enabled, '=' || lead_days, '=' || lead_time), ',' ORDER BY person_id, kind) FROM home.notification_choices), '/',
            (SELECT string_agg(concat(id, time_zone), ',' ORDER BY id) FROM home.people WHERE time_zone IS NOT NULL)))
        """;

    public static async Task<Everything> ReadAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, value, changed_by, changed_at FROM home.settings;
            SELECT feature, subject, on_, changed_by, changed_at FROM home.feature_choices;
            SELECT person_id, kind, enabled, lead_days, lead_time, updated_at FROM home.notification_choices;
            SELECT id, time_zone FROM home.people WHERE time_zone IS NOT NULL
            """, connection, transaction);
        await using var read = await command.ExecuteReaderAsync(ct);
        var (settings, features, notifications, zones) = (new List<OldSetting>(), new List<OldFeature>(), new List<OldNotification>(), new List<OldZone>());
        while (await read.ReadAsync(ct)) settings.Add(new(read.GetString(0), read.IsDBNull(1) ? null : read.GetString(1), read.IsDBNull(2) ? null : read.GetGuid(2), read.IsDBNull(3) ? null : read.GetFieldValue<DateTimeOffset>(3)));
        await read.NextResultAsync(ct);
        while (await read.ReadAsync(ct)) features.Add(new(read.GetString(0), read.GetString(1), read.GetBoolean(2), read.IsDBNull(3) ? null : read.GetGuid(3), read.GetFieldValue<DateTimeOffset>(4)));
        await read.NextResultAsync(ct);
        while (await read.ReadAsync(ct)) notifications.Add(new(read.GetGuid(0), read.GetString(1), read.GetBoolean(2), read.IsDBNull(3) ? null : read.GetInt16(3), read.IsDBNull(4) ? null : read.GetFieldValue<TimeOnly>(4), read.GetFieldValue<DateTimeOffset>(5)));
        await read.NextResultAsync(ct);
        while (await read.ReadAsync(ct)) zones.Add(new(read.GetGuid(0), read.GetString(1)));
        return new(settings, features, notifications, zones);
    }

    /// <summary>Writes what's now kept to where the older version looks. The new rows are already in, in the same transaction.</summary>
    public static async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyCollection<KeptSetting> changed, SettingsReader reader, long version, Guid? by, DateTimeOffset at, CancellationToken ct)
    {
        var kinds = new HashSet<(string, Guid)>();
        foreach (var row in changed)
        {
            var setting = reader.Find(row.Setting);
            if (row.At == From.Household && HasPlace(setting, row.At))
            {
                await RunAsync("INSERT INTO home.settings (id, value, changed_by, changed_at) VALUES ($1, $2, $3, $4) ON CONFLICT (id) DO UPDATE SET value = excluded.value, changed_by = excluded.changed_by, changed_at = excluded.changed_at", row.Setting, Text(row.Says.Value), Who(by), at);
            }
            else if (row.At == From.Subject && row.Says.Value is null)
            {
                await RunAsync("DELETE FROM home.feature_choices WHERE feature = $1 AND subject = $2", row.Setting, row.Subject);
            }
            else if (row.At == From.Subject && IsFeature(setting))
            {
                await RunAsync("INSERT INTO home.feature_choices (feature, subject, on_, changed_by, changed_at) VALUES ($1, $2, $3, $4, $5) ON CONFLICT (feature, subject) DO UPDATE SET on_ = excluded.on_, changed_by = excluded.changed_by, changed_at = excluded.changed_at",
                    row.Setting, row.Subject, row.Says.Value == "true", Who(by), at);
            }
            else if (row.At == From.Person && NotificationSettings.KindOf(row.Setting) is { } kind)
            {
                kinds.Add((kind, row.Person!.Value));
            }
            else if (row.At == From.Person && row.Setting == HomeSettings.TimeZone.Id)
            {
                await RunAsync("UPDATE home.people SET time_zone = $2 WHERE id = $1", row.Person!.Value, Text(row.Says.Value));
            }
        }

        // One row there for a kind, whichever of its three was changed.
        foreach (var (kind, person) in kinds)
        {
            await using var command = new NpgsqlCommand("SELECT setting, person_id, value FROM home.setting_values WHERE setting = ANY($1) AND (person_id = $2 OR level = $3)", connection, transaction);
            foreach (var value in new object[] { new[] { kind + NotificationSettings.On, kind + NotificationSettings.Days, kind + NotificationSettings.Time }, person, (short)From.Household }) command.Parameters.Add(new() { Value = value });
            var rows = new List<KeptSetting>();
            await using (var read = await command.ExecuteReaderAsync(ct))
            {
                while (await read.ReadAsync(ct)) rows.Add(new(read.GetString(0), read.IsDBNull(1) ? From.Household : From.Person, read.IsDBNull(1) ? null : read.GetGuid(1), "", new(read.IsDBNull(2) ? null : read.GetString(2))));
            }

            var now = new KeptSettings(rows, new Dictionary<string, Guid>());
            string? Mine(string id) => now.Says(kind + id, From.Person, person)?.Value;
            if ((Mine(NotificationSettings.On) ?? Mine(NotificationSettings.Days) ?? Mine(NotificationSettings.Time)) is null)
            {
                await RunAsync("DELETE FROM home.notification_choices WHERE person_id = $1 AND kind = $2", person, kind);
                continue;
            }

            var said = reader.Find(kind + NotificationSettings.On) is { } on && OnOf(on, now, person);
            if (Mine(NotificationSettings.On) is null)
            {
                await RunAsync("INSERT INTO home.setting_values (setting, level, person_id, subject, locked, version, said_on) VALUES ($1, $2, $3, '', false, $4, $5) ON CONFLICT (setting, level, person_id, subject) DO UPDATE SET said_on = excluded.said_on, version = excluded.version",
                    kind + NotificationSettings.On, (short)From.Person, person, version, said);
            }

            await RunAsync("INSERT INTO home.notification_choices (person_id, kind, enabled, lead_days, lead_time, updated_at) VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT (person_id, kind) DO UPDATE SET enabled = excluded.enabled, lead_days = excluded.lead_days, lead_time = excluded.lead_time, updated_at = excluded.updated_at",
                person, kind, said,
                (Mine(NotificationSettings.Days) is { } days ? short.Parse(days, CultureInfo.InvariantCulture) : (object)DBNull.Value, NpgsqlDbType.Smallint),
                (Mine(NotificationSettings.Time) is { } time ? TimeOnly.ParseExact(time, "HH:mm", CultureInfo.InvariantCulture) : (object)DBNull.Value, NpgsqlDbType.Time), at);
        }

        static (object, NpgsqlDbType) Text(string? value) => (value ?? (object)DBNull.Value, NpgsqlDbType.Text);
        static (object, NpgsqlDbType) Who(Guid? by) => (by ?? (object)DBNull.Value, NpgsqlDbType.Uuid);

        async Task RunAsync(string sql, params object[] with)
        {
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var value in with) command.Parameters.Add(value is ValueTuple<object, NpgsqlDbType> typed ? new() { Value = typed.Item1, NpgsqlDbType = typed.Item2 } : new() { Value = value });
            await command.ExecuteNonQueryAsync(ct);
        }
    }
}
