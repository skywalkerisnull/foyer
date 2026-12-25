using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.People;

/// <summary>The people in the household and which sign-in each one uses.</summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class PeopleGrpcService(ProsperaDbContext db, CurrentPerson current, TimeProvider clock) : PeopleService.PeopleServiceBase
{
    public override async Task<GetMeResponse> GetMe(GetMeRequest request, ServerCallContext context) => new()
    {
        Person = await current.GetAsync(context.CancellationToken) is { } person ? ToMessage(person) : null,
        SuggestedDisplayName = current.SignIn.DisplayName,
    };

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
            person = NewPerson(newName);
        }
        else
        {
            person = await FindAsync(personId!.Value, ct);
            if (person.Subject is not null) throw Taken();
        }

        (person.Issuer, person.Subject, _) = current.SignIn;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || IsUniqueViolation(ex))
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

    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var people = await db.People.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        return new() { People = { people.Select(ToMessage) } };
    }

    public override async Task<CreatePersonResponse> CreatePerson(CreatePersonRequest request, ServerCallContext context)
    {
        var person = NewPerson(ReadName("display_name", request.DisplayName));
        await db.SaveChangesAsync(context.CancellationToken);
        return new() { Person = ToMessage(person) };
    }

    public override async Task<RenamePersonResponse> RenamePerson(RenamePersonRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("id", request.Id);
        var name = ReadName("display_name", request.DisplayName);
        var person = await FindAsync(id, context.CancellationToken);
        if (person.Version != request.Version) throw RpcErrors.Stale();
        person.DisplayName = name;
        await db.SaveChangesAsync(context.CancellationToken);
        return new() { Person = ToMessage(person) };
    }

    public override async Task<DeletePersonResponse> DeletePerson(DeletePersonRequest request, ServerCallContext context)
    {
        var person = await FindAsync(RpcErrors.ParseId("id", request.Id), context.CancellationToken);
        if (person.Subject is not null) throw RpcErrors.Precondition("Someone signs in as this person. Unlink the sign-in first.");
        db.People.Remove(person);
        await db.SaveChangesAsync(context.CancellationToken);
        return new();
    }

    public override async Task<UnlinkPersonResponse> UnlinkPerson(UnlinkPersonRequest request, ServerCallContext context)
    {
        var person = await FindAsync(RpcErrors.ParseId("id", request.Id), context.CancellationToken);
        if (person.Version != request.Version) throw RpcErrors.Stale();
        (person.Issuer, person.Subject) = (null, null);
        await db.SaveChangesAsync(context.CancellationToken);
        return new() { Person = ToMessage(person) };
    }

    private PersonEntity NewPerson(string name)
    {
        var person = new PersonEntity { Id = Guid.CreateVersion7(), DisplayName = name, CreatedAt = clock.GetUtcNow() };
        db.People.Add(person);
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

    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    private static Person ToMessage(PersonEntity person) => new()
    {
        Id = person.Id.ToString(),
        DisplayName = person.DisplayName,
        HasSignIn = person.Subject is not null,
        Version = person.Version,
    };
}
