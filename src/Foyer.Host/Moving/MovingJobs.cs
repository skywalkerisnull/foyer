using System.Globalization;
using System.Security.Claims;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Moving;

/// <summary>One to start with.</summary>
/// <param name="DaysFrom">After the day they're moving, or before. Null for one with no day.</param>
/// <param name="Needs">The part without which there's no such job.</param>
/// <param name="Part">The part whose records it's from, whose people alone see it.</param>
internal sealed record Starter(string Key, MovingJobKind Kind, string Name, string Note = "", short? DaysFrom = null, bool Usual = true, string? Needs = null, string Part = "");

/// <summary>
/// What there is to do for a move, and who to tell of it. Foyer writes to nobody. One whose name came from a part's records, such as a bill, is seen only by those who may open that part, in the list
/// and on the calendar alike.
/// </summary>
internal sealed class MovingJobs(HomeDbContext db, PartsGateway gateway, PartsStore parts, TimeProvider clock)
{
    private const int LongestName = 120, LongestNote = 300;
    public const string Page = "/moving/jobs";

    /// <summary>Foyer's own.</summary>
    public static IReadOnlyList<Starter> Usual(string from, string to) =>
    [
        new("movers", MovingJobKind.Do, "Book movers or a truck", DaysFrom: -28),
        new("freezer", MovingJobKind.Do, "Use up the freezer first", "It’s hard to move frozen", -21, Needs: "mise"),
        new("mail", MovingJobKind.Do, "Have the mail sent on", $"From {from}", -14),
        new("insurance", MovingJobKind.Do, $"Insure {to}", "The building, or what’s in it", -14),
        new("power-on", MovingJobKind.Do, $"Start power, gas and internet at {to}", DaysFrom: -10),
        new("power-off", MovingJobKind.Do, $"End power, gas and internet at {from}", "From the day after you leave", -7),
        new("meters-from", MovingJobKind.Do, $"Read the meters at {from}", "Take a photo", 0),
        new("meters-to", MovingJobKind.Do, $"Read the meters at {to}", "Take a photo", 0),
        new("keys", MovingJobKind.Do, "Hand over the keys", DaysFrom: 0),
        new("server-off", MovingJobKind.Do, "Back up Foyer, then turn its computer off", "Only if Foyer runs on a computer at your place. Whoever looks after it", 0, Usual: false),
        new("server-on", MovingJobKind.Do, $"Start Foyer at {to}", "Then check the router, and that its address works away from home", 0, Usual: false),
        new("alarms", MovingJobKind.Do, "Test the smoke alarms", $"At {to}", 1),
        new("bank", MovingJobKind.Tell, "Bank"),
        new("licence", MovingJobKind.Tell, "Driver’s licence"),
        new("car", MovingJobKind.Tell, "Car registration", Usual: false),
        new("electoral", MovingJobKind.Tell, "Electoral roll"),
        new("tax", MovingJobKind.Tell, "Tax office"),
        new("medicare", MovingJobKind.Tell, "Medicare"),
        new("doctor", MovingJobKind.Tell, "Doctor and dentist"),
        new("work", MovingJobKind.Tell, "Work"),
        new("school", MovingJobKind.Tell, "School or childcare", Usual: false),
        new("vet", MovingJobKind.Tell, "Vet and pet registration", Usual: false),
    ];

    /// <summary>The day it's for, if it has one.</summary>
    public static DateOnly? DayOf(MovingJobEntity job, DateOnly moving) => job.Day ?? (job.DaysFrom is { } days ? moving.AddDays(days) : null);

    /// <summary>A move's jobs, without those from a part they can't open.</summary>
    public async Task<IReadOnlyList<MovingJobEntity>> SeenAsync(MoveThere there, ClaimsPrincipal user, CancellationToken ct)
    {
        var all = await db.MovingJobs.Where(j => j.MoveId == there.Move.Id).ToListAsync(ct);
        HashSet<string> closed = [];
        foreach (var part in all.Select(j => j.Part).Where(p => p.Length > 0).Distinct()) if (await parts.StateAsync(part, user, ct: ct) == PartState.Hidden) closed.Add(part);
        return [.. all.Where(j => !closed.Contains(j.Part)).OrderBy(j => DayOf(j, there.Move.Day) ?? DateOnly.MaxValue).ThenBy(j => j.AddedAt).ThenBy(j => j.Id)];
    }

    /// <summary>Those not added yet, as this person may know of them.</summary>
    public async Task<IReadOnlyList<MovingStarter>> StartersAsync(MoveThere there, ClaimsPrincipal user, CancellationToken ct) => [.. (await OfferedAsync(there, user, ct)).Select(s => new MovingStarter
    {
        Key = s.Key, Kind = s.Kind, Name = s.Name, Note = s.Note, Day = s.DaysFrom is { } days ? MoveRules.Date(there.Move.Day.AddDays(days)) : "", Part = s.Part, Usual = s.Usual,
    })];

    private async Task<IReadOnlyList<Starter>> OfferedAsync(MoveThere there, ClaimsPrincipal user, CancellationToken ct)
    {
        List<Starter> all = [];
        foreach (var starter in Usual(there.From.Name, there.To.Name)) if (starter.Needs is not { } needs || await parts.StateAsync(needs, user, ct: ct) != PartState.Hidden) all.Add(starter);
        // A part that doesn't answer has none to offer just now. They're offered when it does.
        foreach (var part in await gateway.MovingAsync<List<WhoToTell>>(user, "tell", ct))
            all.AddRange((part.Answer ?? []).Where(w => w.Id.Length is > 0 and <= 60 && w.Name.Trim().Length > 0)
                .Select(w => new Starter($"{part.Part.Id}:{w.Id}", MovingJobKind.Tell, Cut(w.Name.Trim()), "", null, Usual: false, Part: part.Part.Id)));
        var had = await db.MovingJobs.Where(j => j.MoveId == there.Move.Id && j.Key != null).Select(j => j.Key!).ToListAsync(ct);
        return [.. all.Where(s => !had.Contains(s.Key))];
    }

    private static string Cut(string name) => name.Length <= LongestName ? name : name[..(LongestName - 1)] + "…";

    /// <summary>By their keys, out of what this person is offered: a name is never taken from whoever asks.</summary>
    public async Task StartAsync(MoveThere there, IReadOnlyCollection<string> keys, ClaimsPrincipal user, Guid by, CancellationToken ct)
    {
        var (now, n) = (clock.GetUtcNow(), 0);
        var chosen = (await OfferedAsync(there, user, ct)).Where(s => keys.Contains(s.Key)).Select(s => new MovingJobEntity
        {
            // A microsecond apart, so they stay in the order they're offered.
            Id = Guid.CreateVersion7(), MoveId = there.Move.Id, Kind = (short)s.Kind, Name = s.Name, Note = s.Note, Key = s.Key, DaysFrom = s.DaysFrom, Part = s.Part, AddedBy = by, AddedAt = now.AddMicroseconds(n++),
        }).ToList();
        // Pressed twice, or by both at once, each is there once.
        await db.InsertAllMissingAsync(chosen, ct);
    }

    public async Task<MovingJob> SaveAsync(MoveThere there, MovingJobEntity? job, MovingJob said, Guid by, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var (name, note) = (said.Name.Trim(), said.Note.Trim());
        if (name.Length is 0 or > LongestName) errors["name"] = name.Length == 0 ? "Say what it is." : $"Keep it to {LongestName} characters.";
        if (note.Length > LongestNote) errors["note"] = $"Keep it to {LongestNote} characters.";
        if (!Enum.IsDefined(said.Kind)) errors["kind"] = "Something to do, or someone to tell.";
        DateOnly? day = null;
        if (said.Day.Length > 0)
        {
            if (DateOnly.TryParseExact(said.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var given) && Math.Abs(given.DayNumber - there.Move.Day.DayNumber) <= MoveRules.MostDaysAhead) day = given;
            else errors["day"] = "Give a day near the move, or none.";
        }

        Guid? person = null;
        if (said.PersonId.Length > 0)
        {
            if (Guid.TryParse(said.PersonId, out var id) && await GrownUps().AnyAsync(p => p.Id == id, ct)) person = id;
            else errors["person_id"] = "Choose one of the grown-ups.";
        }

        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        if (job is null)
        {
            db.MovingJobs.Add(job = new() { Id = Guid.CreateVersion7(), MoveId = there.Move.Id, Kind = (short)(said.Kind == MovingJobKind.Unspecified ? MovingJobKind.Do : said.Kind), AddedBy = by, AddedAt = clock.GetUtcNow() });
        }

        // One that follows the move goes on following it unless its day was changed.
        if (day != DayOf(job, there.Move.Day)) (job.Day, job.DaysFrom) = (day, null);
        (job.Name, job.Note, job.PersonId) = (name, note, person);
        await db.SaveChangesAsync(ct);
        return (await ToContractAsync(there, [job], ct))[0];
    }

    /// <summary>Those a job can be given to. Only grown-ups see these.</summary>
    private IQueryable<PersonEntity> GrownUps() => db.People.Where(p => p.Role == (short)HouseholdRole.Adult);

    public async Task FinishAsync(MovingJobEntity job, bool done, Guid by, CancellationToken ct)
    {
        // Whoever did it first is who did it.
        if (done == job.DoneAt is not null) return;
        (job.DoneAt, job.DoneBy) = done ? (clock.GetUtcNow(), by) : ((DateTimeOffset?)null, (Guid?)null);
        await db.SaveChangesAsync(ct);
    }

    public Task DeleteAsync(MovingJobEntity job, CancellationToken ct) => db.MovingJobs.Where(j => j.Id == job.Id).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<MovingJob>> ToContractAsync(MoveThere there, IReadOnlyList<MovingJobEntity> jobs, CancellationToken ct)
    {
        var who = jobs.SelectMany(j => new[] { j.PersonId, j.DoneBy }).OfType<Guid>().Distinct().ToList();
        var names = await db.People.AsNoTracking().Where(p => who.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        string Of(Guid? id) => id is { } known ? names.GetValueOrDefault(known, "") : "";
        return [.. jobs.Select(j => new MovingJob
        {
            Id = j.Id.ToString(), Kind = (MovingJobKind)j.Kind, Name = j.Name, Note = j.Note, Day = DayOf(j, there.Move.Day) is { } day ? MoveRules.Date(day) : "", PersonId = j.PersonId?.ToString() ?? "", PersonName = Of(j.PersonId),
            Part = j.Part, Done = j.DoneAt is not null, DoneBy = Of(j.DoneBy),
        })];
    }

    /// <summary>The move that's coming and the jobs with a day, for the calendar of someone who may see them.</summary>
    public async Task<IReadOnlyList<DatedItem>> OnAsync(DateOnly first, DateOnly last, ClaimsPrincipal user, CancellationToken ct)
    {
        var moves = await db.Moves.AsNoTracking().ToListAsync(ct);
        if (moves.Count == 0) return [];
        // The list is of the last one alone, as its page is.
        var move = moves.OrderBy(m => m.SwitchedAt is not null).ThenByDescending(m => m.SwitchedAt).First();
        var homes = await db.Homes.AsNoTracking().Where(h => h.Id == move.FromHome || h.Id == move.ToHome).ToDictionaryAsync(h => h.Id, ct);
        var there = new MoveThere(move, homes[move.FromHome], homes[move.ToHome]);
        List<DatedItem> on = [];
        if (move.SwitchedAt is null && move.Day >= first && move.Day <= last) on.Add(new(move.Day, null, $"Moving to {there.To.Name}", "", MovingEndpoints.Page));
        foreach (var job in await ToContractAsync(there, await SeenAsync(there, user, ct), ct))
            if (job.Day.Length > 0 && DateOnly.ParseExact(job.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture) is var day && day >= first && day <= last)
                on.Add(new(day, null, job.Name, string.Join(" · ", new[] { "Moving", job.Done ? "Done" : job.PersonName }.Where(s => s.Length > 0)), Page, Kinds: [HomeSettings.MovingJobsOnCalendar.Id]));
        return on;
    }
}
