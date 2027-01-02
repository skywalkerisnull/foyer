using Foyer.Contracts.Home.V1;
using Foyer.Host.Services;
using Foyer.Host.Data;
using Foyer.Host.Models;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;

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
    public static async Task<List<PastChange>> ReadAsync(HomeDbContext db, ModuleSet modules, ModelChoices models, Seen seen, string id, CancellationToken ct)
    {
        // What someone chose for themselves is theirs, so only the home's and what's for one of what a part looks after.
        var (all, agreements) = (seen.Of.Keys.ToList(), seen.Open.Select(ModelChoices.AgreementsOf).ToList());
        var rows = await (from c in db.Set<SettingChangeEntity>()
                          where (c.Level == (short)From.Household || c.Level == (short)From.Subject) && (id == "" || c.Setting == id) && c.Value != c.ValueBefore
                              && (all.Contains(c.Setting) || agreements.Any(a => c.Setting.StartsWith(a)))
                          orderby c.At descending, c.Id descending
                          select new { c.Setting, c.Subject, c.ValueBefore, c.Value, By = db.People.Where(p => p.Id == c.ChangedBy).Select(p => p.Name).FirstOrDefault(), c.At }).Take(Most).ToListAsync(ct);
        var changes = new List<PastChange>();
        foreach (var c in rows)
        {
            var (row, was, became) = (c.Setting, c.ValueBefore, c.Value);
            // The words an adult agreed to are kept with the yes, not in its id.
            var agreed = !seen.Of.TryGetValue(row, out var known);
            var (part, title) = agreed ? (row.Split(':')[1], "May send to " + (became ?? was)!.Split('\n')[0]) : known;
            var (before, after) = (Words(modules, models, seen.Closed, row, was), Words(modules, models, seen.Closed, row, became));
            // All that moved is closed to them.
            if (!agreed && row == ModuleSet.OrderId && before == after) continue;
            changes.Add(new()
            {
                Id = row, Part = part, Title = title, Subject = c.Subject, Was = agreed ? YesOrNo(was) : before, Became = agreed ? was is not null && became is not null ? "yes, with more uses" : YesOrNo(became) : after,
                ChangedBy = c.By ?? "", At = Timestamp.FromDateTimeOffset(c.At),
            });
        }

        return changes;
    }

    /// <summary>What whoever runs Foyer changed, for all of it. What was said before is the row before, as all of what's said is in each.</summary>
    /// <param name="settings">Those they may see.</param>
    public static async Task<List<PastChange>> RunningAsync(HomeDbContext db, IReadOnlyList<(string Part, Foyer.Setting Setting)> settings, string id, CancellationToken ct)
    {
        var known = settings.ToDictionary(s => s.Setting.Id, StringComparer.Ordinal);
        var all = known.Keys.Concat(ServiceKind.All.Select(ServiceStore.History)).ToList();
        var said = db.Set<ServerSettingChangeEntity>().Where(c => c.Level == (short)From.Platform);
        var rows = await (from c in said
                          where (id == "" || c.Setting == id) && all.Contains(c.Setting)
                          orderby c.At descending, c.Id descending
                          select new { Now = c, Before = said.Where(b => b.Setting == c.Setting && b.Id < c.Id).OrderByDescending(b => b.Id).FirstOrDefault(), By = db.People.Where(p => p.Id == c.ChangedBy).Select(p => p.Name).FirstOrDefault() })
            .Take(Most).AsNoTracking().ToListAsync(ct);
        return [.. rows.Select(r =>
        {
            // Whatever is noted of a service, no value is ever with it.
            if (ServiceKind.All.FirstOrDefault(k => ServiceStore.History(k) == r.Now.Setting) is { } kind)
            {
                return new PastChange
                {
                    Id = r.Now.Setting, Part = ModuleSet.Home, Title = kind == ServiceKind.Google ? "Google Calendar's client ID and secret" : kind.Title,
                    Became = r.Now.Value switch { null => "Removed", "set" => "Set", "secret" => "Secret changed", "kept" => "Copied from the server's files", _ => "Changed" }, ChangedBy = r.By ?? "", At = Timestamp.FromDateTimeOffset(r.Now.At),
                };
            }

            var (part, setting) = known[r.Now.Setting];
            return new PastChange
            {
                Id = setting.Id, Part = part, Title = setting.Title, Was = SettingWords.Of(setting, SaidIn(r.Before)), Became = SettingWords.Of(setting, SaidIn(r.Now)), ChangedBy = r.By ?? "", At = Timestamp.FromDateTimeOffset(r.Now.At),
            };
        })];

        static Said SaidIn(ServerSettingChangeEntity? c) => c is null ? new() : new(c.Value, c.Least, c.Most, c.Choices, c.Locked);
    }

    private static string YesOrNo(string? value) => value is null ? "no" : "yes";

    private static string Words(ModuleSet modules, ModelChoices models, IReadOnlySet<string> closed, string id, string? value) =>
        value is null ? "" : modules.Settings.FirstOrDefault(s => s.Setting.Id == id).Setting is { } setting ? SettingWords.Of(setting, OrderSeen.Value(setting, closed, value))
        // One that's no longer offered has only the name the gateway knew it by.
        : ModelChoices.IsOne(id) ? models.Offered.FirstOrDefault(m => m.Alias == value)?.Title is { Length: > 0 } title ? title : value : value;
}
