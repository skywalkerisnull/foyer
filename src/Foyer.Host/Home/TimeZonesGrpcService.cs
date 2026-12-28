using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
internal sealed class TimeZonesGrpcService(HomeDbContext db, PersonDirectory people, PartsStore parts, IZones zones, SettingsReader settings, HouseholdSettings house, IConfiguration configuration) : TimeZoneService.TimeZoneServiceBase
{
    public override async Task<GetTimeZoneResponse> GetTimeZone(GetTimeZoneRequest request, ServerCallContext context)
    {
        var me = await MeAsync(context);
        return new() { InUse = InUse(me), Chosen = Chosen(me), Device = me.DeviceZone ?? "", Household = zones.Home.Id };
    }

    public override async Task<UpdateTimeZoneResponse> UpdateTimeZone(UpdateTimeZoneRequest request, ServerCallContext context)
    {
        if (request.HasChosen && request.Chosen.Length > 0 && !Foyer.Setting.TimeZones.Contains(request.Chosen)) throw RpcErrors.Invalid("chosen", "Choose one of the time zones.");
        // Browsers use some older names, so any the system knows will do.
        if (request.HasDevice && (request.Device.Length > 64 || Zones.Find(request.Device) is null)) throw RpcErrors.Invalid("device", "There's no such time zone.");
        var me = await MeAsync(context);
        if (request.HasChosen)
        {
            try
            {
                await house.WriteAsync([SettingChange.Value(HomeSettings.TimeZone.Id, From.Person, request.Chosen.Length > 0 ? request.Chosen : null, me.Id)], await Asker.OfAsync(context.GetHttpContext().User, me.Id, configuration, parts, context.CancellationToken), context.CancellationToken);
            }
            catch (SettingNotTheirsException no)
            {
                throw RpcErrors.PermissionDenied(no.Message);
            }
            catch (SettingRefusedException no)
            {
                throw RpcErrors.Invalid("chosen", no.Message);
            }
        }

        if (request.HasDevice)
        {
            // Only this: what's chosen was written by another connection just now.
            db.Attach(me);
            me.DeviceZone = request.Device;
            await db.SaveChangesAsync(context.CancellationToken);
        }

        parts.Forget();
        return new() { InUse = InUse(me), Chosen = Chosen(me), Device = me.DeviceZone ?? "", Household = zones.Home.Id };
    }

    private string InUse(PersonEntity me) => Zones.Of(settings.Work(HomeSettings.TimeZone, me.Id), me.DeviceZone).Id;

    private string Chosen(PersonEntity me) => settings.Kept.Says(HomeSettings.TimeZone.Id, From.Person, me.Id)?.Value ?? "";

    private Task<PersonEntity> MeAsync(ServerCallContext context) =>
        people.EnsureAsync(PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);
}
