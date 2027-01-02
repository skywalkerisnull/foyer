using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
internal sealed class PeopleGrpcService(HomeDbContext db, LettingIn letting, HouseholdRecords records, PersonDirectory directory, SignIns signIns, TimeProvider clock) : PeopleService.PeopleServiceBase
{
    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var people = await db.People.AsNoTracking().OrderBy(p => p.Role).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        var unconfirmed = await db.SignIns.AsNoTracking().Where(s => s.Unconfirmed).ToDictionaryAsync(s => s.PersonId, context.CancellationToken);
        var say = unconfirmed.Count > 0 ? await MaySayAsync(context) : null;
        return new ListPeopleResponse { People = { people.Select(p => ToContract(p, context, unconfirmed.GetValueOrDefault(p.Id), say)) } };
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
        var entity = await FindAsync(request.Person?.Id ?? "", context.CancellationToken);
        var colour = entity.Colour;
        Apply(entity, request.Person);
        if (entity.Colour == 0) entity.Colour = colour;
        await records.WriteAsync(entity, null, context.CancellationToken);
        await SaveAsync(entity.Name, context.CancellationToken);
        return new UpdatePersonResponse { Person = await SayAsync(entity, context) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<DeletePersonResponse> DeletePerson(DeletePersonRequest request, ServerCallContext context)
    {
        var entity = await FindAsync(request.Id, context.CancellationToken);
        if (entity.Subject is not null && entity.Subject == Me(context)) throw RpcErrors.Invalid("id", "You can't remove yourself.");
        var me = await directory.EnsureAsync(SignInOf(context), context.CancellationToken);
        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);
        await PersonDirectory.OneAtATimeAsync(db, context.CancellationToken);
        await signIns.MustSayAsync(me, context.GetHttpContext().User, context.CancellationToken);
        if (await letting.RemovalStoppedByAsync(entity.Id, Me(context), context.CancellationToken) is { } part) throw RpcErrors.Invalid("id", $"Only an adult who's in {part} can remove {entity.Name}.");
        db.People.Remove(entity);
        await db.SaveChangesAsync(context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return new DeletePersonResponse();
    }

    [BeforeSayingWho]
    public override async Task<GetSignInResponse> GetSignIn(GetSignInRequest request, ServerCallContext context)
    {
        var (answer, couldBe) = await directory.LookAsync(SignInOf(context), context.CancellationToken);
        return new()
        {
            State = answer switch { SignInAnswer.Known => SignInState.Known, SignInAnswer.Asks => SignInState.Asking, SignInAnswer.New => SignInState.New, _ => SignInState.Refused },
            People = { couldBe.Select(p => ToContract(p, context, null, null)) },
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
        return new() { Person = await SayAsync(await signIns.MoveAsync(IdOf(request.Id), to, me, context.GetHttpContext().User, context.CancellationToken), context) };
    }

    private static SignIn SignInOf(ServerCallContext context) => PeopleRules.Read(context.GetHttpContext().User) ?? throw RpcErrors.PermissionDenied("Sign in as someone in the household.");

    /// <summary>Whose a sign-in is, is for people to say.</summary>
    private static void NotAnAssistant(ServerCallContext context)
    {
        if (context.GetHttpContext().User.IsAssistant()) throw RpcErrors.PermissionDenied("Open Foyer in a browser to say whose a sign-in is.");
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
        return ToContract(p, context, unconfirmed, unconfirmed is null ? null : await MaySayAsync(context));
    }

    /// <summary>Whether the caller may confirm their own sign-in, and others'.</summary>
    private async Task<(bool Own, bool Others)?> MaySayAsync(ServerCallContext context)
    {
        var (user, ct) = (context.GetHttpContext().User, context.CancellationToken);
        if (!user.IsAdult() || user.IsAssistant() || await db.People.AsNoTracking().FirstOrDefaultAsync(p => p.Subject != null && p.Subject == Me(context), ct) is not { } me) return null;
        return (await signIns.MaySayAsync(me.Id, me, user, ct), await signIns.MaySayAsync(null, me, user, ct));
    }

    private static Person ToContract(PersonEntity p, ServerCallContext context, SignInEntity? unconfirmed, (bool Own, bool Others)? say)
    {
        var mine = p.Subject is not null && p.Subject == Me(context);
        var yours = unconfirmed is not null && say is { } may && (mine ? may.Own : may.Others);
        return new()
        {
            Id = p.Id.ToString(), Name = p.Name, Role = (HouseholdRole)p.Role, Colour = p.Colour, HasSignIn = p.Subject is not null, IsMe = mine,
            BirthYear = p.BirthYear ?? 0, NeverSignsIn = p.NeverSignsIn,
            SignInUnconfirmed = unconfirmed is not null, YoursToConfirm = yours, SignedInAs = yours ? unconfirmed!.LinkedBy ?? "" : "", SignedInUsername = yours ? unconfirmed!.Username ?? "" : "",
            SaysNew = unconfirmed is not null && SignInRules.IsNew(p.CreatedAt, unconfirmed.LinkedAt),
        };
    }
}
