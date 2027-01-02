using Foyer.Contracts.Home.V1;
using Foyer.Host.Connections;
using Foyer.Host.Models;
using Foyer.Host.Services;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Contract = Foyer.Contracts.Home.V1.RunningSetting;

namespace Foyer.Host.Home;

/// <summary>Running Foyer (ADR-0019): what's said of each setting above the household, and how much is left to those below.</summary>
[Authorize(Policy = Policies.RunsFoyer)]
internal sealed class RunningGrpcService(HouseholdSettings settings, SettingsReader reader, ModuleSet modules, LettingIn letting, HouseholdFeatures features, PartsStore parts, HomeDbContext db, IConfiguration configuration, ServiceStore services, ServiceChanges changes, ServiceTries tries) : RunningService.RunningServiceBase
{
    public override async Task<ListRunningSettingsResponse> ListRunningSettings(ListRunningSettingsRequest request, ServerCallContext context)
    {
        var (said, trials) = await settings.PlatformAsync(context.CancellationToken);
        var (shown, hidden) = features.Sort(await TheirsAsync(context));
        return new()
        {
            Hidden = { hidden },
            Settings = { shown.Select(s => ToContract(s.Part, s.Setting, said.GetValueOrDefault(s.Setting.Id), trials.GetValueOrDefault(s.Setting.Id))) },
            InFiles = { ServersOwn.InFiles(configuration).Select(f => new InFiles { Key = f.Key, Title = f.Title, Says = f.Says }) },
            Ignoring = reader.Ignoring,
            Files =
            {
                (await db.FilesLookedAt.AsNoTracking().OrderBy(f => f.Part).ToListAsync(context.CancellationToken)).Where(f => modules.IsInstalled(f.Part))
                    .Select(f => new PartsFiles { Part = f.Part, Store = f.Store, Wrong = f.Wrong, Missing = f.Missing, Others = f.Others }),
            },
        };
    }

    public override async Task<UpdateRunningSettingResponse> UpdateRunningSetting(UpdateRunningSettingRequest request, ServerCallContext context)
    {
        var (part, setting) = await FindAsync(request.Id, context);
        features.Check(setting);
        var says = Said(request.Says);
        if (says.Value is { } value)
        {
            if (SettingRules.Twice(setting, value) is { } twice) throw RpcErrors.Invalid("value", twice);
            if (setting.Read(value) is not { } kept) throw RpcErrors.Invalid("value", SettingRefusal.Of(setting, value, Bounds.Of(setting), From.Platform));
            // What it is anyway needs no saying, unless it's to be fixed at that whatever the files come to say, or on again once what's stored counts.
            // While no value is said the box shows it within the limits there were, and changing those isn't choosing it.
            var there = reader.Kept.Says(setting.Id, From.Platform);
            var anyway = !says.Locked && !reader.Ignoring && (kept == WithoutUs(setting) || (there?.Value is null && (kept == WithoutUs(setting, says) || kept == WithoutUs(setting, there))));
            if (!anyway && !says.Locked && !SettingRules.Holds(setting, From.Platform))
            {
                // A form sends what its box shows, so what was fixed there and isn't to be any longer comes back with it.
                anyway = kept == there?.Value;
                if (!anyway) throw RpcErrors.Invalid("value", $"{SettingRefusal.Named(setting)} is the home's to choose. Tick \u201cThe home and its people can't change this\u201d to fix it at that. Nothing was changed.");
            }

            says = says with { Value = anyway ? null : kept };
        }

        // Nor does a limit no tighter than its own.
        says = says with
        {
            Least = says.Least == setting.Least ? null : says.Least, Most = says.Most == setting.Most ? null : says.Most,
            Choices = says.Choices is { } only && setting.Choices is { } all && all.All(c => only.Contains(c.Value, StringComparer.Ordinal)) ? null : says.Choices,
        };
        await TryAsync(async who => await settings.SayAsync(setting, says, request.Seen is { } seen ? Said(seen) : null, who, context.CancellationToken), context);
        return new() { Setting = await ReadAsync(part, setting, context) };
    }

    public override async Task<KeepRunningSettingResponse> KeepRunningSetting(KeepRunningSettingRequest request, ServerCallContext context)
    {
        var (part, setting) = await FindAsync(request.Id, context);
        if (!Guid.TryParse(request.Trial, out var trial)) throw RpcErrors.Invalid("trial", "Say which change to keep.");
        await TryAsync(who => settings.KeepTrialAsync(setting, trial, who, context.CancellationToken), context);
        return new() { Setting = await ReadAsync(part, setting, context) };
    }

    public override async Task<ListRunningChangesResponse> ListRunningChanges(ListRunningChangesRequest request, ServerCallContext context) =>
        new() { Changes = { await SettingChanges.RunningAsync(db, await TheirsAsync(context), request.Id, context.CancellationToken) } };

    public override async Task<GetGoogleClientResponse> GetGoogleClient(GetGoogleClientRequest request, ServerCallContext context) =>
        new() { Client = await GoogleAsync(context.CancellationToken) };

    public override async Task<UpdateGoogleClientResponse> UpdateGoogleClient(UpdateGoogleClientRequest request, ServerCallContext context)
    {
        NotInFiles(ServiceKind.Google);
        var given = new ServiceValues(new Dictionary<string, string> { ["client_id"] = request.ClientId, ["client_secret"] = request.ClientSecret }, []);
        if (await changes.SaveAsync(ServiceKind.Google, given, await MeAsync(context), context.CancellationToken) is { } wrong) throw RpcErrors.Invalid(wrong.Field, wrong.Says);
        return new() { Client = await GoogleAsync(context.CancellationToken) };
    }

    public override async Task<DeleteGoogleClientResponse> DeleteGoogleClient(DeleteGoogleClientRequest request, ServerCallContext context)
    {
        NotInFiles(ServiceKind.Google);
        await changes.RemoveAsync(ServiceKind.Google, await MeAsync(context), context.CancellationToken);
        return new();
    }

    public override async Task<ListServicesResponse> ListServices(ListServicesRequest request, ServerCallContext context)
    {
        var all = new ListServicesResponse();
        foreach (var kind in ServiceKind.All.Where(Installed)) all.Services.Add(await ToServiceAsync(kind, context.CancellationToken));
        return all;
    }

    public override async Task<GetServiceResponse> GetService(GetServiceRequest request, ServerCallContext context) =>
        new() { Service = await ToServiceAsync(Kind(request.Id), context.CancellationToken) };

    public override async Task<UpdateServiceResponse> UpdateService(UpdateServiceRequest request, ServerCallContext context)
    {
        var kind = Kind(request.Id);
        NotInFiles(kind);
        if (request.Values.Keys.Order(StringComparer.Ordinal).FirstOrDefault(k => !kind.Given.Contains(k)) is { } field) throw RpcErrors.Invalid(field, $"{field} isn't something that can be given for this.");
        if (kind != ServiceKind.Gateway && request.Models.Count > 0) throw RpcErrors.Invalid("models", "Only the AI gateway has models.");
        var given = new ServiceValues(request.Values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal), [.. request.Models.Select(m => new ModelLine(m.Alias, m.Title, m.SentTo))]);
        if (await changes.SaveAsync(kind, given, await MeAsync(context), context.CancellationToken) is { } wrong) throw RpcErrors.Invalid(wrong.Field, wrong.Says);
        return new() { Service = await ToServiceAsync(kind, context.CancellationToken) };
    }

    public override async Task<DeleteServiceResponse> DeleteService(DeleteServiceRequest request, ServerCallContext context)
    {
        var kind = Kind(request.Id);
        NotInFiles(kind);
        await changes.RemoveAsync(kind, await MeAsync(context), context.CancellationToken);
        return new();
    }

    public override async Task<KeepServiceFromFilesResponse> KeepServiceFromFiles(KeepServiceFromFilesRequest request, ServerCallContext context)
    {
        var kind = Kind(request.Id);
        if (await changes.KeepFromFilesAsync(kind, await MeAsync(context), context.CancellationToken) is { } wrong) throw RpcErrors.Invalid(wrong.Field, wrong.Says);
        return new() { Service = await ToServiceAsync(kind, context.CancellationToken) };
    }

    public override async Task<TryServiceResponse> TryService(TryServiceRequest request, ServerCallContext context)
    {
        var kind = Kind(request.Id);
        if (!ServiceTries.Can(kind)) throw RpcErrors.Invalid("id", "There's nothing to try it with.");
        var (answered, says) = await tries.TryAsync(kind, context.CancellationToken);
        return new() { Answered = answered, Says = says };
    }

    private bool Installed(ServiceKind kind) => ManyHomes.Offers(configuration, kind) && (kind.Part == ModuleSet.Home || modules.IsInstalled(kind.Part));

    private ServiceKind Kind(string id) => ServiceKind.All.FirstOrDefault(k => k.Id == id && Installed(k)) ?? throw RpcErrors.NotFound("Service");

    private void NotInFiles(ServiceKind kind)
    {
        if (services.InFiles(kind)) throw RpcErrors.FailedPrecondition($"The server's files give {(kind == ServiceKind.Google ? "Google's client" : "this")}, so it's changed there.");
    }

    private async Task<(string By, Timestamp? At)> ChangedAsync(ServiceKind kind, CancellationToken ct)
    {
        var history = ServiceStore.History(kind);
        var last = await db.Set<ServerSettingChangeEntity>().Where(c => c.Setting == history).OrderByDescending(c => c.Id)
            .Select(c => new { c.At, By = db.People.Where(p => p.Id == c.ChangedBy).Select(p => p.Name).FirstOrDefault() }).FirstOrDefaultAsync(ct);
        return last is null ? ("", null) : (last.By ?? "", Timestamp.FromDateTimeOffset(last.At));
    }

    private async Task<OutsideService> ToServiceAsync(ServiceKind kind, CancellationToken ct)
    {
        var state = await services.StateAsync(kind, ct);
        var (by, at) = await ChangedAsync(kind, ct);
        var service = new OutsideService { Id = kind.Id, Title = kind.Title, Set = state.Set, InFiles = state.InFiles, Kept = state.Kept, Unreadable = state.Unreadable, DiffersFromFiles = state.Differs, ChangedBy = by, ChangedAt = at };
        foreach (var (name, value) in state.Values.Fields)
        {
            // The whole of a camera's address from the files, password and all, is never given back.
            if (value.Length == 0 || name == "source") continue;
            if (kind.Secrets.Contains(name)) service.SecretsSet.Add(name);
            else if (name == "address" && (kind == ServiceKind.Camera || state.InFiles))
            {
                // Where it leads and no more: what follows can have a password in it, and what the files say was never looked over.
                if (HomeAddress.Split(value) is not var (_, origin, rest)) continue;
                service.Values[name] = origin;
                if (kind == ServiceKind.Camera && rest is not ("" or "/")) service.SecretsSet.Add("path");
            }
            else service.Values[name] = value;
        }

        service.Models.AddRange(state.Values.Models.Select(m => new ServiceModel { Alias = m.Alias, Title = m.Title, SentTo = m.SentTo }));
        if (state.InFiles)
        {
            service.FileLines.AddRange(kind.Files.Where(f => !string.IsNullOrWhiteSpace(configuration[f.Key])).Select(f => f.Line));
            if (kind == ServiceKind.Gateway && configuration.GetSection(ModelList.Section).GetChildren().Any()) service.FileLines.Add("Lumen__Models__…");
        }
        return service;
    }

    private async Task<GoogleClient> GoogleAsync(CancellationToken ct)
    {
        var state = await services.StateAsync(ServiceKind.Google, ct);
        var (by, at) = await ChangedAsync(ServiceKind.Google, ct);
        return new()
        {
            ClientId = state.Values["client_id"], Set = state.Set, InFiles = state.InFiles, Unreadable = state.Unreadable, Scopes = { GoogleLink.ListScope, GoogleLink.EventsScope },
            Connected = await db.Connections.CountAsync(c => c.Service == ConnectionStore.Google && c.PersonId != null, ct), ChangedBy = by, ChangedAt = at,
        };
    }

    private async Task<Guid?> MeAsync(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User) is { } signIn
        ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(context.CancellationToken) : null;

    /// <summary>Every setting there is, a closed part's apart: what they are says what it does (ADR-0013). Notifications' and features' are here too, as those may be limited or fixed like any other.</summary>
    private async Task<IReadOnlyList<(string Part, Foyer.Setting Setting)>> TheirsAsync(ServerCallContext context)
    {
        var closed = await letting.ClosedToAsync(context.GetHttpContext().User, context.CancellationToken);
        return [.. modules.Settings.Where(s => (s.Part == ModuleSet.Home || modules.IsInstalled(s.Part)) && !closed.Contains(s.Part)
            // The order would name what's closed. They still have the home's and their own, without it.
            && (closed.Count == 0 || s.Setting.Id != ModuleSet.OrderId))];
    }

    private async Task<(string Part, Foyer.Setting Setting)> FindAsync(string id, ServerCallContext context) =>
        (await TheirsAsync(context)).FirstOrDefault(s => s.Setting.Id == id) is { Setting: not null } found ? found : throw RpcErrors.NotFound("Setting");

    private async Task TryAsync(Func<Asker, Task> act, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        var me = await MeAsync(context);
        try
        {
            await act(await Asker.OfAsync(user, me, configuration, parts, ct));
        }
        catch (SettingNotTheirsException no)
        {
            throw RpcErrors.PermissionDenied(no.Message);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("says", no.Message);
        }
    }

    /// <summary>As it is after a change. That it's being tried is said, and not which trial it is: that takes a page loaded since.</summary>
    private async Task<Contract> ReadAsync(string part, Foyer.Setting setting, ServerCallContext context)
    {
        PlatformRow? row = null;
        SettingTrial? trial = null;
        try
        {
            var (said, trials) = await settings.PlatformAsync(context.CancellationToken);
            (row, trial) = (said.GetValueOrDefault(setting.Id), trials.GetValueOrDefault(setting.Id));
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            // It's saved, and in use here. Only who changed it can't be said.
        }

        var contract = ToContract(part, setting, row, trial);
        if (contract.Trial is { } tried) tried.Id = "";
        return contract;
    }

    /// <summary>What it is when nothing is said here, or only the limits that are.</summary>
    private string WithoutUs(Foyer.Setting setting, Said? limits = null) => SettingRules.Work(setting, new Dictionary<From, Said> { [From.Files] = reader.Files(setting.Id) ?? new(), [From.Platform] = (limits ?? new()) with { Value = null, Locked = false } }, setting.Follows is { } other ? reader.Work(reader.Find(other)!, Whom.Platform).Value : null).Value;

    private static Said Said(RunningWord? word) => word is null ? new() : new(word.HasValue ? word.Value : null, word.HasLeast ? word.Least : null, word.HasMost ? word.Most : null, word.Choices.Count > 0 ? [.. word.Choices] : null, word.Locked);

    private static RunningWord Word(Said said)
    {
        var word = new RunningWord { Locked = said.Locked, Choices = { said.Choices ?? [] } };
        if (said.Value is { } value) word.Value = value;
        if (said.Least is { } least) word.Least = least;
        if (said.Most is { } most) word.Most = most;
        return word;
    }

    private Contract ToContract(string part, Foyer.Setting setting, PlatformRow? row, SettingTrial? trial)
    {
        var (worked, next, files) = (reader.Work(setting, Whom.Home), reader.WorkNext(setting).Value, reader.Files(setting.Id));
        var contract = new Contract
        {
            Id = setting.Id, Part = part, Title = setting.Title, Description = setting.Description, Group = setting.Group, Measure = setting.Measure, Kind = (Contracts.Home.V1.SettingKind)((int)setting.Kind + 1), Least = setting.Least, Most = setting.Most,
            Choices = { (setting.Choices ?? []).Select(c => new SettingChoice { Value = c.Value, Name = c.Name }) }, Value = worked.Value, Source = (SettingSource)((int)worked.Of + 1), BuiltIn = setting.Usual,
            FixedInFiles = files?.Locked == true, Takes = (SettingTakes)((int)setting.Takes + 1), YoursToChoose = SettingRules.Holds(setting, From.Platform), SetBelow = setting.Lowest > SettingLevel.Platform, TriedFirst = setting.Risky,
            WithoutHousehold = reader.WorkNext(setting, withoutHome: true).Value, ChangedBy = row?.ChangedBy ?? "", ChangedAt = row?.ChangedAt?.ToTimestamp(),
        };
        if (files?.Value is { } inFiles) contract.InFiles = setting.Read(inFiles) ?? inFiles;
        if (row is { Says.IsNothing: false }) contract.Says = Word(row.Says);
        if (reader.Kept.Says(setting.Id, From.Household)?.Value is { } household) contract.Household = household;
        if (next != worked.Value) contract.AfterRestart = next;
        if (trial is not null) contract.Trial = new() { Id = trial.Id.ToString(), Until = trial.Until.ToTimestamp(), Before = trial.Before ?? WithoutUs(setting) };
        return contract;
    }
}
