using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Foyer.Host.Services;
using Foyer.Host.Weather;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Moving;

/// <summary>Moving home (ADR-0027). Either adult may plan it, change it all over and take that back.</summary>
[Authorize(Policy = Policies.Adult)]
internal sealed class MovingGrpcService(HomeMover mover, HomeDbContext db, PersonDirectory people, IZones zones, ISettings settings, TimeProvider clock, PartsGateway parts, MovingJobs jobs, ServiceStore services, ModuleSet modules, IConfiguration configuration) : MovingService.MovingServiceBase
{
    private const int LongestName = 80, MostSaid = 1000, MostStarters = 200;

    public override async Task<GetMovingResponse> GetMoving(GetMovingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var answer = new GetMovingResponse { TakeBackDays = settings.Get(HomeSettings.TakeBackMove), AsksOpenMeteo = (await db.WeatherPlace.AsNoTracking().FirstOrDefaultAsync(ct))?.AsksOpenMeteo == true };
        if (await mover.CurrentAsync(ct) is not { } there) return answer;
        answer.Move = await ToContractAsync(there, ct);
        var now = there.Move.SwitchedAt is null ? there.From : there.To;
        answer.Homes.Add(MoveRules.ToContract(await mover.AsItIsAsync(now, ct)));
        answer.Homes.Add((await db.Homes.AsNoTracking().Where(h => h.UntilAt != null).OrderByDescending(h => h.UntilAt).ToListAsync(ct)).Select(MoveRules.ToContract));
        // One that was taken back may still be being put back.
        if (there.Move is { SwitchedAt: null, TakenBackAt: null }) return answer;
        foreach (var part in await parts.MovingAsync<PartAfter>(context.GetHttpContext().User, "after", ct))
        {
            if (part.Answer is not { Settled: true }) answer.StillChanging.Add(part.Part.Name);
            if (there.Move.SwitchedAt is not null) answer.Needs.Add((part.Answer?.Needs ?? []).Select(n => new Contracts.Home.V1.MovingNeed { Part = part.Part.Id, Title = n.Title, Detail = n.Detail, Path = n.Path, Done = n.Done }));
        }

        if (there.Move.SwitchedAt is { } at && ServersOwn.Names(configuration, RunsFoyer.Key, context.GetHttpContext().User)) answer.Needs.Add(await ServicesAsync(at, ct));
        return answer;
    }

    /// <summary>
    /// The services are of the Foyer that's running and go where it goes, so a move changes none. Two are things standing in the house, and only whoever runs Foyer can say where they are now.
    /// </summary>
    private async Task<IReadOnlyList<Contracts.Home.V1.MovingNeed>> ServicesAsync(DateTimeOffset moved, CancellationToken ct)
    {
        var needs = new List<Contracts.Home.V1.MovingNeed>();
        foreach (var (kind, name) in new[] { (ServiceKind.Camera, "The nursery camera"), (ServiceKind.Station, "The weather station") })
        {
            // One the server's files turned off isn't in use.
            if (!modules.IsInstalled(kind.Part) || await services.StateAsync(kind, ct) is not { Set: true } state || state.Values["off"].Length > 0) continue;
            var history = ServiceStore.History(kind);
            needs.Add(new()
            {
                Part = ModuleSet.Home, Title = name, Detail = "It may have another address on the new home’s network", Path = $"/running/services/{kind.Id}",
                Done = await db.Set<ServerSettingChangeEntity>().AnyAsync(c => c.Setting == history && c.At > moved, ct),
            });
        }

        return needs;
    }

    public override async Task<PlanMoveResponse> PlanMove(PlanMoveRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var errors = new Dictionary<string, string>();
        var had = await mover.CurrentAsync(ct) is { Move.SwitchedAt: null } planned ? planned : null;
        Destination? to = null;
        if (request.TownId.Length > 0)
        {
            if (Towns.Find(request.TownId) is { } town) to = new($"{town.Name}, {town.State}", town.LatitudeTenths, town.LongitudeTenths, town.ElevationM, town.Zone);
            else errors["town_id"] = "Choose one of the towns.";
        }
        else if (request.Town.Length == 0 && had is { To: { } same }) to = new(same.Town, same.LatitudeTenths, same.LongitudeTenths, same.ElevationM, same.Zone);
        else
        {
            var town = request.Town.Trim();
            if (town.Length is 0 or > LongestName) errors["town"] = town.Length == 0 ? "Say where you’re moving to." : $"Keep it to {LongestName} characters.";
            if (!(Math.Abs(request.Latitude) <= 90)) errors["latitude"] = "Between -90 and 90.";
            if (!(Math.Abs(request.Longitude) <= 180)) errors["longitude"] = "Between -180 and 180.";
            if (request.HasElevationM && request.ElevationM is < 0 or > 5000) errors["elevation_m"] = "Between 0 and 5000.";
            if (!Foyer.Setting.TimeZones.Contains(request.TimeZone)) errors["time_zone"] = "Choose its time zone.";
            if (errors.Count == 0) to = new(town, WeatherRules.Tenths(request.Latitude), WeatherRules.Tenths(request.Longitude), request.HasElevationM ? WeatherRules.Height(request.ElevationM) : null, request.TimeZone);
        }

        var name = Name(request.Name, "name") ?? (to is null ? "" : MoveRules.ShortName(to.Town));
        var nowName = Name(request.NowName, "now_name");
        var called = nowName ?? had?.From.Name ?? await db.Homes.Where(h => h.UntilAt == null).Select(h => h.Name).FirstOrDefaultAsync(ct) ?? MoveRules.ShortName(await db.WeatherPlace.Select(p => p.Town).FirstOrDefaultAsync(ct) ?? "");
        if (to is not null && string.Equals(name, called, StringComparison.OrdinalIgnoreCase)) errors.TryAdd("name", $"That’s what the home you’re in is called. Give this one another name, so you can tell them apart.");
        if (to is not null && MoveRules.Refuses(MoveRules.ShortName(to.Town), Zones.Find(to.Zone)!, zones.Home, clock.GetUtcNow()) is { } no) errors[request.TownId.Length > 0 ? "town_id" : "time_zone"] = no;
        if (!DateOnly.TryParseExact(request.Day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) errors["day"] = "Give the day you’re moving.";
        else if (day < mover.Today && day != had?.Move.Day) errors["day"] = "That day has gone. Give today if you’ve already moved.";
        else if (day > mover.Today.AddDays(MoveRules.MostDaysAhead)) errors["day"] = "Keep it to the next two years.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        await mover.PlanAsync(to!, name, nowName, day, await MeAsync(context), ct);
        return new() { Move = await ToContractAsync((await mover.CurrentAsync(ct))!, ct) };

        string? Name(string said, string field)
        {
            if (said.Trim() is not { Length: > 0 } tidy) return null;
            if (tidy.Length > LongestName) errors[field] = $"Keep it to {LongestName} characters.";
            return tidy;
        }
    }

    public override async Task<CancelMoveResponse> CancelMove(CancelMoveRequest request, ServerCallContext context)
    {
        await PutBackFirstAsync(context);
        await mover.CancelAsync(context.CancellationToken);
        return new();
    }

    public override async Task<PreviewMoveResponse> PreviewMove(PreviewMoveRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (await mover.CurrentAsync(ct) is not { Move.SwitchedAt: null } there) throw RpcErrors.NotFound("Move");
        var answer = new PreviewMoveResponse
        {
            Move = await ToContractAsync(there, ct), Groups = { MoveRules.Place(await mover.AsItIsAsync(there.From, ct), there.To, zones.Home) },
            Same = { "People, their phones and what each may see", "Calendars, settings, and the services Foyer uses" },
        };
        foreach (var part in await parts.MovingAsync<PartLook>(context.GetHttpContext().User, "look", ct))
        {
            if (part.Answer is not { } look)
            {
                answer.NotAnswering.Add(part.Part.Name);
                continue;
            }

            if (look.Of?.Changes is { Count: > 0 } changes) answer.Groups.Add(new MoveGroup { Part = part.Part.Id, Title = part.Part.Name, Changes = { changes.Select(c => MoveRules.Change(c.What, c.Now, c.After, c.Note)) } });
            answer.Same.Add(look.Of?.Same ?? []);
        }

        return answer;
    }

    public override async Task<ListMovingThingsResponse> ListMovingThings(ListMovingThingsRequest request, ServerCallContext context)
    {
        await ComingAsync(context.CancellationToken);
        var answer = new ListMovingThingsResponse();
        foreach (var part in await parts.MovingAsync<List<Foyer.MovingThing>>(context.GetHttpContext().User, "things", context.CancellationToken))
        {
            if (part.Answer is null) answer.NotAnswering.Add(part.Part.Name);
            answer.Things.Add((part.Answer ?? []).Select(t => new Contracts.Home.V1.MovingThing
            {
                Part = part.Part.Id, Id = t.Id, Name = t.Name, About = t.About, Room = t.Room, Said = (Contracts.Home.V1.MovingWay)t.Said, Guess = (Contracts.Home.V1.MovingWay)t.Guess, Kept = t.Kept,
            }));
        }

        return answer;
    }

    public override async Task<SayMovingThingsResponse> SayMovingThings(SayMovingThingsRequest request, ServerCallContext context)
    {
        await ComingAsync(context.CancellationToken);
        if (request.Said.Count > MostSaid) throw RpcErrors.Invalid("said", $"Say up to {MostSaid} at once.");
        if (request.Said.Any(s => !System.Enum.IsDefined(s.Way))) throw RpcErrors.Invalid("said", "Say whether it comes, stays or is gone.");
        var said = request.Said.Select(s => new SaidOfOne(s.Part, s.Id, (Foyer.MovingWay)s.Way)).ToList();
        var of = said.Select(s => s.Part).ToHashSet(StringComparer.Ordinal);
        var answers = await parts.MovingAsync<PartSaid>(context.GetHttpContext().User, "say", context.CancellationToken, said, p => of.Contains(p.Id));
        if (answers.Where(a => a.Answer is null).Select(a => a.Part.Name).ToList() is { Count: > 0 } silent) throw RpcErrors.FailedPrecondition($"{MoveRules.List(silent)} didn’t answer, so what you said there may not be saved. Look again in a moment.");
        if (answers.Count < of.Count) throw RpcErrors.FailedPrecondition("One of those apps isn’t running, or isn’t open to you.");
        return new();
    }

    public override async Task<ListMovingJobsResponse> ListMovingJobs(ListMovingJobsRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        if (await mover.CurrentAsync(ct) is not { } there) return new();
        var kept = await jobs.SeenAsync(there, user, ct);
        return new() { Jobs = { await jobs.ToContractAsync(there, kept, ct) }, Starters = { await jobs.StartersAsync(there, user, ct) } };
    }

    public override async Task<AddMovingStartersResponse> AddMovingStarters(AddMovingStartersRequest request, ServerCallContext context)
    {
        if (request.Keys.Count > MostStarters) throw RpcErrors.Invalid("keys", $"Add up to {MostStarters} at once.");
        await jobs.StartAsync(await ThereAsync(context.CancellationToken), request.Keys, context.GetHttpContext().User, await MeAsync(context), context.CancellationToken);
        return new();
    }

    public override async Task<CreateMovingJobResponse> CreateMovingJob(CreateMovingJobRequest request, ServerCallContext context)
    {
        var there = await ThereAsync(context.CancellationToken);
        return new() { Job = await jobs.SaveAsync(there, null, request.Job ?? new(), await MeAsync(context), context.CancellationToken) };
    }

    public override async Task<UpdateMovingJobResponse> UpdateMovingJob(UpdateMovingJobRequest request, ServerCallContext context)
    {
        var (there, job) = await JobAsync(request.Job?.Id ?? "", context);
        return new() { Job = await jobs.SaveAsync(there, job, request.Job!, await MeAsync(context), context.CancellationToken) };
    }

    public override async Task<FinishMovingJobResponse> FinishMovingJob(FinishMovingJobRequest request, ServerCallContext context)
    {
        var (_, job) = await JobAsync(request.Id, context);
        await jobs.FinishAsync(job, request.Done, await MeAsync(context), context.CancellationToken);
        return new();
    }

    public override async Task<DeleteMovingJobResponse> DeleteMovingJob(DeleteMovingJobRequest request, ServerCallContext context)
    {
        var (_, job) = await JobAsync(request.Id, context);
        await jobs.DeleteAsync(job, context.CancellationToken);
        return new();
    }

    private async Task<MoveThere> ThereAsync(CancellationToken ct) => await mover.CurrentAsync(ct) ?? throw RpcErrors.FailedPrecondition("Say where you’re moving to first.");

    /// <summary>One of this move's that they may see. Any other isn't there, and nothing is said of why.</summary>
    private async Task<(MoveThere There, MovingJobEntity Job)> JobAsync(string said, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        return Guid.TryParse(said, out var id) && await mover.CurrentAsync(ct) is { } there && (await jobs.SeenAsync(there, context.GetHttpContext().User, ct)).FirstOrDefault(j => j.Id == id) is { } job ? (there, job) : throw RpcErrors.NotFound("Moving job");
    }

    private async Task<MoveThere> ComingAsync(CancellationToken ct) => await mover.CurrentAsync(ct) is { Move.SwitchedAt: null } there ? there : throw RpcErrors.FailedPrecondition("There’s no move coming.");

    /// <summary>One that was taken back is put back everywhere before anything else is done with it.</summary>
    private async Task PutBackFirstAsync(ServerCallContext context)
    {
        if (await mover.CurrentAsync(context.CancellationToken) is not { Move: { SwitchedAt: null, TakenBackAt: not null } }) return;
        if ((await parts.MovingAsync<PartAfter>(context.GetHttpContext().User, "settle", context.CancellationToken, new { })).Where(p => p.Answer is not { Settled: true }).Select(p => p.Part.Name).ToList() is { Count: > 0 } still)
            throw RpcErrors.FailedPrecondition($"{MoveRules.List(still)} {(still.Count == 1 ? "is" : "are")} still being put back. Try again in a minute.");
    }

    /// <summary>Asks every part to change over now, or put it back. One that can't be asked does it by itself (<see cref="MovedPartsWatch"/>).</summary>
    private Task SettleAsync(ServerCallContext context) => parts.MovingAsync<PartAfter>(context.GetHttpContext().User, "settle", context.CancellationToken, new { });

    public override async Task<SwitchMoveResponse> SwitchMove(SwitchMoveRequest request, ServerCallContext context)
    {
        await PutBackFirstAsync(context);
        if (!Guid.TryParse(request.Id, out var id) || !Guid.TryParse(request.To, out var to) || !await mover.SwitchAsync(id, to, await MeAsync(context), context.CancellationToken))
            throw RpcErrors.FailedPrecondition("The move has changed since you looked. Look again at what will change.");
        await SettleAsync(context);
        return new() { Move = await ToContractAsync((await mover.CurrentAsync(context.CancellationToken))!, context.CancellationToken) };
    }

    public override async Task<TakeBackMoveResponse> TakeBackMove(TakeBackMoveRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.Id, out var id) || !await mover.TakeBackAsync(id, await MeAsync(context), context.CancellationToken))
            throw RpcErrors.FailedPrecondition("That can’t be taken back any more.");
        await SettleAsync(context);
        return new() { Move = await ToContractAsync((await mover.CurrentAsync(context.CancellationToken))!, context.CancellationToken) };
    }

    public override async Task<GetHomeLivedInResponse> GetHomeLivedIn(GetHomeLivedInRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!Guid.TryParse(request.Id, out var id) || await db.Homes.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id && h.UntilAt != null, ct) is not { } home) throw RpcErrors.NotFound("Home");
        var answer = new GetHomeLivedInResponse { Home = MoveRules.ToContract(home) };
        foreach (var part in await parts.MovingAsync<List<Foyer.LeftBehind>>(context.GetHttpContext().User, $"left?home={id}", ct))
            answer.Left.Add((part.Answer ?? []).Where(l => l.Of.Count > 0).Select(l => new Contracts.Home.V1.LeftBehind { Part = part.Part.Id, Title = l.Title, Things = { l.Of.Select(t => new Contracts.Home.V1.LeftThing { Name = t.Name, About = t.About, Path = t.Path ?? "" }) } }));
        return answer;
    }

    private async Task<Move> ToContractAsync(MoveThere there, CancellationToken ct)
    {
        var move = there.Move;
        var names = await db.People.AsNoTracking().Where(p => p.Id == move.PlannedBy || p.Id == move.SwitchedBy).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        string By(Guid? who) => who is { } id ? names.GetValueOrDefault(id, "") : "";
        return new()
        {
            Id = move.Id.ToString(), From = MoveRules.ToContract(there.From), To = MoveRules.ToContract(there.To), Day = MoveRules.Date(move.Day), PlannedBy = By(move.PlannedBy), SwitchedAt = move.SwitchedAt?.ToTimestamp(), SwitchedBy = By(move.SwitchedBy),
            TakeBackUntil = mover.TakeBackUntil(there) is { } last ? MoveRules.Date(last) : "", Latitude = there.To.LatitudeTenths / 10.0, Longitude = there.To.LongitudeTenths / 10.0,
        };
    }

    private async Task<Guid> MeAsync(ServerCallContext context) =>
        (await people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken)).Id;
}
