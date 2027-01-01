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

/// <summary>Choosing models, and agreeing to who each part may send things to. No tool names these methods, so no assistant can call them.
/// A part that opens only to those let in is chosen and agreed for by adults who are; to any other it isn't mentioned.</summary>
[Authorize(Policy = Policies.Adult)]
internal sealed class ModelsGrpcService(ModelChoices choices, ModuleSet modules, Gateway gateway, HouseholdSettings settings, LettingIn letting, HomeDbContext db, IConfiguration configuration, ISettings reader, Services.ServiceStore services) : ModelsService.ModelsServiceBase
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
            Checked = answering, On = reader.Get(LumenSettings.On), Chosen = choices.ChosenFor(ModelChoices.Home) ?? "", Model = choices.ForTalk(null).Alias ?? "",
            Parts = { installed.Where(p => UsesOf(p).Any()).Select(p => ToContract(p, installed)) },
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
        var uses = modules.ModelUses.Where(u => ModuleSet.PartOf(u) == request.Part).ToList();
        if (request.Agreed)
        {
            if (uses.Count == 0 || installed.FirstOrDefault(p => p.Id == request.Part) is not { } part) throw RpcErrors.NotFound("Part");
            if (!Now(part, installed).Any(r => r.SentTo == request.SentTo)) throw RpcErrors.FailedPrecondition("Who receives that has changed since. Look at who it is now, and agree again.");
        }

        // Stopping something is any adult's, told that it's there or not. So the answer is the same when it isn't: to say so would tell them what is.
        await settings.KeepAsync(uses.Count == 0 ? [] : [(ModelChoices.RowOf(request.Part, request.SentTo), request.Agreed ? ModelChoices.Yes(request.SentTo, uses.Where(u => request.Uses.Contains(u.Id))) : null)], await ByAsync(context), context.CancellationToken,
            request.Agreed && uses.Count > 0 ? async (db, ct) =>
            {
                // Who receives it was looked at by what this container has, which may be a moment old.
                if (!await services.StillGatewayAsync(db, LumenOptions.Of(configuration).BaseUrl.Trim(), request.SentTo, ct)) throw RpcErrors.FailedPrecondition("Who receives that has changed since. Look at who it is now, and agree again.");
            }
            : null);
        return new();
    }

    private IEnumerable<ModelUse> UsesOf(ModuleInfo part) => modules.ModelUses.Where(u => ModuleSet.PartOf(u) == part.Id);

    /// <summary>Who a part would send to as things are. Its Lumen goes to whoever a conversation does, wherever that was begun.</summary>
    private List<ModelRecipient> Now(ModuleInfo part, IReadOnlyList<ModuleInfo> installed)
    {
        var to = new List<ModelRecipient>();
        foreach (var use in UsesOf(part))
        {
            if (!ModuleSet.IsChat(use))
            {
                if (choices.For(use).Model is { } its) Of(its, use);
                continue;
            }

            foreach (var (from, name) in installed.Where(p => modules.ChatOf(p.Id) is not null).OrderByDescending(p => p.Id == part.Id).Select(p => ((string?)p.Id, p.Name)).Append((null, "Home")))
            {
                if (choices.ForTalk(from).Model is { } model) Of(model, use).From.Add(name);
            }
        }

        return to;

        ModelRecipient Of(Model model, ModelUse use)
        {
            if (to.FirstOrDefault(r => r.SentTo == model.SentTo) is not { } one) to.Add(one = new() { SentTo = model.SentTo });
            if (!one.Uses.Contains(use.Id)) one.Uses.Add(use.Id);
            return one;
        }
    }

    private PartModels ToContract(ModuleInfo part, IReadOnlyList<ModuleInfo> installed)
    {
        var (to, agreed) = (Now(part, installed), choices.AgreedFor(part.Id));
        to.AddRange(agreed.Where(a => to.All(r => r.SentTo != a)).Select(a => new ModelRecipient { SentTo = a }).ToList());
        foreach (var one in to.Where(r => agreed.Contains(r.SentTo)))
        {
            one.Agreed = true;
            one.Added.Add(choices.AddedSince(part.Id, one.SentTo).Select(u => u.Id));
        }

        return new()
        {
            Id = part.Id, Name = part.Name, Chosen = choices.ChosenFor(part.Id) ?? "", Uses = { UsesOf(part).Select(ToContract) }, Recipients = { to },
            LeftOut = { modules.ChatOf(part.Id) is null ? [] : LeftOut(part.Id, installed) },
        };
    }

    private Contracts.Home.V1.ModelUse ToContract(ModelUse use)
    {
        var answers = choices.For(use);
        return new() { Id = use.Id, Title = use.Title, Description = use.Description, Background = use.Background, Chosen = choices.ChosenFor(use.Id) ?? "", Model = answers.Alias ?? "", SentTo = answers.Model?.SentTo ?? "" };
    }

    /// <summary>The parts a conversation begun here can't look in, as things are agreed.</summary>
    private IEnumerable<ModelLeftOut> LeftOut(string? part, IReadOnlyList<ModuleInfo> installed) => choices.ForTalk(part).Model is not { } to ? []
        : installed.Where(p => p.Id != part && modules.ChatOf(p.Id) is { } chat && !choices.Agreed(chat, to.SentTo)).Select(p => new ModelLeftOut { Part = p.Id, Name = p.Name, SentTo = { choices.AgreedFor(p.Id) } });

    private void IsThere()
    {
        if (!LumenOptions.IsSet(configuration)) throw RpcErrors.NotFound("Models");
    }

    private async Task<Guid?> ByAsync(ServerCallContext context) =>
        PeopleRules.Read(context.GetHttpContext().User) is { } signIn ? await db.People.Where(p => p.Subject == signIn.Subject).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(context.CancellationToken) : null;
}
