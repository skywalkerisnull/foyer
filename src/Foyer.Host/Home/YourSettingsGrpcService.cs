using Foyer.Contracts.Home.V1;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Contract = Foyer.Contracts.Home.V1.YourSetting;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
internal sealed class YourSettingsGrpcService(HouseholdSettings house, SettingsReader reader, ModuleSet modules, PartsStore parts, PersonDirectory people, LettingIn letting, HouseholdFeatures features, IConfiguration configuration) : YourSettingsService.YourSettingsServiceBase
{
    /// <summary>The parts closed to them, once <see cref="TheirsAsync"/> has looked.</summary>
    private IReadOnlySet<string> closed = new HashSet<string>();

    public override async Task<ListYourSettingsResponse> ListYourSettings(ListYourSettingsRequest request, ServerCallContext context)
    {
        var who = await WhoAsync(context);
        // What another container has just kept, too.
        await house.TakeUpAsync(context.CancellationToken);
        var (shown, hidden) = features.Sort(await TheirsAsync(who, context));
        return new() { Settings = { from s in shown select ToContract(s.Part, s.Setting, who.Id!.Value) }, Hidden = { hidden } };
    }

    public override async Task<UpdateYourSettingResponse> UpdateYourSetting(UpdateYourSettingRequest request, ServerCallContext context)
    {
        var who = await WhoAsync(context);
        if ((await TheirsAsync(who, context)).FirstOrDefault(s => s.Setting.Id == request.Id) is not { Setting: { } setting } found) throw RpcErrors.NotFound("Setting");
        features.Check(setting);
        if (request.HasValue && SettingRules.Twice(setting, request.Value) is { } twice) throw RpcErrors.Invalid("value", twice);
        var value = request.HasValue ? OrderSeen.Of(setting, closed).Read(request.Value) ?? throw RpcErrors.Invalid("value", SettingRefusal.Of(OrderSeen.Of(setting, closed), request.Value, reader.Work(setting, who.Id!.Value).Bounds, From.Person)) : null;
        if (value is not null) value = OrderSeen.Kept(setting, closed, value, reader.Work(setting, who.Id!.Value).Value);
        try
        {
            await house.WriteAsync([SettingChange.Value(setting.Id, From.Person, value, who.Id)], who, context.CancellationToken);
        }
        catch (SettingNotTheirsException no)
        {
            throw RpcErrors.PermissionDenied(no.Message);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("value", no.Message);
        }

        return new() { Setting = ToContract(found.Part, setting, who.Id!.Value) };
    }

    private async Task<Asker> WhoAsync(ServerCallContext context)
    {
        var user = context.GetHttpContext().User;
        var me = await people.EnsureAsync(PeopleRules.Read(user) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household."), context.CancellationToken);
        return await Asker.OfAsync(user, me.Id, configuration, parts, context.CancellationToken);
    }

    /// <summary>What they may choose for themselves: of Foyer, and of the parts that are on and open to them.</summary>
    private async Task<List<(string Part, Foyer.Setting Setting)>> TheirsAsync(Asker who, ServerCallContext context)
    {
        var theirs = new List<(string, Foyer.Setting)>();
        closed = await letting.ClosedToAsync(context.GetHttpContext().User, context.CancellationToken);
        foreach (var (part, setting) in modules.Settings)
        {
            // Where someone is matters to their time zone, so it's asked for by itself.
            if (setting.Id == HomeSettings.TimeZone.Id || Notifications.NotificationSettings.KindOf(setting.Id) is not null || !SettingRules.MaySet(setting, From.Person, who, own: true) || !OrderSeen.Offered(setting, closed)) continue;
            if (part == ModuleSet.Home || await parts.StateAsync(part, context.GetHttpContext().User, ct: context.CancellationToken) != PartState.Hidden) theirs.Add((part, setting));
        }

        return theirs;
    }

    private Contract ToContract(string part, Foyer.Setting setting, Guid me)
    {
        var worked = reader.Work(setting, me);
        var contract = new Contract
        {
            Id = setting.Id, Part = part, Title = setting.Title, Description = SettingWords.About(setting, reader), Kind = (Contracts.Home.V1.SettingKind)((int)setting.Kind + 1), Value = Seen(worked.Value), Household = Seen(reader.Work(setting, Whom.Home).Value),
            Least = worked.Bounds.Least, Most = worked.Bounds.Most, Locked = worked.Locked is { } level && level < From.Person, Group = setting.Group,
        };
        if (reader.Kept.Says(setting.Id, From.Person, me)?.Value is { } chosen) contract.Chosen = Seen(chosen);
        contract.Choices.AddRange((OrderSeen.Of(setting, closed).Choices ?? []).Where(c => worked.Bounds.Choices?.Contains(c.Value, StringComparer.Ordinal) != false).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }));
        return contract;

        string Seen(string value) => OrderSeen.Value(setting, closed, value);
    }
}
