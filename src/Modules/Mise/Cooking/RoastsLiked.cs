using Microsoft.EntityFrameworkCore;
using Mise.Contracts.Cooking.V1;
using Mise.Server.Data;

namespace Mise.Server.Cooking;

/// <summary>
/// Whose liking a roast goes by (<see cref="MiseSettings.Doneness"/>), when nobody has said for it: a planned meal's cook's if there's one, else the home's,
/// so the start sheet, the Cook tab and the reminder to start all have the same. One that isn't on the plan goes by whoever is cooking it.
/// </summary>
public static class RoastsLiked
{
    /// <param name="subject">The one cook's sign-in; null for none, several, or somebody who doesn't sign in.</param>
    public static Doneness By(ISettings settings, string? subject) =>
        RoastCalculator.Liked(settings.Get(MiseSettings.Doneness, subject is { Length: > 0 } ? Whom.Person(subject) : Whom.Home));

    /// <summary>For the meal, or without one for whoever is asking.</summary>
    public static async Task<Doneness> ForAsync(MiseDbContext db, ISettings settings, Guid? mealEntryId, HttpContext? http, CancellationToken ct)
    {
        if (mealEntryId is not { } id) return RoastCalculator.Liked(settings.Get(MiseSettings.Doneness, http));
        // A dish is cooked by its meal's cooks.
        var meal = await db.MealEntries.AsNoTracking().Where(m => m.Id == id).Select(m => m.WithEntryId).FirstOrDefaultAsync(ct) ?? id;
        var cooks = await db.MealEntryCooks.AsNoTracking().Where(c => c.EntryId == meal)
            .Join(db.People, c => c.PersonId, p => p.Id, (_, p) => p.Subject).Take(2).ToListAsync(ct);
        return By(settings, cooks is [var one] ? one : null);
    }
}
