using System.Globalization;
using System.Text.RegularExpressions;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Tablinum.Contracts.Bins.V1;
using Tablinum.Data;
using Tablinum.Infrastructure;

namespace Tablinum.Bins;

[Authorize(Policy = Policies.Member)]
public sealed partial class BinGrpcService(TablinumDbContext db, BinReader reader, HomeClock clock, IPeople home, ISettings settings) : BinService.BinServiceBase
{
    private const int Most = 20, MostDates = 60, MostDays = 100, MostLines = 12;
    /// <summary>How far ahead the next day is looked for.</summary>
    private const int Ahead = 183;

    public override async Task<ListBinsResponse> ListBins(ListBinsRequest request, ServerCallContext context)
    {
        var bins = await reader.BinsAsync(context.CancellationToken);
        return new() { Bins = { await SayAsync(bins, context.CancellationToken) } };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<CreateBinResponse> CreateBin(CreateBinRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var bin = new BinEntity { Id = Checks.Own("id", request.Bin?.Id ?? ""), CreatedAt = clock.Now };
        Apply(bin, request.Bin);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.InTurnAsync(bin.Id, ct);
        if (await db.Bins.AnyAsync(b => b.Id == bin.Id, ct)) throw Checks.Invalid("id", Checks.Saved);
        if (await db.Bins.CountAsync(ct) >= Most) throw Checks.Invalid("name", $"There are {Most} bins already. Remove one first.");
        db.Bins.Add(bin);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Bin = (await SayAsync([bin], ct))[0] };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<UpdateBinResponse> UpdateBin(UpdateBinRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var bin = await LockAsync(request.Bin?.Id, ct);
        Checks.Unchanged(request.Bin!.Revision, bin.Revision);
        Apply(bin, request.Bin);
        bin.Revision++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Bin = (await SayAsync([bin], ct))[0] };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<DeleteBinResponse> DeleteBin(DeleteBinRequest request, ServerCallContext context)
    {
        var id = Checks.Known(request.Id, "Bin");
        return await db.Bins.Where(b => b.Id == id).ExecuteDeleteAsync(context.CancellationToken) > 0 ? new() : throw Checks.NotFound("Bin");
    }

    [OnlyReads("Works it out, and keeps nothing.")]
    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<PreviewBinsResponse> PreviewBins(PreviewBinsRequest request, ServerCallContext context)
    {
        if (request.Bins.Count > Most) throw Checks.Invalid("bins", $"Use {Most} bins or fewer.");
        var check = new Checks();
        var weeks = request.Weeks == 0 ? 6 : check.Number("weeks", request.Weeks, 1, 12);
        check.Done();
        var ct = context.CancellationToken;
        var paused = await db.Bins.AsNoTracking().ToDictionaryAsync(b => b.Id, ct);
        var bins = request.Bins.Select(said =>
        {
            var bin = new BinEntity { Id = Checks.Own("id", said.Id) };
            // Its pause is changed elsewhere, and still counts here.
            if (paused.GetValueOrDefault(bin.Id) is { } was) (bin.PausedFrom, bin.PausedUntil) = (was.PausedFrom, was.PausedUntil);
            Apply(bin, said);
            return bin;
        }).DistinctBy(b => b.Id).ToList();
        var (first, last) = (clock.Today, BinRules.WeekOf(clock.Today).AddDays(weeks * 7 - 1));
        var (days, off) = await reader.DaysAsync(bins, first, last, null, ct);
        return new() { Days = { days }, Off = { off }, FirstDay = first.Iso(), LastDay = last.Iso() };
    }

    public override async Task<ListBinDaysResponse> ListBinDays(ListBinDaysRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var first = check.Date("firstDay", request.FirstDay) ?? clock.Today;
        var last = check.Date("lastDay", request.LastDay) ?? first.AddDays(21);
        if (last < first || last.DayNumber - first.DayNumber >= MostDays) check.Wrong("lastDay", $"Give a day from the first on, {MostDays} days at most.");
        check.Done();
        var ct = context.CancellationToken;
        var (days, off) = await reader.DaysAsync(await reader.BinsAsync(ct), first, last, (await home.MeAsync(context.GetHttpContext().User, ct))?.Id, ct);
        return new() { Days = { days }, Off = { off }, Today = clock.Today.Iso(), NotDays = { BinRules.DaysOfYear(settings.Get(BinSettings.Never)).Not } };
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<MoveBinDayResponse> MoveBinDay(MoveBinDayRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var check = new Checks();
        var from = check.Date("day", request.Day);
        if (from is null) check.Wrong("day", "Which day?");
        var to = check.Date("toDay", request.ToDay);
        if (from is not null && to is not null && (to == from || Math.Abs(to.Value.DayNumber - from.Value.DayNumber) > BinRules.MostMoved)) check.Wrong("toDay", $"Choose another day, at most {BinRules.MostMoved} days away.");
        var only = check.Id("binId", request.BinId, "There's no such bin.");
        check.Done();
        var day = from!.Value;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.InTurnAsync(Guid.Empty, ct);
        var changes = await reader.ChangesAsync(ct);
        var last = request.RestOfWeek ? BinRules.WeekOf(day).AddDays(6) : day;
        var (on, off) = BinRules.Days((await reader.BinsAsync(ct)).Where(b => only is null || b.Id == only).Select(b => BinReader.Plan(b, changes)), await reader.RuleAsync(ct), day, last);
        var moves = on.Select(c => (c.Bin, c.Planned, c.Day)).Concat(off.Select(o => (o.Bin, o.Planned, Day: o.Planned))).DistinctBy(m => (m.Bin, m.Planned)).ToList();
        if (!moves.Any(m => m.Day == day)) throw Checks.Invalid("day", "No bins are collected then.");
        var by = to is null ? (int?)null : to.Value.DayNumber - day.DayNumber;
        await db.UpsertAllAsync(moves.Select(m => new BinChangeEntity { BinId = m.Bin, Planned = m.Planned, Day = by is { } n ? m.Day.AddDays(n) : null }), ct);
        await db.TakeBackAsync(TablinumModule.Id, Told(day), ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<RestoreBinDayResponse> RestoreBinDay(RestoreBinDayRequest request, ServerCallContext context)
    {
        var (day, ct) = (Day(request.Day), context.CancellationToken);
        await db.TakingBackAsync(TablinumModule.Id, Told(day), () => db.BinChanges.Where(c => c.Planned == day || c.Day == day).ExecuteDeleteAsync(ct), ct);
        return new();
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<SetBinHolidayResponse> SetBinHoliday(SetBinHolidayRequest request, ServerCallContext context)
    {
        var (day, ct) = (Day(request.Day), context.CancellationToken);
        if (!request.Undo && settings.Get(BinSettings.Holidays) == "usual") throw Checks.Invalid("day", "Bins are collected as usual on public holidays here. Settings has another way, or move the day.");
        await db.TakingBackAsync(TablinumModule.Id, Told(day), () => request.Undo ? db.BinHolidays.Where(h => h.Day == day).ExecuteDeleteAsync(ct) : db.InsertMissingAsync(new BinHolidayEntity { Day = day }, ct), ct);
        return new();
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<PauseBinsResponse> PauseBins(PauseBinsRequest request, ServerCallContext context)
    {
        var check = new Checks();
        var from = check.Date("fromDay", request.FromDay) ?? clock.Today;
        var until = check.Date("untilDay", request.UntilDay);
        if (until < from) check.Wrong("untilDay", "Choose a day after the first.");
        check.Done();
        await PauseAsync(request.BinId, from, until, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<ResumeBinsResponse> ResumeBins(ResumeBinsRequest request, ServerCallContext context)
    {
        await PauseAsync(request.BinId, null, null, context.CancellationToken);
        return new();
    }

    private async Task PauseAsync(string bin, DateOnly? from, DateOnly? until, CancellationToken ct)
    {
        Guid? id = bin.Length == 0 ? null : Checks.Known(bin, "Bin");
        var soon = (await reader.DaysAsync(await reader.BinsAsync(ct), clock.Today, clock.Today.AddDays(1), null, ct)).Days;
        // A form that was open meanwhile isn't refused for this: it says nothing of a pause.
        await db.TakingBackAsync(TablinumModule.Id, soon.SelectMany(d => Told(Day(d.Day))), async () =>
        {
            if (await db.Bins.Where(b => id == null || b.Id == id).ExecuteUpdateAsync(s => s.SetProperty(b => b.PausedFrom, from).SetProperty(b => b.PausedUntil, until), ct) == 0 && id is not null) throw Checks.NotFound("Bin");
        }, ct);
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<PutBinsOutResponse> PutBinsOut(PutBinsOutRequest request, ServerCallContext context)
    {
        var (day, ct) = (Day(request.Day), context.CancellationToken);
        if (request.Undo) await db.BinsOut.Where(o => o.Day == day).ExecuteDeleteAsync(ct);
        else
        {
            await CollectedAsync(day, clock.Today.AddDays(7), ct);
            // Whoever said so first stays: two may press it.
            var me = (await home.MeAsync(context.GetHttpContext().User, ct))?.Id;
            await db.TakingBackAsync(TablinumModule.Id, [BinWords.About(day)], () => db.InsertMissingAsync(new BinsOutEntity { Day = day, OutBy = me }, ct), ct);
        }

        return new();
    }

    [Authorize(Policy = TablinumPermissions.Done)]
    public override async Task<BringBinsInResponse> BringBinsIn(BringBinsInRequest request, ServerCallContext context)
    {
        var (day, ct) = (Day(request.Day), context.CancellationToken);
        if (request.Undo) await db.BinsOut.Where(o => o.Day == day).ExecuteUpdateAsync(s => s.SetProperty(o => o.InAt, (DateTimeOffset?)null).SetProperty(o => o.InBy, (Guid?)null), ct);
        else
        {
            await CollectedAsync(day, clock.Today, ct);
            var (me, now) = ((await home.MeAsync(context.GetHttpContext().User, ct))?.Id, clock.Now);
            await db.TakingBackAsync(TablinumModule.Id, Told(day), async () =>
            {
                await db.InsertMissingAsync(new BinsOutEntity { Day = day, OutBy = null }, ct);
                await db.BinsOut.Where(o => o.Day == day && o.InAt == null).ExecuteUpdateAsync(s => s.SetProperty(o => o.InAt, now).SetProperty(o => o.InBy, me), ct);
            }, ct);
        }

        return new();
    }

    public override async Task<GetBinTurnsResponse> GetBinTurns(GetBinTurnsRequest request, ServerCallContext context) => new() { Turns = await TurnsAsync(context.CancellationToken) };

    [Authorize(Policy = TablinumPermissions.Upkeep)]
    public override async Task<UpdateBinTurnsResponse> UpdateBinTurns(UpdateBinTurnsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var people = await home.AllAsync(ct);
        var who = (request.Turns?.PersonIds ?? []).Select(id => Guid.TryParse(id, out var its) ? people.Find(its) : null).ToList();
        if (who.Any(p => p is null) || who.Distinct().Count() != who.Count) throw Checks.Invalid("personIds", "Choose people of this home, each once.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.InTurnAsync(Guid.Empty, ct);
        await db.BinTurns.ExecuteDeleteAsync(ct);
        db.BinTurns.AddRange(who.Select((p, n) => new BinTurnEntity { Place = n, PersonId = p!.Id, Since = BinRules.WeekOf(clock.Today) }));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Turns = await TurnsAsync(ct) };
    }

    /// <summary>From whoever's week this is.</summary>
    private async Task<BinTurns> TurnsAsync(CancellationToken ct)
    {
        var turns = await db.BinTurns.AsNoTracking().OrderBy(t => t.Place).ToListAsync(ct);
        if (turns.Count == 0) return new();
        var people = await home.AllAsync(ct);
        var ids = turns.Select(t => t.PersonId).ToList();
        var now = ids.IndexOf(BinRules.Turn(ids, turns[0].Since, clock.Today)!.Value);
        var order = ids.Skip(now).Concat(ids.Take(now)).Select(id => people.Find(id)).OfType<HomePerson>().ToList();
        return new() { PersonIds = { order.Select(p => p.Id.ToString()) }, Names = { order.Select(p => p.Name) } };
    }

    private async Task CollectedAsync(DateOnly day, DateOnly latest, CancellationToken ct)
    {
        if (day > latest || day < clock.Today.AddDays(-7)) throw Checks.Invalid("day", "That's too far from today.");
        if ((await reader.DaysAsync(await reader.BinsAsync(ct), day, day, null, ct)).Days.Count == 0) throw Checks.Invalid("day", "No bins are collected then.");
    }

    /// <summary>What was told of a day isn't so any more. The next round says what is, if it's time.</summary>
    private static string[] Told(DateOnly day) => [BinWords.About(day), BinWords.AboutIn(day)];

    private static DateOnly Day(string said)
    {
        var check = new Checks();
        var day = check.Date("day", said);
        if (day is null) check.Wrong("day", "Which day?");
        check.Done();
        return day!.Value;
    }

    private async Task<BinEntity> LockAsync(string? said, CancellationToken ct)
    {
        var id = Checks.Known(said, "Bin");
        return await db.Bins.Where(b => b.Id == id).ForUpdate().FirstOrDefaultAsync(ct) ?? throw Checks.NotFound("Bin");
    }

    private async Task<IReadOnlyList<Bin>> SayAsync(IReadOnlyList<BinEntity> bins, CancellationToken ct)
    {
        var (changes, rule, today) = (await reader.ChangesAsync(ct), await reader.RuleAsync(ct), clock.Today);
        var next = BinRules.Days(bins.Select(b => BinReader.Plan(b, changes)), rule, today, today.AddDays(Ahead)).On.GroupBy(c => c.Bin).ToDictionary(g => g.Key, g => g.Min(c => c.Day));
        return
        [
            .. bins.Select(b => new Bin
            {
                Id = b.Id.ToString(), Name = b.Name, Holds = b.Holds, Lid = b.Lid, Body = b.Body, Count = b.Count, Yes = { b.Yes }, No = { b.No }, GardenWaste = b.GardenWaste, OnlyIfFull = b.OnlyIfFull,
                Schedule = Say(b.Times), PausedFrom = b.PausedUntil < today ? "" : b.PausedFrom.Iso(), PausedUntil = b.PausedUntil < today ? "" : b.PausedUntil.Iso(),
                NextOn = next.TryGetValue(b.Id, out var day) ? day.Iso() : "", Revision = b.Revision.ToString(CultureInfo.InvariantCulture),
            }),
        ];
    }

    private static BinSchedule Say(BinTimes times) => times switch
    {
        BinTimes.Every e => new() { Every = new() { Weeks = e.Weeks, Known = e.Known.Iso(), Day = Say(e.Day) } },
        BinTimes.Weekly w => new() { Weekdays = new() { Days = { w.Days.Select(d => Say(d)) } } },
        BinTimes.On o => new() { Dates = new() { Days = { o.Days.Select(d => d.Iso()) } } },
        _ => throw new ArgumentOutOfRangeException(nameof(times)),
    };

    // .NET's Sunday is 0, and ours is 7.
    internal static BinWeekday Say(DayOfWeek? day) => day switch { null => BinWeekday.Unspecified, DayOfWeek.Sunday => BinWeekday.Sunday, { } d => (BinWeekday)(int)d };
    internal static DayOfWeek? Read(BinWeekday day) => day switch { BinWeekday.Sunday => DayOfWeek.Sunday, >= BinWeekday.Monday and <= BinWeekday.Saturday => (DayOfWeek)(int)day, _ => null };

    private static void Apply(BinEntity bin, Bin? said)
    {
        said ??= new();
        var check = new Checks();
        bin.Name = check.Text("name", said.Name, 40, "Enter a name, such as Red.");
        bin.Holds = check.Text("holds", said.Holds, 60);
        bin.Lid = Colour("lid", said.Lid);
        if (bin.Lid.Length == 0) check.Wrong("lid", "Choose the lid's colour.");
        bin.Body = Colour("body", said.Body);
        bin.Count = said.Count == 0 ? 1 : check.Number("count", said.Count, 1, 9);
        (bin.Yes, bin.No) = (Lines("yes", said.Yes), Lines("no", said.No));
        (bin.GardenWaste, bin.OnlyIfFull) = (said.GardenWaste, said.OnlyIfFull);
        var times = Times(said.Schedule, check);
        check.Done();
        bin.Times = times!;

        string Colour(string field, string one)
        {
            var colour = one.Trim().ToLowerInvariant();
            if (colour.Length > 0 && !Hex().IsMatch(colour)) check.Wrong(field, "Use a colour such as #d5224f.");
            return colour;
        }

        List<string> Lines(string field, IEnumerable<string> all)
        {
            var lines = all.Select(l => check.Text(field, l, 60)).Where(l => l.Length > 0).ToList();
            if (lines.Count > MostLines) check.Wrong(field, $"Use {MostLines} lines or fewer.");
            return lines;
        }
    }

    private static BinTimes? Times(BinSchedule? said, Checks check)
    {
        switch (said?.WhenCase)
        {
            case BinSchedule.WhenOneofCase.Every:
                var weeks = check.Number("weeks", said.Every.Weeks, 1, 12);
                var known = check.Date("known", said.Every.Known);
                if (weeks > 1 && known is null) check.Wrong("known", "Say a day it was collected, so the weeks come out right.");
                return new BinTimes.Every(weeks, known, Read(said.Every.Day));
            case BinSchedule.WhenOneofCase.Weekdays:
                var days = said.Weekdays.Days.Select(Read).OfType<DayOfWeek>().Distinct().OrderBy(d => ((int)d + 6) % 7).ToList();
                if (days.Count == 0) check.Wrong("weekdays", "Choose at least one day.");
                return new BinTimes.Weekly(days);
            case BinSchedule.WhenOneofCase.Dates:
                var dates = said.Dates.Days.Where(d => d.Trim().Length > 0).Select(d => check.Date("dates", d)).OfType<DateOnly>().Distinct().Order().ToList();
                if (dates.Count == 0) check.Wrong("dates", "Give at least one day, such as 2026-03-14.");
                if (dates.Count > MostDates) check.Wrong("dates", $"Use {MostDates} days or fewer.");
                return new BinTimes.On(dates);
            default:
                check.Wrong("schedule", "Say when it's collected.");
                return null;
        }
    }

    [GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial Regex Hex();
}
