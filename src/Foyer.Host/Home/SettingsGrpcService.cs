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
internal sealed class SettingsGrpcService(HouseholdSettings settings, SettingsReader reader, ModuleSet modules, LettingIn letting, PartsStore parts, HomeDbContext db, IConfiguration configuration) : SettingsService.SettingsServiceBase
{
    public override async Task<ListSettingsResponse> ListSettings(ListSettingsRequest request, ServerCallContext context)
    {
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
        var by = PeopleRules.Read(context.GetHttpContext().User) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) : null;
        try
        {
            await settings.ChooseAsync(setting, value, await Asker.OfAsync(context.GetHttpContext().User, by, configuration, parts, ct), ct);
        }
        catch (SettingNotTheirsException no)
        {
            throw RpcErrors.PermissionDenied(no.Message);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("value", no.Message);
        }

        SettingRow? row = null;
        try
        {
            row = (await settings.RowsAsync(ct)).GetValueOrDefault(setting.Id);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            // It's saved, and in use here. Only who changed it can't be said.
        }

        return new() { Setting = ToContract(found.Part, setting, row) };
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
            .Where(s => s.Setting is { Key: not null, Lowest: not SettingLevel.Platform } && HasKind(s.Setting))
            .Where(s => !modules.Features.ContainsKey(s.Setting.Id) && !closed.Contains(s.Part) && (!Lumen.LumenSettings.IsOne(s.Setting) || Lumen.LumenOptions.IsSet(configuration)))];

    /// <summary>Whether the page has a way to show it. It has none yet for lengths of time, sizes, times and lists.</summary>
    internal static bool HasKind(Foyer.Setting setting) => setting.Kind is <= SettingKind.TimeZone or SettingKind.Weekday;

    /// <summary>A weekday is one of seven choices to whoever draws it.</summary>
    internal static Contracts.Home.V1.SettingKind KindOf(Foyer.Setting setting) => setting.Kind == SettingKind.Weekday ? Contracts.Home.V1.SettingKind.Choice : (Contracts.Home.V1.SettingKind)((int)setting.Kind + 1);

    private Contract ToContract(string part, Foyer.Setting setting, SettingRow? row)
    {
        var usual = setting.Read(row?.Usual) ?? setting.Usual;
        var contract = new Contract
        {
            Id = setting.Id, Part = part, Title = setting.Title, Description = setting.Description, Kind = KindOf(setting),
            Value = reader.Work(setting, Whom.Home).Value, UsualValue = usual, Least = setting.Least, Most = setting.Most, ChangedBy = row?.ChangedBy ?? "", ChangedAt = row?.ChangedAt?.ToTimestamp(),
        };
        contract.Choices.AddRange((setting.Choices ?? []).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }));
        return contract;
    }
}
