using System.Globalization;
using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Weather;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Moving;

/// <summary>Moving home (ADR-0027). Either adult may plan it, change it all over and take that back.</summary>
[Authorize(Policy = Policies.Adult)]
internal sealed class MovingGrpcService(HomeMover mover, HomeDbContext db, PersonDirectory people, IZones zones, ISettings settings, TimeProvider clock) : MovingService.MovingServiceBase
{
    private const int LongestName = 80;

    public override async Task<GetMovingResponse> GetMoving(GetMovingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var answer = new GetMovingResponse { TakeBackDays = settings.Get(HomeSettings.TakeBackMove), AsksOpenMeteo = (await db.WeatherPlace.AsNoTracking().FirstOrDefaultAsync(ct))?.AsksOpenMeteo == true };
        if (await mover.CurrentAsync(ct) is not { } there) return answer;
        answer.Move = await ToContractAsync(there, ct);
        var now = there.Move.SwitchedAt is null ? there.From : there.To;
        answer.Homes.Add(MoveRules.ToContract(await mover.AsItIsAsync(now, ct)));
        answer.Homes.Add((await db.Homes.AsNoTracking().Where(h => h.UntilAt != null).OrderByDescending(h => h.UntilAt).ToListAsync(ct)).Select(MoveRules.ToContract));
        return answer;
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
        await mover.CancelAsync(context.CancellationToken);
        return new();
    }

    public override async Task<PreviewMoveResponse> PreviewMove(PreviewMoveRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (await mover.CurrentAsync(ct) is not { Move.SwitchedAt: null } there) throw RpcErrors.NotFound("Move");
        return new()
        {
            Move = await ToContractAsync(there, ct), Groups = { MoveRules.Place(await mover.AsItIsAsync(there.From, ct), there.To, zones.Home) },
            Same = { "People, their phones and what each may see", "Calendars and settings", "Everything written down in every app" },
        };
    }

    public override async Task<SwitchMoveResponse> SwitchMove(SwitchMoveRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.Id, out var id) || !Guid.TryParse(request.To, out var to) || !await mover.SwitchAsync(id, to, await MeAsync(context), context.CancellationToken))
            throw RpcErrors.FailedPrecondition("The move has changed since you looked. Look again at what will change.");
        return new() { Move = await ToContractAsync((await mover.CurrentAsync(context.CancellationToken))!, context.CancellationToken) };
    }

    public override async Task<TakeBackMoveResponse> TakeBackMove(TakeBackMoveRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.Id, out var id) || !await mover.TakeBackAsync(id, await MeAsync(context), context.CancellationToken))
            throw RpcErrors.FailedPrecondition("That can’t be taken back any more.");
        return new() { Move = await ToContractAsync((await mover.CurrentAsync(context.CancellationToken))!, context.CancellationToken) };
    }

    public override async Task<GetHomeLivedInResponse> GetHomeLivedIn(GetHomeLivedInRequest request, ServerCallContext context) =>
        Guid.TryParse(request.Id, out var id) && await db.Homes.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id && h.UntilAt != null, context.CancellationToken) is { } home
            ? new() { Home = MoveRules.ToContract(home) } : throw RpcErrors.NotFound("Home");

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
