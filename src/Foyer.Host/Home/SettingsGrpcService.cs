using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Contract = Foyer.Contracts.Home.V1.Setting;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Adult)]
internal sealed class SettingsGrpcService(HouseholdSettings settings, SettingsReader reader, ModuleSet modules, LettingIn letting, PartsGateway gateway, HomeDbContext db, Npgsql.NpgsqlDataSource data, IConfiguration configuration) : SettingsService.SettingsServiceBase
{
    public override async Task<ListSettingsResponse> ListSettings(ListSettingsRequest request, ServerCallContext context)
    {
        // What another container has just kept, too.
        await settings.TakeUpAsync(context.CancellationToken);
        var rows = await settings.RowsAsync(context.CancellationToken);
        var installed = await InstalledAsync(context);
        return new() { Settings = { installed.Where(s => rows.GetValueOrDefault(s.Setting.Id)?.Usual is not null).Select(s => ToContract(s.Part, s.Setting, rows.GetValueOrDefault(s.Setting.Id))) } };
    }

    public override async Task<UpdateSettingResponse> UpdateSetting(UpdateSettingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        if ((await InstalledAsync(context)).FirstOrDefault(s => s.Setting.Id == request.Id) is not { Setting: { } setting } found) throw RpcErrors.NotFound("Setting");
        if ((await settings.RowsAsync(ct)).GetValueOrDefault(setting.Id)?.Usual is null) throw RpcErrors.FailedPrecondition("The part it belongs to hasn't started with this version yet.");
        if (!request.HasValue) throw RpcErrors.Invalid("value", "Say what it should be.");
        if (setting.Read(request.Value) is not { } value) throw RpcErrors.Invalid("value", $"{setting.Title} can't be that.");
        return new() { Setting = await ChangeAsync(found.Part, setting, value, context) };
    }

    public override async Task<ResetSettingResponse> ResetSetting(ResetSettingRequest request, ServerCallContext context) =>
        (await InstalledAsync(context)).FirstOrDefault(s => s.Setting.Id == request.Id) is { Setting: { } setting } found ? new() { Setting = await ChangeAsync(found.Part, setting, null, context) } : throw RpcErrors.NotFound("Setting");

    private async Task<Contract> ChangeAsync(string part, Foyer.Setting setting, string? value, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var user = context.GetHttpContext().User;
        // An assistant never gets here, and is refused if it ever does.
        if (!SettingRules.MaySet(setting, From.Household, new(user.IsAdult() ? Standing.Adult : Standing.Child, user.HasClaim(FoyerClaims.RunsFoyer, "true"), user.IsAssistant(), user.May))) throw RpcErrors.PermissionDenied("That isn't yours to change.");
        var by = PeopleRules.Read(user) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) : null;
        try
        {
            await settings.ChooseAsync(setting, value, by, ct);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("value", no.Message);
        }

        return ToContract(part, setting, (await settings.RowsAsync(ct)).GetValueOrDefault(setting.Id));
    }

    public override async Task<ListSettingChangesResponse> ListSettingChanges(ListSettingChangesRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        var closed = await letting.ClosedToAsync(user, ct);
        var changes = await SettingChanges.ReadAsync(data, modules, SettingChanges.Theirs(modules, closed, Theirs(modules, closed, configuration)), request.Id, ct);
        // A child's name is its part's to say, and only to whom it's open.
        var names = changes.Any(c => c.Subject.Length > 0)
            ? (await gateway.SubjectsAsync(user, ct)).SelectMany(p => (p.Answer?.Of ?? []).Select(s => (Key: (p.Part.Id, s.Id), s.Name))).ToDictionary(s => s.Key, s => s.Name) : [];
        foreach (var change in changes) change.Subject = names.GetValueOrDefault((change.Part, change.Subject), "");
        return new() { Changes = { changes } };
    }

    // Where Lumen isn't set up there's nothing to decide about it. Features have an API of their own.
    private async Task<IReadOnlyList<(string Part, Foyer.Setting Setting)>> InstalledAsync(ServerCallContext context)
    {
        var closed = await letting.ClosedToAsync(context.GetHttpContext().User, context.CancellationToken);
        return Theirs(modules, closed, configuration);
    }

    /// <summary>What there is to set, as far as this adult is concerned. Of a part closed to them, nothing: it could be what the part asks a model for, or how often (ADR-0013).</summary>
    internal static IReadOnlyList<(string Part, Foyer.Setting Setting)> Theirs(ModuleSet modules, IReadOnlySet<string> closed, IConfiguration configuration) =>
        [.. modules.Settings.Where(s => s.Part == ModuleSet.Home || modules.IsInstalled(s.Part))
            // Each person's notifications have a page of their own, and what's Foyer's alone will have.
            .Where(s => SettingRules.Holds(s.Setting, From.Household) && Notifications.NotificationSettings.KindOf(s.Setting.Id) is null)
            .Where(s => !modules.Features.ContainsKey(s.Setting.Id) && !closed.Contains(s.Part) && (!Lumen.LumenSettings.IsOne(s.Setting) || Lumen.LumenOptions.IsSet(configuration)))];

    private Contract ToContract(string part, Foyer.Setting setting, SettingRow? row)
    {
        var worked = reader.Work(setting, Whom.Home);
        var next = reader.WorkNext(setting).Value;
        var contract = new Contract
        {
            Id = setting.Id, Part = part, Title = setting.Title, Description = setting.Description, Kind = (Contracts.Home.V1.SettingKind)((int)setting.Kind + 1),
            Value = worked.Value, UsualValue = reader.Work(setting, Whom.Platform).Value, Least = worked.Bounds.Least, Most = worked.Bounds.Most, ChangedBy = row?.ChangedBy ?? "", ChangedAt = row?.ChangedAt?.ToTimestamp(),
            Source = (SettingSource)((int)worked.Of + 1), Fixed = worked.Locked is not null, Everyday = setting.Everyday, Group = setting.Group, ForEachPerson = setting.Lowest >= SettingLevel.Person,
        };
        if (row?.Value is { } chosen) contract.Chosen = chosen;
        if (next != worked.Value) contract.AfterRestart = next;
        contract.Choices.AddRange((setting.Choices ?? []).Where(c => worked.Bounds.Choices!.Contains(c.Value)).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }));
        return contract;
    }
}
