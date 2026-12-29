using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Contract = Foyer.Contracts.Home.V1.Feature;

namespace Foyer.Host.Home;

/// <summary>Whom a feature is for is asked of its part each time, as the person asking: someone it's closed to never hears a name.</summary>
[Authorize(Policy = Policies.Adult)]
internal sealed class FeaturesGrpcService(HouseholdSettings settings, SettingsReader reader, ModuleSet modules, LettingIn letting, PartsStore parts, PartsGateway gateway, HomeDbContext db, IConfiguration configuration) : FeaturesService.FeaturesServiceBase
{
    public override async Task<ListFeaturesResponse> ListFeatures(ListFeaturesRequest request, ServerCallContext context) =>
        new() { Features = { await ReadAsync(f => request.Part.Length == 0 || f.Part == request.Part, request.Part, context) } };

    public override async Task<SetFeatureResponse> SetFeature(SetFeatureRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var user = context.GetHttpContext().User;
        if (Theirs(modules, await letting.ClosedToAsync(user, ct)).FirstOrDefault(f => f.Feature.Id == request.Feature) is not { Feature: not null } found) throw RpcErrors.NotFound("Feature");
        if ((await settings.RowsAsync(ct)).GetValueOrDefault(found.Feature.Id)?.Usual is null) throw RpcErrors.FailedPrecondition("The part it belongs to hasn't started with this version yet.");
        if (request.HasSubject)
        {
            if (!found.Feature.ForEach) throw RpcErrors.Invalid("subject", $"{SettingRefusal.Named(found.Feature.Title)} is on or off for everyone.");
            await gateway.SubjectAsync(user, found.Part, request.Subject, ct);
        }

        var by = PeopleRules.Read(user) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) : null;
        var who = await Asker.OfAsync(user, by, configuration, parts, ct);
        try
        {
            if (request.HasSubject) await settings.ChooseAsync(HouseholdFeatures.SettingOf(found.Feature), request.Subject, request.HasOn ? request.On ? "true" : "false" : null, who, ct);
            else await settings.ChooseAsync(HouseholdFeatures.SettingOf(found.Feature), request.HasOn ? request.On ? "true" : "false" : null, who, ct);
        }
        catch (SettingNotTheirsException no)
        {
            throw RpcErrors.PermissionDenied(no.Message);
        }
        catch (SettingRefusedException no)
        {
            throw RpcErrors.Invalid("on", no.Message);
        }

        try
        {
            return new() { Feature = (await ReadAsync(f => f.Feature == found.Feature, found.Part, context)).Single() };
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or OperationCanceledException)
        {
            // It's saved, and in use here. Only who changed it, and whom else it could be for, can't be said.
            return new() { Feature = ToContract(found.Part, found.Feature, new(null, reader.Work(HouseholdFeatures.SettingOf(found.Feature), Whom.Platform).Value, null, null), null, new Dictionary<(string, string), SubjectRow>()) };
        }
    }

    public override async Task<GetFeatureEffectResponse> GetFeatureEffect(GetFeatureEffectRequest request, ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        if (Theirs(modules, await letting.ClosedToAsync(user, ct)).FirstOrDefault(f => f.Feature.Id == request.Feature) is not { Feature: not null } found) throw RpcErrors.NotFound("Feature");
        var subject = request.HasSubject ? request.Subject : null;
        if (subject is not null)
        {
            if (!found.Feature.ForEach) throw RpcErrors.Invalid("subject", $"{SettingRefusal.Named(found.Feature.Title)} is on or off for everyone.");
            await gateway.SubjectAsync(user, found.Part, subject, ct);
        }

        var setting = HouseholdFeatures.SettingOf(found.Feature);
        var effect = await SettingEffect.OfAsync(gateway, user, found.Part, setting, reader.Change(setting, request.On ? "true" : "false", subject), subject, ct);
        return new() { Says = effect.Says, Link = effect.Link, LinkTitle = effect.LinkTitle, Unchecked = effect.Unchecked };
    }

    /// <summary>What an adult may turn on and off. Of a part closed to them, nothing: what it can do is its own affair, as its settings are.</summary>
    internal static IReadOnlyList<(string Part, Foyer.Feature Feature)> Theirs(ModuleSet modules, IReadOnlySet<string> closed) =>
        [.. modules.Features.Values.Where(f => modules.IsInstalled(f.Part) && !closed.Contains(f.Part))];

    private async Task<List<Contract>> ReadAsync(Func<(string Part, Foyer.Feature Feature), bool> which, string part, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (rows, choices) = (await settings.RowsAsync(ct), await settings.SubjectRowsAsync(ct));
        var user = context.GetHttpContext().User;
        var theirs = Theirs(modules, await letting.ClosedToAsync(user, ct));
        var subjects = (await gateway.SubjectsAsync(user, ct, part.Length == 0 ? null : part)).ToDictionary(p => p.Part.Id, p => p.Answer);
        return [.. from f in theirs
                   where which(f) && rows.GetValueOrDefault(f.Feature.Id)?.Usual is not null
                   select ToContract(f.Part, f.Feature, rows[f.Feature.Id], subjects.GetValueOrDefault(f.Part), choices)];
    }

    private Contract ToContract(string part, Foyer.Feature feature, SettingRow row, PartsGateway.Subjects? subjects, IReadOnlyDictionary<(string, string), SubjectRow> choices)
    {
        var setting = HouseholdFeatures.SettingOf(feature);
        var (usual, on) = (bool.Parse(row.Usual!), reader.Get(setting));
        var contract = new Contract
        {
            Id = feature.Id, Part = part, Title = feature.Title, Description = feature.Description, On = on, UsuallyOn = usual, ForEach = feature.ForEach,
            ChangedBy = row.ChangedBy ?? "", ChangedAt = row.ChangedAt?.ToTimestamp(), Fixed = reader.Work(setting, Whom.Home).Locked is < From.Household,
        };
        if (!feature.ForEach) return contract;
        (contract.Noun, contract.SubjectsUnavailable) = (subjects?.Noun ?? "", subjects is null);
        foreach (var s in subjects?.Of ?? [])
        {
            var choice = choices.GetValueOrDefault((feature.Id, s.Id));
            var one = new Contracts.Home.V1.FeatureSubject { Id = s.Id, Name = s.Name, On = reader.Get(setting, Whom.For(s.Id)), ChangedBy = choice?.ChangedBy ?? "", ChangedAt = choice?.ChangedAt?.ToTimestamp() };
            if (choice is not null) one.Chosen = choice.Value == "true";
            contract.Subjects.Add(one);
        }

        return contract;
    }
}
