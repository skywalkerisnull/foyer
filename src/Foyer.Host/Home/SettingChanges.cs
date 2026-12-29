using Foyer.Contracts.Home.V1;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Npgsql;

namespace Foyer.Host.Home;

/// <summary>
/// The household's own history (<c>home.setting_changes</c>) in words. Besides settings and features it has which parts are on and for whom, which model answers and who was agreed to: none of those is a setting, and
/// their rows are called <c>home.part:</c>, <c>home.model:</c> and <c>home.agreed:</c> and then what they're of.
/// </summary>
internal static class SettingChanges
{
    public const string OfPart = "home.part:";
    public const int Most = 100;

    /// <summary>What an adult may see the changes of, by id, and what each is called. A recipient's are by the part before it.</summary>
    internal sealed record Seen(IReadOnlyDictionary<string, (string Part, string Title)> Of, IReadOnlyList<string> Open, IReadOnlySet<string> Closed);

    /// <param name="closed">The parts that aren't open to them. That one is there and on is no secret: the page lists it.</param>
    /// <param name="settings">The settings they'd be shown.</param>
    public static Seen Theirs(ModuleSet modules, IReadOnlySet<string> closed, IReadOnlyList<(string Part, Foyer.Setting Setting)> settings)
    {
        var seen = settings.ToDictionary(s => s.Setting.Id, s => (s.Part, s.Setting.Title), StringComparer.Ordinal);
        var installed = modules.Known.Where(m => modules.IsInstalled(m.Id)).ToList();
        foreach (var part in installed) seen[OfPart + part.Id] = (part.Id, part.Name);
        var open = installed.Where(p => !closed.Contains(p.Id)).ToList();
        seen[ModelChoices.RowOf(ModelChoices.Home)] = (ModuleSet.Home, "Which model answers");
        foreach (var part in open) seen[ModelChoices.RowOf(part.Id)] = (part.Id, "Which model answers");
        foreach (var use in modules.ModelUses.Where(u => open.Any(p => p.Id == ModuleSet.PartOf(u)))) seen[ModelChoices.RowOf(use.Id)] = (ModuleSet.PartOf(use), $"Which model answers: {use.Title}");
        return new(seen, [.. open.Select(p => p.Id)], closed);
    }

    /// <param name="id">One's alone, or empty for them all.</param>
    /// <returns>With each subject's id where its name goes.</returns>
    public static async Task<List<PastChange>> ReadAsync(NpgsqlDataSource data, ModuleSet modules, ModelChoices models, Seen seen, string id, CancellationToken ct)
    {
        // What someone chose for themselves is theirs, so only the home's and what's for one of what a part looks after.
        await using var command = data.CreateCommand("""
            SELECT c.setting, c.subject, c.value_before, c.value, p.name, c.at FROM home.setting_changes c LEFT JOIN home.people p ON p.id = c.changed_by
            WHERE c.level = ANY($1) AND ($2 = '' OR c.setting = $2) AND (c.setting = ANY($3) OR starts_with(c.setting, 'home.agreed:') AND split_part(c.setting, ':', 2) = ANY($4))
                AND c.value IS DISTINCT FROM c.value_before
            ORDER BY c.at DESC, c.id DESC LIMIT $5
            """);
        foreach (var value in new object[] { new[] { (short)From.Household, (short)From.Subject }, id, seen.Of.Keys.ToArray(), seen.Open.ToArray(), Most }) command.Parameters.Add(new() { Value = value });
        var changes = new List<PastChange>();
        await using var read = await command.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct))
        {
            var (row, was, became) = (read.GetString(0), read.IsDBNull(2) ? null : read.GetString(2), read.IsDBNull(3) ? null : read.GetString(3));
            // The words an adult agreed to are kept with the yes, not in its id.
            var agreed = !seen.Of.TryGetValue(row, out var known);
            var (part, title) = agreed ? (row.Split(':')[1], "May send to " + (became ?? was)!.Split('\n')[0]) : known;
            var (before, after) = (Words(modules, models, seen.Closed, row, was), Words(modules, models, seen.Closed, row, became));
            // All that moved is closed to them.
            if (!agreed && row == ModuleSet.OrderId && before == after) continue;
            changes.Add(new()
            {
                Id = row, Part = part, Title = title, Subject = read.GetString(1), Was = agreed ? YesOrNo(was) : before, Became = agreed ? was is not null && became is not null ? "yes, with more uses" : YesOrNo(became) : after,
                ChangedBy = read.IsDBNull(4) ? "" : read.GetString(4), At = Timestamp.FromDateTimeOffset(read.GetFieldValue<DateTimeOffset>(5)),
            });
        }

        return changes;
    }

    /// <summary>What whoever runs Foyer changed, for all of it. What was said before is the row before, as all of what's said is in each.</summary>
    /// <param name="settings">Those they may see.</param>
    public static async Task<List<PastChange>> RunningAsync(NpgsqlDataSource data, IReadOnlyList<(string Part, Foyer.Setting Setting)> settings, string id, CancellationToken ct)
    {
        var known = settings.ToDictionary(s => s.Setting.Id, StringComparer.Ordinal);
        await using var command = data.CreateCommand("""
            SELECT c.setting, c.value, c.least, c.most, c.choices, c.locked, c.old_value, c.old_least, c.old_most, c.old_choices, coalesce(c.old_locked, false), p.name, c.at FROM (
                SELECT *, lag(value) OVER w AS old_value, lag(least) OVER w AS old_least, lag(most) OVER w AS old_most, lag(choices) OVER w AS old_choices, lag(locked) OVER w AS old_locked
                FROM home.setting_changes WHERE level = $1 AND ($2 = '' OR setting = $2) AND setting = ANY($3) WINDOW w AS (PARTITION BY setting ORDER BY id)) c
            LEFT JOIN home.people p ON p.id = c.changed_by ORDER BY c.at DESC, c.id DESC LIMIT $4
            """);
        foreach (var value in new object[] { (short)From.Platform, id, known.Keys.ToArray(), Most }) command.Parameters.Add(new() { Value = value });
        var changes = new List<PastChange>();
        await using var read = await command.ExecuteReaderAsync(ct);
        Said At(int first) => new(read.IsDBNull(first) ? null : read.GetString(first), read.IsDBNull(first + 1) ? null : read.GetInt32(first + 1), read.IsDBNull(first + 2) ? null : read.GetInt32(first + 2),
            read.IsDBNull(first + 3) ? null : read.GetFieldValue<string[]>(first + 3), read.GetBoolean(first + 4));
        while (await read.ReadAsync(ct))
        {
            var (part, setting) = known[read.GetString(0)];
            changes.Add(new() { Id = setting.Id, Part = part, Title = setting.Title, Was = SettingWords.Of(setting, At(6)), Became = SettingWords.Of(setting, At(1)), ChangedBy = read.IsDBNull(11) ? "" : read.GetString(11), At = Timestamp.FromDateTimeOffset(read.GetFieldValue<DateTimeOffset>(12)) });
        }

        return changes;
    }

    private static string YesOrNo(string? value) => value is null ? "no" : "yes";

    private static string Words(ModuleSet modules, ModelChoices models, IReadOnlySet<string> closed, string id, string? value) =>
        value is null ? "" : modules.Settings.FirstOrDefault(s => s.Setting.Id == id).Setting is { } setting ? SettingWords.Of(setting, OrderSeen.Value(setting, closed, value))
        // One that's no longer offered has only the name the gateway knew it by.
        : ModelChoices.IsOne(id) ? models.Offered.FirstOrDefault(m => m.Alias == value)?.Title is { Length: > 0 } title ? title : value : value;
}
