using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Plans.V1;
using Mise.Server.Auth;
using Mise.Server.Data;
using Mise.Server.Infrastructure;
using Npgsql;

namespace Mise.Server.Plans;

/// <summary>Hand-written handlers behind the generated <c>PizzaService</c> base: pizzas kept by name.</summary>
[Authorize(Policy = MisePolicies.Member)]
public sealed class PizzaGrpcService(MiseDbContext db, TimeProvider clock, ISettings settings) : PizzaService.PizzaServiceBase
{
    private const int MostKept = 200;

    public override async Task<ListSavedPizzasResponse> ListSavedPizzas(ListSavedPizzasRequest request, ServerCallContext context)
    {
        Guid? of = request.SavedMealId.Length == 0 ? null : Guid.TryParse(request.SavedMealId, out var meal) ? meal : throw RpcErrors.NotFound("Saved meal");
        var pizzas = await Kept().Where(p => p.SavedMealId == of).AsNoTracking().Include(p => p.Toppings).ToListAsync(context.CancellationToken);
        var made = await FavouriteMade.ReadAsync(db, pizzas, context.CancellationToken);
        return new ListSavedPizzasResponse { SavedPizzas = { pizzas.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Select(p => PizzaRules.ToSaved(p, made[p.Id])) } };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<CreateSavedPizzaResponse> CreateSavedPizza(CreateSavedPizzaRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var (pizza, made) = await CheckAsync(request.SavedPizza, null, ct);
        if (await Kept().CountAsync(ct) >= MostKept) throw RpcErrors.FailedPrecondition($"That's {MostKept} pizzas kept already: remove one first.");
        db.Pizzas.Add(pizza);
        Say(pizza, made);
        await SaveAsync(pizza.Name, ct);
        return new CreateSavedPizzaResponse { SavedPizza = await NowAsync(pizza, ct) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<UpdateSavedPizzaResponse> UpdateSavedPizza(UpdateSavedPizzaRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = ParseId(request.SavedPizza?.Id);
        var pizza = await Kept().Include(p => p.Toppings).FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw RpcErrors.NotFound("Saved pizza");
        var (changed, made) = await CheckAsync(request.SavedPizza, id, ct);
        (pizza.Name, pizza.NameKey, pizza.WrittenMm) = (changed.Name, changed.NameKey, changed.WrittenMm);
        db.PizzaToppings.RemoveRange(pizza.Toppings);
        pizza.Toppings.Clear();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await SaveAsync(pizza.Name, ct);
        foreach (var topping in changed.Toppings) topping.PizzaId = pizza.Id;
        db.PizzaToppings.AddRange(changed.Toppings);
        await db.PizzaMade.Where(m => m.PizzaId == pizza.Id).ExecuteDeleteAsync(ct);
        Say(pizza, made);
        await SaveAsync(pizza.Name, ct);
        await tx.CommitAsync(ct);
        return new UpdateSavedPizzaResponse { SavedPizza = await NowAsync(pizza, ct) };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<DeleteSavedPizzaResponse> DeleteSavedPizza(DeleteSavedPizzaRequest request, ServerCallContext context)
    {
        var id = ParseId(request.Id);
        if (await Kept().Where(p => p.Id == id).ExecuteDeleteAsync(context.CancellationToken) == 0) throw RpcErrors.NotFound("Saved pizza");
        return new DeleteSavedPizzaResponse();
    }

    public override async Task<ListStarterPizzasResponse> ListStarterPizzas(ListStarterPizzasRequest request, ServerCallContext context)
    {
        var names = (await Kept().Where(p => p.SavedMealId == null).Select(p => p.NameKey).ToListAsync(context.CancellationToken)).ToHashSet(StringComparer.Ordinal);
        return new ListStarterPizzasResponse
        {
            Starters = { StarterPizzas.All.Select(s => new StarterPizza { StarterId = s.Id, Pizza = s.Pizza.Clone(), Added = names.Contains(PizzaRules.Key(s.Pizza.Name)) }) },
        };
    }

    [Authorize(Policy = MisePolicies.Plan)]
    public override async Task<AddStarterPizzasResponse> AddStarterPizzas(AddStarterPizzasRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var wanted = StarterPizzas.All.Where(s => request.StarterIds.Contains(s.Id)).ToList();
        if (wanted.Count == 0) throw RpcErrors.Invalid("starter_ids", "Choose at least one pizza.");
        if (request.StarterIds.Any(id => StarterPizzas.All.All(s => s.Id != id))) throw RpcErrors.Invalid("starter_ids", "One of those isn't a pizza that comes with Mise.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // One at a time, so two people pressing at once don't both add the same one.
        await db.TakeTurnAsync("mise.starter-pizzas", ct);
        var names = (await Kept().Where(p => p.SavedMealId == null).Select(p => p.NameKey).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var now = clock.GetUtcNow();
        var added = wanted.Where(s => !names.Contains(PizzaRules.Key(s.Pizza.Name)))
            .Select(s => PizzaRules.ToEntity(s.Pizza.Name, 1, s.Pizza.Toppings, s.Pizza.WrittenMm, StarterPizzas.WrittenMm, 0, now)).ToList();
        db.Pizzas.AddRange(added);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new AddStarterPizzasResponse { SavedPizzas = { added.Select(p => PizzaRules.ToSaved(p)) } };
    }

    /// <summary>Those that belong to no meal and no cook.</summary>
    private IQueryable<PizzaEntity> Kept() => db.Pizzas.Where(p => p.EntryId == null && p.SessionId == null);

    private void Say(PizzaEntity pizza, List<PizzaMadeEntity> made)
    {
        foreach (var one in made) one.PizzaId = pizza.Id;
        db.PizzaMade.AddRange(made);
    }

    private async Task<SavedPizza> NowAsync(PizzaEntity pizza, CancellationToken ct) => PizzaRules.ToSaved(pizza, (await FavouriteMade.ReadAsync(db, [pizza], ct))[pizza.Id]);

    private async Task<(PizzaEntity Pizza, List<PizzaMadeEntity> Made)> CheckAsync(SavedPizza? input, Guid? id, CancellationToken ct)
    {
        if (input is null) throw RpcErrors.Invalid("saved_pizza", "A pizza is required.");
        // It stays a kind of what it was made for, whatever the request says.
        var was = id is null ? null : await Kept().AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        var of = was is not null ? was.SavedMealId : input.SavedMealId.Length > 0 ? Guid.TryParse(input.SavedMealId, out var said) ? said : Guid.Empty : null;
        var meal = of is null ? null : await db.SavedMeals.AsNoTracking().Where(m => m.Id == of).Select(m => new { m.Several, m.Sized, m.Each, Parts = m.Parts.Count }).FirstOrDefaultAsync(ct)
            ?? throw RpcErrors.Invalid("saved_meal_id", "That meal isn't there any more.");
        if (meal is { Several: false, Parts: 0 }) throw RpcErrors.Invalid("saved_meal_id", "That meal has nothing to choose.");
        var sized = meal is null or { Sized: true };
        var one = sized ? PizzaRules.Pizza : meal!.Several ? PizzaRules.One(meal.Each) : "favourite";
        if (PizzaRules.Problem(input.Name, input.Toppings, input.WrittenMm, one) is { } problem)
            throw RpcErrors.Invalid(input.Name.Trim().Length is 0 or > PizzaRules.NameMax ? "name" : input.WrittenMm != 0 && !PizzaSize.IsSize(input.WrittenMm) ? "written_mm" : "toppings", problem);
        var key = PizzaRules.Key(input.Name);
        if (await Kept().AnyAsync(p => p.NameKey == key && p.SavedMealId == of && p.Id != id, ct)) throw RpcErrors.Invalid("name", Duplicate(input.Name.Trim()));
        List<Guid> recipes = [.. input.Toppings.Where(t => t.Meal is { RecipeId.Length: > 0 }).Select(t => Guid.Parse(t.Meal.RecipeId)).Distinct()];
        if (await db.Recipes.CountAsync(r => recipes.Contains(r.Id), ct) < recipes.Count) throw RpcErrors.Invalid("toppings", "One of those recipes doesn't exist.");
        if (input.Made.Count > 0 && meal is not { Several: false }) throw RpcErrors.Invalid("made", "How its recipes are made is only said for a meal that's the same for everyone.");
        var made = await FavouriteMade.CheckAsync(db, input, ct);
        var pizza = PizzaRules.ToEntity(input.Name, 1, input.Toppings, sized ? input.WrittenMm : 0, sized ? settings.Get(MiseSettings.PizzaSize) : 0, 0, clock.GetUtcNow());
        pizza.SavedMealId = of;
        return (pizza, made);
    }

    private async Task SaveAsync(string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw RpcErrors.Invalid("name", Duplicate(name));
        }
    }

    private static string Duplicate(string name) => $"You already have one called {name}.";

    private static Guid ParseId(string? id) => Guid.TryParse(id, out var guid) ? guid : throw RpcErrors.NotFound("Saved pizza");
}
