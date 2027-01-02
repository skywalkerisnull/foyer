using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Auth;
using Foyer.Host.Infrastructure;
using Foyer.Host.Parts;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
internal sealed class PeopleGrpcService(HomeDbContext db, Merging merging, HouseholdRecords records, PersonDirectory directory, SignIns signIns, ChangingPeople changing, PartsStore parts, IConfiguration configuration, TimeProvider clock) : PeopleService.PeopleServiceBase
{
    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var people = await db.People.AsNoTracking().OrderBy(p => p.Role).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        var unconfirmed = await db.SignIns.AsNoTracking().Where(s => s.Unconfirmed).ToDictionaryAsync(s => s.PersonId, context.CancellationToken);
        var say = unconfirmed.Count > 0 ? await MaySayAsync(context) : null;
        var merged = await MergedAsync(unconfirmed.Keys, context.CancellationToken);
        return new ListPeopleResponse { People = { people.Select(p => ToContract(p, context, unconfirmed.GetValueOrDefault(p.Id), say, merged[p.Id])) } };
    }

    public override async Task<GetPersonResponse> GetPerson(GetPersonRequest request, ServerCallContext context) =>
        new() { Person = await SayAsync(await FindAsync(request.Id, context.CancellationToken), context) };

    [Authorize(Policy = Policies.Adult)]
    public override async Task<CreatePersonResponse> CreatePerson(CreatePersonRequest request, ServerCallContext context)
    {
        // They're somebody themselves before they add another, who could otherwise be them.
        await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        var entity = new PersonEntity { Id = Guid.CreateVersion7(), Name = "", NameKey = "", CreatedAt = clock.GetUtcNow() };
        Apply(entity, request.Person);
        if (entity.Colour == 0) entity.Colour = PeopleRules.NextColour(await db.People.Select(p => p.Colour).ToListAsync(context.CancellationToken));
        db.People.Add(entity);
        await records.WriteAsync(entity, null, context.CancellationToken);
        await SaveAsync(entity.Name, context.CancellationToken);
        return new CreatePersonResponse { Person = await SayAsync(entity, context) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<UpdatePersonResponse> UpdatePerson(UpdatePersonRequest request, ServerCallContext context)
    {
        if (FoyerAuthOptions.IsOwnProvider(configuration)) return await UpdateInTurnAsync(request, context);
        var entity = await FindAsync(request.Person?.Id ?? "", context.CancellationToken);
        var colour = entity.Colour;
        Apply(entity, request.Person);
        if (entity.Colour == 0) entity.Colour = colour;
        await records.WriteAsync(entity, null, context.CancellationToken);
        await SaveAsync(entity.Name, context.CancellationToken);
        return new UpdatePersonResponse { Person = await SayAsync(entity, context) };
    }

    /// <summary>With Foyer's own accounts, where an adult here is what says who's an adult.</summary>
    private async Task<UpdatePersonResponse> UpdateInTurnAsync(UpdatePersonRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var me = await directory.EnsureAsync(SignInOf(context), ct);
        // In turn with whatever else says who's who, or two adults could each make the other a child.
        await using var turn = await changing.BeginAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PersonDirectory.OneAtATimeAsync(db, ct);
        db.ChangeTracker.Clear();
        var entity = await FindAsync(request.Person?.Id ?? "", ct);
        var (colour, role) = (entity.Colour, entity.Role);
        Apply(entity, request.Person);
        if (entity.Colour == 0) entity.Colour = colour;
        if (entity.Role != role)
        {
            // It says what they may do.
            NotAnAssistant(context);
            await signIns.MustSayAsync(me, context.GetHttpContext().User, ct);
            await signIns.SayKindAsync(entity, entity.Role, me, ct);
        }

        await records.WriteAsync(entity, null, ct);
        await SaveAsync(entity.Name, ct);
        await transaction.CommitAsync(ct);
        if (entity.Role != role) parts.Forget();
        return new UpdatePersonResponse { Person = await SayAsync(entity, context) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<DeletePersonResponse> DeletePerson(DeletePersonRequest request, ServerCallContext context)
    {
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        await merging.RemoveAsync(IdOf(request.Id), me, context.GetHttpContext().User, context.CancellationToken);
        return new DeletePersonResponse();
    }

    [BeforeSayingWho]
    public override async Task<GetSignInResponse> GetSignIn(GetSignInRequest request, ServerCallContext context)
    {
        var (answer, couldBe) = await directory.LookAsync(SignInOf(context), context.CancellationToken);
        return new()
        {
            State = answer switch { SignInAnswer.Known => SignInState.Known, SignInAnswer.Asks => SignInState.Asking, SignInAnswer.New => SignInState.New, _ => SignInState.Refused },
            People = { couldBe.Select(p => ToContract(p, context, null, null, [])) },
        };
    }

    [BeforeSayingWho]
    public override async Task<ChoosePersonResponse> ChoosePerson(ChoosePersonRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var chosen = request.PersonId.Length == 0 ? (Guid?)null : Guid.TryParse(request.PersonId, out var id) ? id : throw RpcErrors.Invalid("person_id", "Choose one of them.");
        return new() { Person = await SayAsync(await signIns.ChooseAsync(SignInOf(context), chosen, context.CancellationToken), context) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<ConfirmSignInResponse> ConfirmSignIn(ConfirmSignInRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        return new() { Person = await SayAsync(await signIns.ConfirmAsync(IdOf(request.Id), me, context.GetHttpContext().User, context.CancellationToken), context) };
    }

    // Anyone may give up a place that's only their own word (SignIns.MoveAsync has the rest).
    public override async Task<MoveSignInResponse> MoveSignIn(MoveSignInRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        var to = request.ToId.Length == 0 ? (Guid?)null : Guid.TryParse(request.ToId, out var id) ? id : throw RpcErrors.Invalid("to_id", "Choose somebody in the household.");
        return new() { Person = await SayAsync(await merging.MoveSignInAsync(IdOf(request.Id), to, me, context.GetHttpContext().User, context.CancellationToken), context) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<MergePeopleResponse> MergePeople(MergePeopleRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        var kept = await merging.MergeAsync(IdOf(request.Id), IdOf(request.OtherId), me, context.GetHttpContext().User, context.CancellationToken);
        return kept is null ? new() { Waits = true } : new() { Person = await SayAsync(kept, context) };
    }

    // Nothing for one who isn't an adult who may say, rather than a refusal: Home asks for everyone.
    public override async Task<ListMergesResponse> ListMerges(ListMergesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var response = new ListMergesResponse();
        if (await MaySayAsync(context) is not { Others: true }) return response;
        var (waiting, begun) = (await merging.WaitingAsync(ct), await merging.UnfinishedAsync(ct));
        if (waiting.Count + begun.Count == 0) return response;
        var people = await db.People.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var me = people.Values.First(p => p.Subject == Me(context)).Id;
        foreach (var half in begun)
        {
            if (!people.TryGetValue(half.PersonId, out var keep) || !people.TryGetValue(half.OtherId, out var other)) continue;
            response.Merges.Add(new Merge
            {
                Id = half.Id.ToString(), KeepId = keep.Id.ToString(), KeepName = keep.Name, OtherId = other.Id.ToString(), OtherName = other.Name, AskedBy = half.ByName, YoursToAnswer = true, SomebodyCanAnswer = true, Unfinished = true,
            });
        }

        var merged = await MergedAsync([.. waiting.SelectMany(w => new[] { w.Asked.KeepId, w.Asked.OtherId })], ct);
        var signed = await db.SignIns.AsNoTracking().ToDictionaryAsync(s => s.PersonId, ct);
        foreach (var (asked, somebody) in waiting)
        {
            // Gone since they were read.
            if (!people.TryGetValue(asked.KeepId, out var keep) || !people.TryGetValue(asked.OtherId, out var other) || !people.TryGetValue(asked.AskedBy, out var by)) continue;
            response.Merges.Add(new Merge
            {
                Id = asked.Id.ToString(), KeepId = keep.Id.ToString(), KeepName = keep.Name, OtherId = other.Id.ToString(), OtherName = other.Name, AskedBy = by.Name,
                YoursToAnswer = MergeRules.MayAnswer(asked, me), SomebodyCanAnswer = somebody,
                Merged = { new[] { keep, other }.SelectMany(p => merged[p.Id].Select(m => Note(m, p.Name, signed.GetValueOrDefault(asked.KeepId) ?? signed.GetValueOrDefault(asked.OtherId)))) },
            });
        }

        return response;
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<ApproveMergeResponse> ApproveMerge(ApproveMergeRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        return new() { Person = await SayAsync(await merging.ApproveAsync(IdOf(request.Id), me, context.GetHttpContext().User, context.CancellationToken), context) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<DropMergeResponse> DropMerge(DropMergeRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        await merging.DropAsync(IdOf(request.Id), me, context.GetHttpContext().User, context.CancellationToken);
        return new();
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<ListPeopleToLinkResponse> ListPeopleToLink(ListPeopleToLinkRequest request, ServerCallContext context)
    {
        var said = await merging.ToLinkAsync(context.GetHttpContext().User, context.CancellationToken);
        return new()
        {
            People = { said.SelectMany(p => (p.Answer ?? []).Select(them => new PersonToLink { Part = p.Part.Id, Id = them.Id, Name = them.Name })) },
            NotAnswering = { said.Where(p => p.Answer is null).Select(p => p.Part.Id) },
        };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<LinkPersonResponse> LinkPerson(LinkPersonRequest request, ServerCallContext context)
    {
        NotAnAssistant(context);
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        await merging.LinkAsync(request.Part, request.Id, Guid.TryParse(request.PersonId, out var id) ? id : throw RpcErrors.Invalid("person_id", "Choose somebody in the household."), me, context.GetHttpContext().User, context.CancellationToken);
        return new();
    }

    private static SignIn SignInOf(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household.");

    /// <summary>Whose a sign-in is, and who's an adult, is for people to say.</summary>
    private static void NotAnAssistant(ServerCallContext context)
    {
        if (context.GetHttpContext().User.IsAssistant()) throw RpcErrors.PermissionDenied("Open Foyer in a browser to say who's who.");
    }

    private static Guid IdOf(string id) => Guid.TryParse(id, out var key) ? key : throw RpcErrors.NotFound("Person");

    private static string? Me(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User)?.Subject;

    private async Task<PersonEntity> FindAsync(string id, CancellationToken ct) =>
        Guid.TryParse(id, out var key) && await db.People.FirstOrDefaultAsync(p => p.Id == key, ct) is { } person ? person : throw RpcErrors.NotFound("Person");

    private void Apply(PersonEntity entity, Person? input)
    {
        var errors = new Dictionary<string, string>();
        var name = input?.Name.Trim() ?? "";
        if (name.Length is 0 or > PeopleRules.NameMax) errors["name"] = name.Length == 0 ? "Enter a name." : $"Use {PeopleRules.NameMax} characters or fewer.";
        if (input?.Role is not (HouseholdRole.Adult or HouseholdRole.Child)) errors["role"] = "Choose adult or child.";
        if (input?.Colour is < 0 or > PeopleRules.Colours) errors["colour"] = "Choose one of the colours.";
        // Next year too: it may have begun here and not yet by the server's clock.
        if (input is { HasBirthYear: true } && !PeopleRules.IsBirthYear(input.BirthYear, clock.GetUtcNow().Year + 1)) errors["birth_year"] = "Enter the year they were born, like 2019.";
        if (input is { HasNeverSignsIn: true, NeverSignsIn: true } && entity.Subject is not null) errors["never_signs_in"] = $"{entity.Name} signs in already.";
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        entity.Name = name;
        entity.NameKey = PeopleRules.NameKey(name);
        entity.Role = (short)input!.Role;
        entity.Colour = (short)input.Colour;
        // Said nothing about, they stay as they are.
        if (input.HasBirthYear) entity.BirthYear = input.BirthYear == 0 ? null : (short)input.BirthYear;
        if (input.HasNeverSignsIn) entity.NeverSignsIn = input.NeverSignsIn;
        entity.UpdatedAt = clock.GetUtcNow();
    }

    private async Task SaveAsync(string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw RpcErrors.Invalid("name", $"There's already someone called {name}.");
        }
    }

    private async Task<Person> SayAsync(PersonEntity p, ServerCallContext context)
    {
        var unconfirmed = await db.SignIns.AsNoTracking().FirstOrDefaultAsync(s => s.PersonId == p.Id && s.Unconfirmed, context.CancellationToken);
        return unconfirmed is null ? ToContract(p, context, null, null, []) : ToContract(p, context, unconfirmed, await MaySayAsync(context), (await MergedAsync([p.Id], context.CancellationToken))[p.Id]);
    }

    /// <summary>Who has been made the same person as each of these, the first first.</summary>
    private async Task<ILookup<Guid, MergeEntity>> MergedAsync(IReadOnlyCollection<Guid> people, CancellationToken ct) =>
        (people.Count == 0 ? [] : await db.Merges.AsNoTracking().Where(m => people.Contains(m.PersonId)).OrderBy(m => m.At).ToListAsync(ct)).ToLookup(m => m.PersonId);

    /// <param name="asking">The sign-in that's to have it.</param>
    private static MergeNote Note(MergeEntity m, string into, SignInEntity? asking) =>
        new() { Name = m.OtherName, Into = into, By = m.ByName, ByThem = asking is not null && SignInRules.DidIt(m, asking), At = m.At.ToTimestamp() };

    /// <summary>Whether the caller may confirm their own sign-in, and others'.</summary>
    private async Task<(bool Own, bool Others)?> MaySayAsync(ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        if (!user.IsAdult() || user.IsAssistant() || await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Subject != null && p.Subject == Me(context), ct) is not { } me) return null;
        return (await signIns.MaySayAsync(me.Id, me, user, ct), await signIns.MaySayAsync(null, me, user, ct));
    }

    private static Person ToContract(PersonEntity p, ServerCallContext context, SignInEntity? unconfirmed, (bool Own, bool Others)? say, IEnumerable<MergeEntity> merged)
    {
        var mine = p.Subject is not null && p.Subject == Me(context);
        var yours = unconfirmed is not null && say is { } may && (mine ? may.Own : may.Others);
        return new()
        {
            Id = p.Id.ToString(), Name = p.Name, Role = (HouseholdRole)p.Role, Colour = p.Colour, HasSignIn = p.Subject is not null, IsMe = mine,
            BirthYear = p.BirthYear ?? 0, NeverSignsIn = p.NeverSignsIn,
            SignInUnconfirmed = unconfirmed is not null, YoursToConfirm = yours, SignedInAs = yours ? unconfirmed!.LinkedBy ?? "" : "", SignedInUsername = yours ? unconfirmed!.Username ?? "" : "",
            Merged = { yours ? merged.Select(m => Note(m, p.Name, unconfirmed)) : [] },
            SaysNew = unconfirmed is not null && SignInRules.IsNew(p.CreatedAt, unconfirmed.LinkedAt),
        };
    }
}
