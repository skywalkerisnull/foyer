using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Bins.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Bins;

/// <summary>The home's bins and the days they're collected, as the API and the reminders both have them.</summary>
public sealed class BinReader(TablinumDbContext db, HomeClock clock, IPeople home, ISettings settings)
{
    public async Task<IReadOnlyList<BinEntity>> BinsAsync(CancellationToken ct) => await db.Bins.AsNoTracking().OrderBy(b => b.CreatedAt).ThenBy(b => b.Id).ToListAsync(ct);

    public async Task<HomeRule> RuleAsync(CancellationToken ct) => new(settings.Get(BinSettings.Day), BinSettings.RuleOf(settings.Get(BinSettings.Holidays)),
        BinRules.DaysOfYear(settings.Get(BinSettings.Never)).Days, (await db.BinHolidays.AsNoTracking().Select(h => h.Day).ToListAsync(ct)).ToHashSet());

    public async Task<ILookup<Guid, BinChangeEntity>> ChangesAsync(CancellationToken ct) => (await db.BinChanges.AsNoTracking().ToListAsync(ct)).ToLookup(c => c.BinId);

    public static BinPlan Plan(BinEntity bin, ILookup<Guid, BinChangeEntity> changes) => new(bin.Id, bin.Times, bin.PausedFrom, bin.PausedUntil, changes[bin.Id].ToDictionary(c => c.Planned, c => c.Day));

    /// <param name="me">Whoever is asking, to say which are theirs.</param>
    public async Task<(IReadOnlyList<BinDay> Days, IReadOnlyList<BinDayOff> Off)> DaysAsync(IReadOnlyList<BinEntity> bins, DateOnly first, DateOnly last, Guid? me, CancellationToken ct)
    {
        if (bins.Count == 0) return ([], []);
        var (rule, changes) = (await RuleAsync(ct), await ChangesAsync(ct));
        var (on, off) = BinRules.Days(bins.Select(b => Plan(b, changes)), rule, first, last);
        var said = await db.BinsOut.AsNoTracking().Where(o => o.Day >= first && o.Day <= last).ToDictionaryAsync(o => o.Day, ct);
        var turns = await db.BinTurns.AsNoTracking().OrderBy(t => t.Place).ToListAsync(ct);
        var people = await home.AllAsync(ct);
        var of = bins.ToDictionary(b => b.Id);
        return (
        [
            .. on.GroupBy(c => c.Day).Select(g =>
            {
                var its = g.Select(c => (At: c, Bin: of[c.Bin])).OrderBy(b => bins.Index().First(i => i.Item.Id == b.Bin.Id).Index).ToList();
                var turn = turns.Count == 0 ? null : people.Find(BinRules.Turn([.. turns.Select(t => t.PersonId)], turns[0].Since, g.Key));
                var done = said.GetValueOrDefault(g.Key);
                return new BinDay
                {
                    Day = g.Key.Iso(), OutOn = g.Key.AddDays(-1).Iso(), Names = Names(its.Where(b => !b.Bin.OnlyIfFull)), IfFull = Names(its.Where(b => b.Bin.OnlyIfFull)),
                    PersonId = turn?.Id.ToString() ?? "", PersonName = turn?.Name ?? "", IsMine = turn is not null && turn.Id == me,
                    Out = done is not null, OutBy = people.Find(done?.OutBy)?.Name ?? "", In = done?.InAt is not null,
                    Bins = { its.Select(b => new BinOnDay { BinId = b.Bin.Id.ToString(), Name = b.Bin.Name, Holds = b.Bin.Holds, Lid = b.Bin.Lid, Body = b.Bin.Body, Count = b.Bin.Count, OnlyIfFull = b.Bin.OnlyIfFull, GardenWaste = b.Bin.GardenWaste, MovedFrom = b.At.Planned == b.At.Day ? "" : b.At.Planned.Iso() }) },
                };
            }),
        ],
        [
            .. off.GroupBy(o => o.Planned).Select(g => new BinDayOff { Day = g.Key.Iso(), Names = BinWords.Names(g.Select(o => (of[o.Bin].Name, of[o.Bin].Count))), Asks = g.Any(o => o.Asks), ByHand = g.All(o => o.ByHand) }),
        ]);

        static string Names(IEnumerable<(Collection At, BinEntity Bin)> all) => BinWords.Names(all.Select(b => (b.Bin.Name, b.Bin.Count)));
    }

    public DateOnly Today => clock.Today;
}
