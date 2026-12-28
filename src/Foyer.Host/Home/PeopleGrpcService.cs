using Foyer.Contracts.Home.V1;
using Foyer.Host.Data;
using Foyer.Host.Infrastructure;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Foyer.Host.Home;

[Authorize(Policy = Policies.Member)]
public sealed class PeopleGrpcService(HomeDbContext db, LettingIn letting, HouseholdRecords records, TimeProvider clock) : PeopleService.PeopleServiceBase
{
    public override async Task<ListPeopleResponse> ListPeople(ListPeopleRequest request, ServerCallContext context)
    {
        var people = await db.People.AsNoTracking().OrderBy(p => p.Role).ThenBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(context.CancellationToken);
        var me = Me(context);
        return new ListPeopleResponse { People = { people.Select(p => ToContract(p, me)) } };
    }

    public override async Task<GetPersonResponse> GetPerson(GetPersonRequest request, ServerCallContext context) =>
        new() { Person = ToContract(await FindAsync(request.Id, context.CancellationToken), Me(context)) };

    [Authorize(Policy = Policies.Adult)]
    public override async Task<CreatePersonResponse> CreatePerson(CreatePersonRequest request, ServerCallContext context)
    {
        var entity = new PersonEntity { Id = Guid.CreateVersion7(), Name = "", NameKey = "", CreatedAt = clock.GetUtcNow() };
        Apply(entity, request.Person);
        if (entity.Colour == 0) entity.Colour = PeopleRules.NextColour(await db.People.Select(p => p.Colour).ToListAsync(context.CancellationToken));
        db.People.Add(entity);
        await records.WriteAsync(entity, null, context.CancellationToken);
        await SaveAsync(entity.Name, context.CancellationToken);
        return new CreatePersonResponse { Person = ToContract(entity, Me(context)) };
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
        return new UpdatePersonResponse { Person = ToContract(entity, Me(context)) };
    }

    [Authorize(Policy = Policies.Adult)]
    public override async Task<DeletePersonResponse> DeletePerson(DeletePersonRequest request, ServerCallContext context)
    {
        var entity = await FindAsync(request.Id, context.CancellationToken);
        if (entity.Subject is not null && entity.Subject == Me(context)) throw RpcErrors.Invalid("id", "You can't remove yourself.");
        await using var transaction = await db.Database.BeginTransactionAsync(context.CancellationToken);
        if (await letting.RemovalStoppedByAsync(entity.Id, Me(context), context.CancellationToken) is { } part) throw RpcErrors.Invalid("id", $"Only an adult who's in {part} can remove {entity.Name}.");
        db.People.Remove(entity);
        await db.SaveChangesAsync(context.CancellationToken);
        await transaction.CommitAsync(context.CancellationToken);
        return new DeletePersonResponse();
    }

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

    private static Person ToContract(PersonEntity p, string? me) => new()
    {
        Id = p.Id.ToString(), Name = p.Name, Role = (HouseholdRole)p.Role, Colour = p.Colour, HasSignIn = p.Subject is not null, IsMe = p.Subject is not null && p.Subject == me,
        BirthYear = p.BirthYear ?? 0, NeverSignsIn = p.NeverSignsIn,
    };
}
