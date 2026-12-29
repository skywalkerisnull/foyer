using System.Globalization;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Potager.Contracts.Garden.V1;
using Potager.Data;

namespace Potager.Api;

/// <summary>Wicking boxes and the times they were filled.</summary>
[Authorize(Policy = Policies.Member)]
[NeedsFeature(Switches.Wicking)]
public sealed class WickingGrpcService(PotagerDbContext db, Boxes boxes, Gardeners gardeners) : WickingService.WickingServiceBase
{
    public override async Task<ListBoxesResponse> ListBoxes(ListBoxesRequest request, ServerCallContext context)
    {
        var now = await boxes.NowAsync(context.CancellationToken);
        return new() { Boxes = { now.All.Values.OrderBy(b => b.Level?.FillBy ?? DateOnly.MaxValue).ThenBy(b => b.Level?.Left ?? 1).ThenBy(b => b.Bed.NameKey, StringComparer.Ordinal).Select(b => boxes.ToContract(b, now)) } };
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<RecordFillResponse> RecordFill(RecordFillRequest request, ServerCallContext context)
    {
        var (bed, ct) = (Rpc.Id(request.BedId, "Bed"), context.CancellationToken);
        var problems = new Problems();
        problems.Check(Enum.IsDefined(request.Found), "found", "Say it was empty, a quarter, about half, three quarters, nearly full or full.");
        problems.Check(!request.OnlyLooked || request.Found != Found.Unspecified, "found", "Say what the float shows.");
        var id = Guid.CreateVersion7();
        problems.Check(request.Id.Length == 0 || (Guid.TryParse(request.Id, out id) && id != Guid.Empty), "id", "That isn't an id.");
        DateTimeOffset at = default;
        problems.Check(request.FilledAt.Length == 0 || DateTimeOffset.TryParse(request.FilledAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at), "filled_at", "Give a date and time.");
        problems.Throw();
        var fill = await boxes.FillAsync(bed, request.Found, request.FilledAt.Length == 0 ? null : at, id, await gardeners.WhoAsync(context.User(), ct), ct, onlyLooked: request.OnlyLooked);
        var now = await boxes.NowAsync(ct, bed);
        return new() { Fill = Boxes.ToContract(fill, now.Everyone, true), Water = now.All.TryGetValue(bed, out var box) ? boxes.ToContract(box, now) : null };
    }

    public override async Task<ListFillsResponse> ListFills(ListFillsRequest request, ServerCallContext context)
    {
        var (bed, ct) = (Rpc.Id(request.BedId, "Bed"), context.CancellationToken);
        if (!await db.Beds.AnyAsync(b => b.Id == bed, ct)) throw Rpc.NotFound("Bed");
        var (who, may, anyones) = (await gardeners.WhoAsync(context.User(), ct), context.User().May(PotagerPolicies.Jobs), context.User().May(PotagerPolicies.Plan));
        var fills = await db.Fills.AsNoTracking().Where(f => f.BedId == bed).OrderByDescending(f => f.FilledAt).ThenByDescending(f => f.Id).Take(50).ToListAsync(ct);
        var everyone = await gardeners.EveryoneAsync(ct);
        return new() { Fills = { fills.Select(f => Boxes.ToContract(f, everyone, may && Boxes.May(f, who, anyones))) } };
    }

    [Authorize(Policy = PotagerPolicies.Jobs)]
    public override async Task<DeleteFillResponse> DeleteFill(DeleteFillRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if (!await boxes.RemoveAsync(Rpc.Id(request.Id, "Fill"), await gardeners.WhoAsync(context.User(), ct), context.User().May(PotagerPolicies.Plan), ct)) throw new RpcException(new(StatusCode.PermissionDenied, "Someone else recorded that."));
        return new();
    }
}
