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
internal sealed class FeaturesGrpcService(HouseholdSettings settings, ModuleSet modules, LettingIn letting, PartsGateway gateway, HomeDbContext db) : FeaturesService.FeaturesServiceBase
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
            if (!found.Feature.ForEach) throw RpcErrors.Invalid("subject", $"{found.Feature.Title} is on or off for everyone.");
            if ((await gateway.SubjectsAsync(user, ct, found.Part)).FirstOrDefault()?.Answer is not { } subjects) throw RpcErrors.FailedPrecondition($"{modules.Known.First(m => m.Id == found.Part).Name} isn't running just now, or isn't open to you.");
            if (subjects.Of.All(s => s.Id != request.Subject)) throw RpcErrors.NotFound("Subject");
        }

        var by = PeopleRules.Read(user) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) : null;
        if (request.HasSubject) await settings.ChooseAsync(found.Feature, request.Subject, request.HasOn ? request.On : null, by, ct);
        else await settings.ChooseAsync(modules.Settings.First(s => s.Setting.Id == found.Feature.Id).Setting, request.HasOn ? request.On ? "true" : "false" : null, by, ct);
        return new() { Feature = (await ReadAsync(f => f.Feature == found.Feature, found.Part, context)).Single() };
    }

    /// <summary>What an adult may turn on and off. Of a part closed to them, nothing: what it can do is its own affair, as its settings are.</summary>
    internal static IReadOnlyList<(string Part, Foyer.Feature Feature)> Theirs(ModuleSet modules, IReadOnlySet<string> closed) =>
        [.. modules.Features.Values.Where(f => modules.IsInstalled(f.Part) && !closed.Contains(f.Part))];

    private async Task<List<Contract>> ReadAsync(Func<(string Part, Foyer.Feature Feature), bool> which, string part, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (rows, choices) = (await settings.RowsAsync(ct), await settings.FeatureRowsAsync(ct));
        var user = context.GetHttpContext().User;
        var theirs = Theirs(modules, await letting.ClosedToAsync(user, ct));
        var subjects = (await gateway.SubjectsAsync(user, ct, part.Length == 0 ? null : part)).ToDictionary(p => p.Part.Id, p => p.Answer);
        return [.. from f in theirs
                   where which(f) && rows.GetValueOrDefault(f.Feature.Id)?.Usual is not null
                   select ToContract(f.Part, f.Feature, rows[f.Feature.Id], subjects.GetValueOrDefault(f.Part), choices)];
    }

    // As kept, not as this container last took it up, so the page shows what was just chosen in another.
    private static Contract ToContract(string part, Foyer.Feature feature, SettingRow row, PartsGateway.Subjects? subjects, IReadOnlyDictionary<(string, string), FeatureRow> choices)
    {
        var usual = bool.Parse(row.Usual!);
        var on = bool.TryParse(row.Value, out var said) ? said : usual;
        var contract = new Contract
        {
            Id = feature.Id, Part = part, Title = feature.Title, Description = feature.Description, On = on, UsuallyOn = usual, ForEach = feature.ForEach,
            ChangedBy = row.ChangedBy ?? "", ChangedAt = row.ChangedAt?.ToTimestamp(),
        };
        if (!feature.ForEach) return contract;
        (contract.Noun, contract.SubjectsUnavailable) = (subjects?.Noun ?? "", subjects is null);
        foreach (var s in subjects?.Of ?? [])
        {
            var choice = choices.GetValueOrDefault((feature.Id, s.Id));
            var one = new Contracts.Home.V1.FeatureSubject { Id = s.Id, Name = s.Name, On = on && choice?.On != false, ChangedBy = choice?.ChangedBy ?? "", ChangedAt = choice?.ChangedAt.ToTimestamp() };
            if (choice is not null) one.Chosen = choice.On;
            contract.Subjects.Add(one);
        }

        return contract;
    }
}
