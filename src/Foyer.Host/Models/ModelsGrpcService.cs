using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Home;
using Foyer.Host.Infrastructure;
using Foyer.Host.Lumen;
using Foyer.Host.Parts;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Models;

/// <summary>Choosing models and agreeing to who receives things. No tool names these methods, so no assistant can call them.
/// A part that opens only to those let in is chosen and agreed for by adults who are; to any other it isn't mentioned.</summary>
[Authorize(Policy = Policies.Adult)]
internal sealed class ModelsGrpcService(ModelChoices choices, ModuleSet modules, Gateway gateway, HouseholdSettings settings, LettingIn letting, HomeDbContext db, IConfiguration configuration) : ModelsService.ModelsServiceBase
{
    private async Task<IReadOnlyList<ModuleInfo>> TheirsAsync(ServerCallContext context)
    {
        var closed = await letting.ClosedToAsync(context.GetHttpContext().User, context.CancellationToken);
        return [.. modules.Known.Where(p => modules.IsInstalled(p.Id) && !closed.Contains(p.Id))];
    }

    public override async Task<ListModelsResponse> ListModels(ListModelsRequest request, ServerCallContext context)
    {
        IsThere();
        var (known, answering) = await gateway.GlanceAsync();
        var installed = await TheirsAsync(context);
        return new()
        {
            Models = { choices.Offered.Select(m => new Contracts.Home.V1.Model { Alias = m.Alias, Title = m.Title, SentTo = m.SentTo, Gone = known?.Contains(m.Alias) == false }) },
            Checked = answering, On = configuration.GetValue<bool>(LumenSettings.OnKey), Chosen = choices.ChosenFor(ModelChoices.Home) ?? "", Model = choices.ForTalk(null).Alias ?? "",
            Parts =
            {
                installed.Where(p => UsesOf(p).Any()).Select(p => new PartModels
                {
                    Id = p.Id, Name = p.Name, Chosen = choices.ChosenFor(p.Id) ?? "", Uses = { UsesOf(p).Select(u => ToContract(u, installed)) },
                }),
            },
            LeftOut = { LeftOut(null, installed) },
            NotReady = { installed.Where(p => modules.ChatOf(p.Id) is null).Select(p => p.Name) },
        };
    }

    public override async Task<ChooseModelResponse> ChooseModel(ChooseModelRequest request, ServerCallContext context)
    {
        IsThere();
        var ct = context.CancellationToken;
        var installed = await TheirsAsync(context);
        if (request.Of != ModelChoices.Home && installed.All(p => p.Id != request.Of || !UsesOf(p).Any()) && installed.SelectMany(UsesOf).All(u => u.Id != request.Of)) throw RpcErrors.NotFound("Use");
        if (request.Model.Length > 0 && (choices.Offered.All(m => m.Alias != request.Model) || (await gateway.GlanceAsync()).Aliases?.Contains(request.Model) == false)) throw RpcErrors.Invalid("model", "That model isn't there to choose.");
        await settings.KeepAsync([(ModelChoices.RowOf(request.Of), request.Model.Length > 0 ? request.Model : null)], await ByAsync(context), ct);
        return new();
    }

    public override async Task<AgreeToRecipientResponse> AgreeToRecipient(AgreeToRecipientRequest request, ServerCallContext context)
    {
        IsThere();
        var installed = await TheirsAsync(context);
        var use = modules.ModelUses.FirstOrDefault(u => u.Id == request.Use);
        var rows = new List<(string, string?)>();
        if (request.Agreed)
        {
            if (use is null || installed.All(p => p.Id != ModuleSet.PartOf(use))) throw RpcErrors.NotFound("Use");
            if (!Now(use, installed).ContainsKey(request.SentTo)) throw RpcErrors.FailedPrecondition("Who receives that has changed since. Look at who it is now, and agree again.");
            // Only Lumen's goes to more than one: by where a conversation was begun. Another's yes is to one, and replaces the last.
            if (!ModuleSet.IsChat(use)) rows.AddRange(choices.AgreedFor(use.Id).Where(to => to != request.SentTo).Select(to => (ModelChoices.RowOf(use.Id, to), (string?)null)));
            rows.Add((ModelChoices.RowOf(use.Id, request.SentTo), request.SentTo));
        }
        // Stopping something is any adult's, told that it's there or not. So the answer is the same when it isn't: to say so would tell them what is.
        else if (use is not null) rows.Add((ModelChoices.RowOf(use.Id, request.SentTo), null));

        await settings.KeepAsync(rows, await ByAsync(context), context.CancellationToken);
        return new();
    }

    private IEnumerable<ModelUse> UsesOf(ModuleInfo part) => modules.ModelUses.Where(u => ModuleSet.PartOf(u) == part.Id);

    /// <summary>Who a use's sending would go to as things are, and from where. Lumen's goes to whoever a conversation does, wherever that was begun.</summary>
    private Dictionary<string, List<string>> Now(ModelUse use, IReadOnlyList<ModuleInfo> installed)
    {
        var to = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!ModuleSet.IsChat(use))
        {
            if (choices.For(use).Model is { } its) to[its.SentTo] = [];
            return to;
        }

        foreach (var (part, name) in installed.Where(p => modules.ChatOf(p.Id) is not null).OrderByDescending(p => p.Id == ModuleSet.PartOf(use)).Select(p => ((string?)p.Id, p.Name)).Append((null, "Home")))
        {
            if (choices.ForTalk(part).Model is not { } model) continue;
            if (!to.TryGetValue(model.SentTo, out var from)) to[model.SentTo] = from = [];
            from.Add(name);
        }

        return to;
    }

    private Contracts.Home.V1.ModelUse ToContract(ModelUse use, IReadOnlyList<ModuleInfo> installed)
    {
        var (now, answers, agreed) = (Now(use, installed), choices.For(use), choices.AgreedFor(use.Id));
        return new()
        {
            Id = use.Id, Title = use.Title, Description = use.Description, Background = use.Background, Chosen = choices.ChosenFor(use.Id) ?? "", Model = answers.Alias ?? "", SentTo = answers.Model?.SentTo ?? "",
            Recipients = { now.Select(n => new ModelRecipient { SentTo = n.Key, Agreed = agreed.Contains(n.Key), From = { n.Value } }), agreed.Where(a => !now.ContainsKey(a)).Select(a => new ModelRecipient { SentTo = a, Agreed = true }) },
            LeftOut = { ModuleSet.IsChat(use) ? LeftOut(ModuleSet.PartOf(use), installed) : [] },
        };
    }

    /// <summary>The parts a conversation begun here can't look in, as things are agreed.</summary>
    private IEnumerable<ModelLeftOut> LeftOut(string? part, IReadOnlyList<ModuleInfo> installed) => choices.ForTalk(part).Model is not { } to ? []
        : installed.Where(p => p.Id != part && modules.ChatOf(p.Id) is { } chat && !choices.Agreed(chat.Id, to.SentTo)).Select(p => new ModelLeftOut { Part = p.Id, Name = p.Name, SentTo = { choices.AgreedFor(p.Id + ".chat") } });

    private void IsThere()
    {
        if (!LumenOptions.IsSet(configuration)) throw RpcErrors.NotFound("Models");
    }

    private async Task<Guid?> ByAsync(ServerCallContext context) =>
        PeopleRules.Read(context.GetHttpContext().User) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(context.CancellationToken) : null;
}
