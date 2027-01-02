using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;
using Potager.Rules;

namespace Potager.Api;

/// <summary>The home's own chores and what was done of them.</summary>
[Authorize(Policy = Policies.Member)]
public sealed class ChoreGrpcService(PotagerDbContext db, GardenClock clock, Chores chores, Gardeners gardeners, IFeatures features) : ChoreService.ChoreServiceBase
{
    private const string Gone = "It's been removed. Choose another.";

    public override async Task<ListChoresResponse> ListChores(ListChoresRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid? ground = request.GroundId.Length == 0 ? null : Rpc.Id(request.GroundId, "Ground"), bed = request.BedId.Length == 0 ? null : Rpc.Id(request.BedId, "Bed");
        var now = await chores.NowAsync(ct);
        var (everyone, who) = (await gardeners.EveryoneAsync(ct), await gardeners.WhoAsync(context.User(), ct));
        List<ChoreNow> its = [.. now.All.Where(c => (request.Over || !c.Due.Over) && (ground is null || c.Its.GroundId == ground) && (bed is null || c.Its.BedId == bed))];
        return new() { Chores = { its.Select(c => ToContract(c, everyone, who)) }, Credit = its.Any(c => c.Offer.ByWeather) ? now.Credit : "", CreditUrl = its.Any(c => c.Offer.ByWeather) ? now.CreditUrl : "" };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CreateChoreResponse> CreateChore(CreateChoreRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Chore ?? new(), context.CancellationToken);
        var id = Guid.CreateVersion7();
        if (said.Id.Length > 0)
        {
            if (!Guid.TryParse(said.Id, out id) || id == Guid.Empty) Problems.Throw("id", "That isn't an id.");
            if (await db.Chores.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is { } before)
            {
                // Sent twice, it's there once.
                if (before.Kind != (short)said.Kind || Named(said) != before.Name) Problems.Throw("id", "That one's already saved. Save again to add this as well.");
                return new() { Chore = await AnswerAsync(id, context) };
            }
        }

        var chore = new ChoreEntity { Id = id, StartedOn = clock.Today };
        await using var held = await db.Database.BeginTransactionAsync(ct);
        await SayAsync(chore, said, null, ct);
        db.Chores.Add(chore);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { ConstraintName: "PK_chores" })
        {
            Problems.Throw("id", Problems.NotItsOwn);
        }

        await held.CommitAsync(ct);
        return new() { Chore = await AnswerAsync(id, context) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<UpdateChoreResponse> UpdateChore(UpdateChoreRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Chore ?? new(), context.CancellationToken);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var chore = await chores.HeldAsync(said.Id, ct);
        if (said.Revision.Length > 0 && said.Revision != Revisions.Of(chore.UpdatedAt)) Problems.Throw("revision", Revisions.Changed);
        await SayAsync(chore, said, await chores.OneAsync(chore.Id, ct), ct);
        await SaveAsync(chore, held, ct);
        return new() { Chore = await AnswerAsync(chore.Id, context) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<DeleteChoreResponse> DeleteChore(DeleteChoreRequest request, ServerCallContext context)
    {
        var id = Rpc.Id(request.Id, "Chore");
        await db.TakingBackAsync(PotagerModule.Id, [Chores.AboutOf(id)], async () =>
        {
            if (await db.Chores.Where(c => c.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw Rpc.NotFound("Chore");
        }, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<FinishChoreResponse> FinishChore(FinishChoreRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var on = problems.Day(request.DoneOn, "done_on") ?? clock.Today;
        problems.Check(on <= clock.Today, "done_on", "That day hasn't come yet.");
        var (note, product, amount) = (problems.Text(request.Note, "note", 500), problems.Text(request.Product, "product", 80), problems.Text(request.Amount, "amount", 60));
        var me = await gardeners.WhoAsync(context.User(), ct);
        Guid? person = null;
        if (request.PersonId.Length > 0)
        {
            person = (await gardeners.EveryoneAsync(ct)).Find(Guid.TryParse(request.PersonId, out var id) ? id : null)?.Id;
            problems.Check(person is not null, "person_id", "They aren't in this household.");
        }

        problems.Throw();
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var chore = await chores.HeldAsync(request.Id, ct);
        if (chore.Kind == (short)ChoreKind.Spray) Problems.Throw("id", "Record what you sprayed instead. That finishes it.");
        // Whoever was booked came, unless it's said who did it.
        var booked = (await chores.OneAsync(chore.Id, ct))?.Due.Booked == true;
        if (await chores.RecordAsync(chore, on, skipped: false, me, ct) is { } record)
        {
            (record.Note, record.Who) = (note, person is null && booked ? chore.BookedWho : "");
            record.PersonId = person ?? (record.Who.Length > 0 ? null : me);
            if (chore.Kind == (short)ChoreKind.Fertilise) (record.Product, record.Amount) = (product.Length > 0 ? product : chore.Product, amount);
            chores.TakeBack(chore.Id);
            await db.SaveChangesAsync(ct);
            await held.CommitAsync(ct);
        }

        return new() { Chore = await AnswerAsync(chore.Id, context) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<SkipChoreResponse> SkipChore(SkipChoreRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var chore = await chores.HeldAsync(request.Id, ct);
        var due = (await chores.OneAsync(chore.Id, ct))?.Due.Due;
        // Pressed twice, the next isn't left out as well.
        if (request.Due.Length == 0 || request.Due == due.Day())
        {
            if (due is null) Problems.Throw("id", "It isn't due, so there's nothing to skip.");
            await chores.RecordAsync(chore, clock.Today, skipped: true, await gardeners.WhoAsync(context.User(), ct), ct);
            chores.TakeBack(chore.Id);
            await db.SaveChangesAsync(ct);
            await held.CommitAsync(ct);
        }

        return new() { Chore = await AnswerAsync(chore.Id, context) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<PutOffChoreResponse> PutOffChore(PutOffChoreRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var problems = new Problems();
        var to = Coming(problems, request.To, "to");
        problems.Throw();
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var chore = await chores.HeldAsync(request.Id, ct);
        if ((await chores.OneAsync(chore.Id, ct))?.Due.Booked == true) Problems.Throw("to", "It's booked. Move the booking, or cancel it first.");
        (chore.PutOffTo, chore.PutOffAt) = (to, Revisions.At(clock.Now));
        await SaveAsync(chore, held, ct);
        return new() { Chore = await AnswerAsync(chore.Id, context) };
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<BookChoreResponse> BookChore(BookChoreRequest request, ServerCallContext context)
    {
        var (said, ct) = (request.Booking ?? new(), context.CancellationToken);
        var problems = new Problems();
        var on = Coming(problems, said.On, "booking.on");
        var (from, to) = (Time(said.From, "booking.from"), Time(said.To, "booking.to"));
        problems.Check(to is null || from is not null, "booking.from", "Give when they start as well.");
        problems.Check(!(to <= from), "booking.to", "After it starts.");
        var (who, phone, note) = (problems.Text(said.Who, "booking.who", 80), problems.Text(said.Phone, "booking.phone", 40), problems.Text(said.Note, "booking.note", 300));
        problems.Throw();
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var chore = await chores.HeldAsync(request.Id, ct);
        (chore.BookedOn, chore.BookedAt, chore.BookedFrom, chore.BookedTo, chore.BookedWho, chore.BookedPhone, chore.BookedNote) = (on, Revisions.At(clock.Now), from, to, who, phone, note);
        await SaveAsync(chore, held, ct);
        return new() { Chore = await AnswerAsync(chore.Id, context) };

        TimeOnly? Time(string given, string field)
        {
            if (given.Length == 0) return null;
            if (TimeOnly.TryParseExact(given, ["HH:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return time;
            problems.Add(field, "Give a time, like 09:30.");
            return null;
        }
    }

    [Authorize(Policy = PotagerPolicies.Plan)]
    public override async Task<CancelChoreBookingResponse> CancelChoreBooking(CancelChoreBookingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var held = await db.Database.BeginTransactionAsync(ct);
        var chore = await chores.HeldAsync(request.Id, ct);
        (chore.BookedOn, chore.BookedAt, chore.BookedFrom, chore.BookedTo, chore.BookedWho, chore.BookedPhone, chore.BookedNote) = (null, null, null, null, "", "", "");
        await SaveAsync(chore, held, ct);
        return new() { Chore = await AnswerAsync(chore.Id, context) };
    }

    public override async Task<ListChoreRecordsResponse> ListChoreRecords(ListChoreRecordsRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.User(), context.CancellationToken);
        var asked = db.ChoreRecords.AsNoTracking();
        if (request.ChoreId.Length > 0 && Rpc.Id(request.ChoreId, "Chore") is var chore) asked = asked.Where(r => r.ChoreId == chore);
        if (request.GroundId.Length > 0 && Rpc.Id(request.GroundId, "Ground") is var ground) asked = asked.Where(r => r.GroundId == ground);
        if (request.BedId.Length > 0 && Rpc.Id(request.BedId, "Bed") is var bed) asked = asked.Where(r => r.BedId == bed);
        var (everyone, who, plan) = (await gardeners.EveryoneAsync(ct), await gardeners.WhoAsync(user, ct), user.May(PotagerPolicies.Plan));
        return new()
        {
            Records =
            {
                (await asked.OrderByDescending(r => r.DoneOn).ThenByDescending(r => r.RecordedAt).Take(200).ToListAsync(ct)).Select(r => new ChoreRecord
                {
                    Id = r.Id.ToString(), ChoreId = r.ChoreId?.ToString() ?? "", Title = r.Title, Kind = (ChoreKind)r.Kind, DoneOn = r.DoneOn.Day(), Skipped = r.Skipped, Who = r.Who.Length > 0 ? r.Who : everyone.Find(r.PersonId)?.Name ?? "", Note = r.Note,
                    Product = r.Product, Amount = r.Amount, WaterIn = r.WaterIn, WateredOn = r.WateredOn.Day(), SprayId = r.SprayId?.ToString() ?? "", MayUndo = r.SprayId is null && (plan || (who is not null && r.RecordedBy == who && user.May(PotagerPolicies.Jobs))),
                }),
            },
        };
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<DeleteChoreRecordResponse> DeleteChoreRecord(DeleteChoreRecordRequest request, ServerCallContext context)
    {
        var (id, ct) = (Rpc.Id(request.Id, "Record"), context.CancellationToken);
        var record = await db.ChoreRecords.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw Rpc.NotFound("Record");
        if (record.SprayId is not null) Problems.Throw("id", "It goes with the spray. Remove that in the diary.");
        if (!context.User().May(PotagerPolicies.Plan) && (record.RecordedBy is not { } by || by != await gardeners.WhoAsync(context.User(), ct))) throw new RpcException(new(StatusCode.PermissionDenied, "Someone else recorded it."));
        await db.ChoreRecords.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        return new();
    }

    public override async Task<ListChorePeopleResponse> ListChorePeople(ListChorePeopleRequest request, ServerCallContext context)
    {
        var (everyone, who) = (await gardeners.EveryoneAsync(context.CancellationToken), await gardeners.WhoAsync(context.User(), context.CancellationToken));
        return new() { People = { everyone.Everyone.Select(p => new ChorePerson { Id = p.Id.ToString(), Name = p.Name, IsMe = p.Id == who }) } };
    }

    private DateOnly Coming(Problems problems, string said, string field)
    {
        var day = problems.Day(said, field);
        if (day is null) problems.Add(field, "Choose a day.");
        problems.Check(!(day < clock.Today), field, "That day has gone. Choose today or later.");
        problems.Check(!(day > clock.Today.AddYears(6)), field, "That's too far off.");
        return day ?? clock.Today;
    }

    private async Task SaveAsync(ChoreEntity chore, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction held, CancellationToken ct)
    {
        chore.UpdatedAt = MapPlaces.After(chore.UpdatedAt, clock.Now);
        // It may be for another day, or another person: whoever needs to is told again.
        chores.TakeBack(chore.Id);
        await db.SaveChangesAsync(ct);
        await held.CommitAsync(ct);
    }

    private static string Named(Chore said) => Problems.Tidy(said.Name).Name is { Length: > 0 } name ? name : ChoreRules.Verb(said.Kind);

    /// <param name="was">As it is now, or null for a new one.</param>
    private async Task SayAsync(ChoreEntity chore, Chore said, ChoreNow? was, CancellationToken ct)
    {
        var problems = new Problems();
        problems.Check(said.Kind != ChoreKind.Unspecified && Enum.IsDefined(said.Kind), "kind", "Choose what it is.");
        if (said.Kind == ChoreKind.Spray && !features.On(Switches.Spraying)) throw Rpc.Off(Switches.Spraying);
        problems.Text(said.Name, "name", 80, said.Kind == ChoreKind.Own ? "Say what it is." : null);
        (chore.Kind, chore.Name) = ((short)said.Kind, Named(said));
        (chore.Steps, chore.Tools, chore.Note) = (Steps(), problems.Text(said.Tools, "tools", 300), problems.Text(said.Note, "note", 500));
        chore.MakesWaste = said.MakesWaste;
        var feeds = said.Kind == ChoreKind.Fertilise;
        (chore.Product, chore.WaterIn) = (feeds ? problems.Text(said.Product, "product", 80) : "", feeds && said.WaterIn);
        problems.Check(said.DaysWanted.All(d => d != DayWanted.Unspecified && Enum.IsDefined(d)), "days_wanted", "Choose from the list.");
        chore.Wants = (short)said.DaysWanted.Distinct().Where(d => d != DayWanted.Unspecified && Enum.IsDefined(d)).Sum(d => 1 << ((int)d - 1));

        (chore.GroundId, chore.BedId, chore.AreaId) = (null, null, null);
        // Held until this is saved, so what it's about isn't removed meanwhile.
        switch (said.About?.WhatCase ?? ChoreAbout.WhatOneofCase.None)
        {
            case ChoreAbout.WhatOneofCase.GroundId:
                if (Guid.TryParse(said.About!.GroundId, out var ground) && await db.Grounds.Where(g => g.Id == ground).ForShare().AsNoTracking().FirstOrDefaultAsync(ct) is not null) chore.GroundId = ground;
                else problems.Add("about.ground_id", Gone);
                break;
            case ChoreAbout.WhatOneofCase.BedId:
                if (Guid.TryParse(said.About!.BedId, out var bed) && await db.Beds.Where(b => b.Id == bed).ForShare().AsNoTracking().FirstOrDefaultAsync(ct) is not null) chore.BedId = bed;
                else problems.Add("about.bed_id", Gone);
                break;
            case ChoreAbout.WhatOneofCase.AreaId:
                if (Guid.TryParse(said.About!.AreaId, out var area) && await db.Areas.Where(a => a.Id == area).ForShare().AsNoTracking().FirstOrDefaultAsync(ct) is not null) chore.AreaId = area;
                else problems.Add("about.area_id", Gone);
                break;
        }

        problems.Check(said.Kind != ChoreKind.Spray || said.About?.WhatCase is ChoreAbout.WhatOneofCase.GroundId or ChoreAbout.WhatOneofCase.BedId, "about", "Say which lawn, hedge, bed or tree: what's sprayed is recorded there.");

        chore.SprayProductId = null;
        if (said.Kind == ChoreKind.Spray && said.SprayProductId.Length > 0)
        {
            if (Guid.TryParse(said.SprayProductId, out var product) && await db.SprayProducts.Where(p => p.Id == product && !p.PutAway).ForShare().AsNoTracking().FirstOrDefaultAsync(ct) is not null) chore.SprayProductId = product;
            else problems.Add("spray_product_id", Gone);
        }

        chore.PersonId = null;
        if (said.PersonId.Length > 0)
        {
            chore.PersonId = (await gardeners.EveryoneAsync(ct)).Find(Guid.TryParse(said.PersonId, out var person) ? person : null)?.Id;
            problems.Check(chore.PersonId is not null, "person_id", "They aren't in this household.");
        }

        var before = Chores.TurnsOf(chore);
        WhenIt(chore, said.When, problems);
        NextDue(chore, said, was, before, problems);
        problems.Throw();
        if (was is null) chore.UpdatedAt = Revisions.At(clock.Now);

        string[] Steps()
        {
            string[] steps = [.. said.Steps.Select(s => s.Trim()).Where(s => s.Length > 0)];
            problems.Check(steps.Length <= 30, "steps", "Keep it to 30 steps.");
            problems.Check(steps.All(s => s.Length <= 300), "steps", "Keep each step to 300 characters.");
            return steps;
        }
    }

    private static void WhenIt(ChoreEntity chore, When? said, Problems problems)
    {
        (chore.EveryCount, chore.EveryUnit, chore.Months, chore.OtherCount, chore.OtherUnit, chore.Once) = (null, null, 0, null, null, null);
        switch (said?.HowCase ?? When.HowOneofCase.None)
        {
            case When.HowOneofCase.Repeat:
                (chore.EveryCount, chore.EveryUnit) = Often(said!.Repeat.Every, "when.repeat.every");
                problems.Check(said.Repeat.Months.All(m => m is >= 1 and <= 12), "when.repeat.months", "Months are 1 to 12.");
                var months = said.Repeat.Months.Where(m => m is >= 1 and <= 12).Distinct().Sum(m => 1 << (m - 1));
                // All of them is all year.
                chore.Months = (short)(months == 4095 ? 0 : months);
                if (said.Repeat.Otherwise is { } other && chore.Months != 0) (chore.OtherCount, chore.OtherUnit) = Often(other, "when.repeat.otherwise");
                break;
            case When.HowOneofCase.Once:
                chore.Once = problems.Day(said!.Once, "when.once");
                if (chore.Once is null) problems.Add("when.once", "Choose the day.");
                break;
            case When.HowOneofCase.WhenWanted when said!.WhenWanted:
                break;
            default:
                problems.Add("when", "Say how often, or the day it's for.");
                break;
        }

        (short?, short?) Often(Every? every, string field)
        {
            var good = every is not null && every.Unit != EveryUnit.Unspecified && Enum.IsDefined(every.Unit);
            problems.Check(good, field + ".unit", "Choose days, weeks or months.");
            var most = Rules.Often.MostOf(every?.Unit ?? EveryUnit.Days);
            problems.Check(every?.Count is >= 1 && every.Count <= most, field + ".count", $"Between 1 and {most}.");
            return ((short)Math.Clamp(every?.Count ?? 1, 1, most), (short)(every?.Unit ?? EveryUnit.Days));
        }
    }

    /// <summary>A day that's given is theirs, and nothing moves it. The day it already had isn't a choice.</summary>
    private void NextDue(ChoreEntity chore, Chore said, ChoreNow? was, Turns before, Problems problems)
    {
        var due = problems.Day(said.NextDue, "next_due");
        if (before != Chores.TurnsOf(chore)) (chore.PutOffTo, chore.PutOffAt) = (null, null);
        // Until it's done or cancelled, the booking says when.
        if (was?.Due.Booked == true) return;
        if (due is null) (chore.PutOffTo, chore.PutOffAt) = (null, null);
        else if (due != was?.Due.Due) (chore.PutOffTo, chore.PutOffAt) = (due, Revisions.At(clock.Now));
    }

    private async Task<Chore> AnswerAsync(Guid id, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        return ToContract(await chores.OneAsync(id, ct) ?? throw Rpc.NotFound("Chore"), await gardeners.EveryoneAsync(ct), await gardeners.WhoAsync(context.User(), ct));
    }

    private Chore ToContract(ChoreNow now, HomePeople everyone, Guid? who)
    {
        var (c, today) = (now.Its, clock.Today);
        var chore = new Chore
        {
            Id = c.Id.ToString(), Kind = now.Kind, Name = c.Name, About = new() { Name = now.About }, When = ToContract(now.Turns), PersonId = c.PersonId?.ToString() ?? "", Steps = { c.Steps }, Tools = c.Tools, Note = c.Note, MakesWaste = c.MakesWaste, Product = c.Product, WaterIn = c.WaterIn,
            DaysWanted = { Enum.GetValues<DayWanted>().Where(d => d != DayWanted.Unspecified && (c.Wants >> ((int)d - 1) & 1) == 1) }, SprayProductId = c.SprayProductId?.ToString() ?? "", SprayProductName = c.SprayProduct?.Name ?? "", NextDue = now.Due.Due.Day(), Revision = Revisions.Of(c.UpdatedAt),
            Title = now.Title, HowOften = ChoreRules.Says(now.Turns, today), PersonName = everyone.Find(c.PersonId)?.Name ?? "", IsMine = c.PersonId is not null && c.PersonId == who, OfferedOn = now.Offer.On.Day(), Says = now.Offer.Says, KeepOff = now.KeepOff, DidItHappen = now.DidItHappen(today), Over = now.Due.Over, Fixed = now.Due.Fixed,
            Last = now.Done is { } done ? $"Last {ChoreRules.Done(now.Kind)} {JobRules.Day(done.DoneOn, today)}" : "", LastDone = now.Done?.DoneOn.Day() ?? "",
        };
        if (c.GroundId is { } ground) chore.About.GroundId = ground.ToString();
        else if (c.BedId is { } bed) chore.About.BedId = bed.ToString();
        else if (c.AreaId is { } area) chore.About.AreaId = area.ToString();
        if (now.Due.Booked) chore.Booking = new() { On = c.BookedOn.Day(), From = Time(c.BookedFrom), To = Time(c.BookedTo), Who = c.BookedWho, Phone = c.BookedPhone, Note = c.BookedNote };
        return chore;

        static string Time(TimeOnly? at) => at?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? "";
    }

    private static When ToContract(Turns turns)
    {
        if (turns.Once is { } once) return new() { Once = once.Day() };
        if (turns.Every is not { } every) return new() { WhenWanted = true };
        return new() { Repeat = new() { Every = Said(every), Otherwise = turns.Otherwise is { } other ? Said(other) : null, Months = { Enumerable.Range(1, 12).Where(m => (turns.Months >> (m - 1) & 1) == 1) } } };

        static Every Said(Often often) => new() { Count = often.Count, Unit = often.Unit };
    }
}
