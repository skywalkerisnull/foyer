using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Assistant;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.People;

/// <summary>The people in the household and which sign-in each one uses.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class PeopleGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, TimeProvider clock, HouseholdClock household, IPeople foyer) : PeopleService.PeopleServiceBase
{
    public override async Task<GetMeResponse> GetMe(GetMeRequest request, ServerCallContext context)
    {
        var person = await current.GetAsync(context.CancellationToken);
        if (person is not null) await ProsperaPeople.SayWhoAsync(db, foyer, context.GetHttpContext().User, person, context.CancellationToken);
        return new() { Person = person is null ? null : ToMessage(person), SuggestedDisplayName = current.SignIn.DisplayName };
    }

    public override async Task<LinkMeResponse> LinkMe(LinkMeRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        Guid? personId = null;
        string? newName = null;
        switch (request.ChoiceCase)
        {
            case LinkMeRequest.ChoiceOneofCase.PersonId:
                personId = RpcErrors.ParseId("person_id", request.PersonId);
                break;
            case LinkMeRequest.ChoiceOneofCase.NewDisplayName:
                newName = ReadName("new_display_name", request.NewDisplayName);
                break;
            default:
                throw RpcErrors.Invalid("person_id", "Choose who you are.");
        }

        if (await AlreadyLinkedAsync() is { } linked) return linked;

        PersonEntity person;
        if (newName is not null)
        {
            person = await NewPersonAsync(newName, ct);
        }
        else
        {
            person = await FindAsync(personId!.Value, ct);
            if (person.Subject is not null) throw Taken();
        }

        var before = newName is null ? Describe(person) : [];
        (person.Issuer, person.Subject, _) = current.SignIn;
        // Unlinking ended it. If one were left all the same, this sign-in didn't give it.
        if (await db.AssistantAgreements.FindAsync([person.Id], ct) is { } left) db.AssistantAgreements.Remove(left);
        current.Became(person);
        changes.Record(RecordTypes.Person, person.Id, newName is null ? "linked" : "created", FieldChange.Between(before, Describe(person)));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || RpcErrors.IsDuplicate(ex))
        {
            // Something else was saved first: this same choice (a double click), another choice by this sign-in, or a
            // change to the person chosen.
            db.ChangeTracker.Clear();
            if (await AlreadyLinkedAsync() is { } saved) return saved;
            throw personId is { } id && (await FindAsync(id, ct)).Subject is not null ? Taken() : RpcErrors.Stale();
        }

        return new() { Person = ToMessage(person) };

        // The person this sign-in already has, when that is who was asked for; refused when it is someone else.
        async Task<LinkMeResponse?> AlreadyLinkedAsync()
        {
            if (await current.GetAsync(ct) is not { } me) return null;
            return me.Id == personId || me.DisplayName == newName
                ? new LinkMeResponse { Person = ToMessage(me) }
                : throw RpcErrors.Precondition("Your sign-in is already linked to someone else.");
        }

        static RpcException Taken() => RpcErrors.Precondition("Someone else's sign-in is already linked to this person.");
    }

    [AssistantMayRead]
    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var people = await db.People.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        return new() { People = { people.Select(ToMessage) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreatePersonResponse> CreatePerson(CreatePersonRequest request, ServerCallContext context)
    {
        await current.GetAsync(context.CancellationToken);
        var person = await NewPersonAsync(ReadName("display_name", request.DisplayName), context.CancellationToken);
        changes.Record(RecordTypes.Person, person.Id, "created", FieldChange.Between([], Describe(person)));
        await db.SaveChangesAsync(context.CancellationToken);
        return new() { Person = ToMessage(person) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RenamePersonResponse> RenamePerson(RenamePersonRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("id", request.Id);
        var name = ReadName("display_name", request.DisplayName);
        var person = await FindAsync(id, context.CancellationToken);
        if (person.Version != request.Version) throw RpcErrors.Stale();
        if (person.DisplayName == name) return new() { Person = ToMessage(person) };
        await current.GetAsync(context.CancellationToken);
        changes.Record(RecordTypes.Person, person.Id, "changed", [new("display_name", person.DisplayName, name)]);
        person.DisplayName = name;
        await db.SaveChangesAsync(context.CancellationToken);
        return new() { Person = ToMessage(person) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeletePersonResponse> DeletePerson(DeletePersonRequest request, ServerCallContext context)
    {
        var person = await FindAsync(RpcErrors.ParseId("id", request.Id), context.CancellationToken);
        if (person.Subject is not null) throw RpcErrors.Precondition("Someone signs in as this person. They have to unlink their sign-in first.");
        await current.GetAsync(context.CancellationToken);
        changes.Record(RecordTypes.Person, person.Id, "deleted", FieldChange.Between(Describe(person), []));
        db.People.Remove(person);
        try
        {
            await db.SaveChangesAsync(context.CancellationToken);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsBrokenReference(ex))
        {
            throw RpcErrors.Precondition("This person owns an account. Change its owners first.");
        }

        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UnlinkPersonResponse> UnlinkPerson(UnlinkPersonRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.LockPeopleAsync(ct);
        var person = await FindAsync(RpcErrors.ParseId("id", request.Id), ct);
        if (person.Version != request.Version) throw RpcErrors.Stale();
        if (person.Subject is null) return new() { Person = ToMessage(person) };
        if ((await current.GetAsync(ct))?.Id != person.Id) throw RpcErrors.Precondition("Only they can unlink their own sign-in.");
        var before = Describe(person);
        (person.Issuer, person.Subject, person.HomePersonId) = (null, null, null);
        // Nobody can speak for them now. What is theirs is left out of what others' assistants see, as for anyone who hasn't agreed.
        var agreement = await db.AssistantAgreements.SingleOrDefaultAsync(a => a.PersonId == person.Id, ct);
        if (agreement is not null) db.AssistantAgreements.Remove(agreement);
        changes.Record(RecordTypes.Person, person.Id, "unlinked", FieldChange.Between(before, Describe(person)));
        if (agreement is not null) changes.Record(RecordTypes.Assistant, person.Id, "stopped_by_unlinking", [new("person", person.DisplayName, null)]);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Person = ToMessage(person) };
    }

    private async Task<PersonEntity> NewPersonAsync(string name, CancellationToken ct)
    {
        var person = new PersonEntity { Id = Guid.CreateVersion7(), DisplayName = name, CreatedAt = clock.GetUtcNow() };
        db.People.Add(person);
        db.Budgets.Add(BudgetSetup.For(person, await new WeekRule(db).WeekStartAsync(household.Today(), ct)));
        return person;
    }

    private async Task<PersonEntity> FindAsync(Guid id, CancellationToken ct) =>
        await db.People.SingleOrDefaultAsync(p => p.Id == id, ct) ?? throw RpcErrors.NotFound("Person");

    private static string ReadName(string field, string value)
    {
        var name = value.Trim();
        if (name.Length == 0) throw RpcErrors.Invalid(field, "Enter a name.");
        if (name.Length > PersonEntity.DisplayNameMax) throw RpcErrors.Invalid(field, $"Use at most {PersonEntity.DisplayNameMax} characters.");
        if (name.Any(char.IsControl)) throw RpcErrors.Invalid(field, "Use one line of ordinary text.");
        return name;
    }

    /// <summary>What the change record keeps about a person. Which sign-in it is stays out of it.</summary>
    private static RecordedField[] Describe(PersonEntity person) =>
        [new("display_name", person.DisplayName), new("sign_in", person.Subject is null ? null : "linked")];

    private static Person ToMessage(PersonEntity person) => new()
    {
        Id = person.Id.ToString(),
        DisplayName = person.DisplayName,
        HasSignIn = person.Subject is not null,
        Version = person.Version,
    };
}
