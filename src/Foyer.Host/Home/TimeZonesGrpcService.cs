using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
public sealed class TimeZonesGrpcService(HomeDbContext db, PersonDirectory people, PartsStore parts, IZones zones) : TimeZoneService.TimeZoneServiceBase
{
    public override async Task<GetTimeZoneResponse> GetTimeZone(GetTimeZoneRequest request, ServerCallContext context)
    {
        var me = await MeAsync(context);
        return new() { InUse = InUse(me), Chosen = me.TimeZone ?? "", Device = me.DeviceZone ?? "", Household = zones.Home.Id };
    }

    public override async Task<UpdateTimeZoneResponse> UpdateTimeZone(UpdateTimeZoneRequest request, ServerCallContext context)
    {
        if (request.HasChosen && request.Chosen.Length > 0 && !Foyer.Setting.TimeZones.Contains(request.Chosen)) throw RpcErrors.Invalid("chosen", "Choose one of the time zones.");
        // Browsers use some older names, so any the system knows will do.
        if (request.HasDevice && (request.Device.Length > 64 || Zones.Find(request.Device) is null)) throw RpcErrors.Invalid("device", "There's no such time zone.");
        var me = await MeAsync(context);
        db.Attach(me);
        if (request.HasChosen) me.TimeZone = request.Chosen.Length > 0 ? request.Chosen : null;
        if (request.HasDevice) me.DeviceZone = request.Device;
        await db.SaveChangesAsync(context.CancellationToken);
        parts.Forget();
        return new() { InUse = InUse(me), Chosen = me.TimeZone ?? "", Device = me.DeviceZone ?? "", Household = zones.Home.Id };
    }

    private string InUse(PersonEntity me) => (Zones.Find(me.TimeZone) ?? Zones.Find(me.DeviceZone) ?? zones.Home).Id;

    private Task<PersonEntity> MeAsync(ServerCallContext context) =>
        people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);
}
