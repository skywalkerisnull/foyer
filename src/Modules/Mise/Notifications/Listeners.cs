using Microsoft.EntityFrameworkCore;
using Mise.Server.Data;

namespace Mise.Server.Notifications;

/// <summary>Foyer's notifications in Mise's terms: who here is told of a kind, and telling them. Foyer knows people by their sign-in, Mise by who eats.</summary>
public sealed class Listeners(MiseDbContext db, INotifier notifier)
{
    /// <summary>Mise's people to tell of <paramref name="kind"/>, each with how long before they want it.</summary>
    public async Task<IReadOnlyDictionary<Guid, Listener>> OfAsync(NotificationKind kind, CancellationToken ct)
    {
        var listeners = (await notifier.ListenersAsync(MiseModule.Id, kind, ct)).ToDictionary(l => l.Subject);
        if (listeners.Count == 0) return new Dictionary<Guid, Listener>();
        var subjects = listeners.Keys.ToList();
        var people = await db.People.AsNoTracking().Where(p => p.Subject != null && subjects.Contains(p.Subject)).Select(p => new { p.Id, p.Subject }).ToListAsync(ct);
        return people.ToDictionary(p => p.Id, p => listeners[p.Subject!]);
    }

    public Task<bool> SendOnceAsync(Listener to, NotificationKind kind, string about, DateTimeOffset due, Notice notice, CancellationToken ct) =>
        notifier.SendOnceAsync(MiseModule.Id, kind, to.Subject, about, due, notice, ct);

    /// <summary>Takes it off everyone's list. Once a change is saved this isn't stopped by whoever asked for it leaving.</summary>
    public Task WithdrawAsync(string about, string? occasion = null) => notifier.WithdrawAsync(MiseModule.Id, about, occasion, CancellationToken.None);

    /// <summary>Nothing's left to start, thaw or get ready for these meals.</summary>
    public async Task WithdrawMealsAsync(IEnumerable<Guid> meals)
    {
        foreach (var meal in meals)
        {
            await WithdrawAsync(MealNotices.Start(meal));
            await WithdrawAsync(MealNotices.Thaw(meal));
            await WithdrawAsync(MealNotices.Part(meal));
        }
    }
}
