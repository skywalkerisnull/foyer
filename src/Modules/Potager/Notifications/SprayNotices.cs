using Microsoft.EntityFrameworkCore;
using Potager.Api;
using Potager.Data;
using Potager.Rules;

namespace Potager.Notifications;

/// <summary>Tells whoever pressed "Tell me when" that the weather looks suitable for spraying: once, and then it's forgotten. Nobody else is ever told.</summary>
public sealed class SprayNotices(PotagerDbContext db, INotifier notifier, GardenClock clock, SprayWeather weather, ISettings settings)
{
    /// <summary>On, and at any hour, as it's only ever for someone who has asked and is waiting.</summary>
    public static NotificationKind Kind { get; } = new("spray", "A good time to spray", "Only when you've pressed \"Tell me when\" on the Spray page.", GoodFor: TimeSpan.FromHours(3), Feature: Switches.Spraying, ListedFor: TimeSpan.FromHours(18)) { AnyHour = true };

    public static string AboutOf(Guid? product) => $"spray:{product?.ToString() ?? "anything"}";

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.Now;
        await db.SprayWaits.Where(w => w.Until <= now).ExecuteDeleteAsync(ct);
        var waits = await db.SprayWaits.AsNoTracking().Include(w => w.Product).ToListAsync(ct);
        if (waits.Count == 0) return 0;
        var listeners = (await notifier.ListenersAsync(PotagerModule.Id, Kind, ct)).DistinctBy(l => l.PersonId).ToDictionary(l => l.PersonId, l => l.Subject);
        // One with no person was asked for before Foyer knew whose the sign-in is, or in the version before.
        var bySignIn = listeners.ToDictionary(l => l.Value, l => l.Key);
        Guid? Whose(SprayWaitEntity w) => w.PersonId is { } who ? listeners.ContainsKey(who) ? who : null : bySignIn.TryGetValue(w.Subject, out var its) ? its : null;
        var sent = 0;
        foreach (var asked in waits.Where(w => Whose(w) is not null).GroupBy(w => w.ProductId))
        {
            var product = asked.First().Product;
            var limits = weather.Limits(product);
            if (await weather.ReadAsync(limits, ct) is not { } home || weather.TooOld(home)) continue;
            if (SprayWindows.Tell(now, clock.Zone, SprayRules.In(SprayRules.Assess(home, now, clock.Zone, limits)), settings.SprayHours()) is not { } window) continue;
            // Somebody who was two people until they were made one may have asked twice: they're told once.
            foreach (var its in asked.GroupBy(w => Whose(w)!.Value))
            {
                var (wait, subject) = (its.MinBy(w => w.Id)!, listeners[its.Key]);
                // Remembered by the wait, so it's said once however the forecast wavers.
                if (await notifier.SendOnceAsync(PotagerModule.Id, Kind, subject, wait.Id.ToString(), wait.Until, Words(subject, window, product), ct)) sent++;
                Guid[] told = [.. its.Select(w => w.Id)];
                await db.SprayWaits.Where(w => told.Contains(w.Id)).ExecuteDeleteAsync(ct);
            }
        }

        return sent;
    }

    /// <summary>Its times by the clock of whoever it's for.</summary>
    public Notice Words(string subject, SpraySpell window, SprayProductEntity? product)
    {
        using var words = Wording.For(settings, Whom.Person(subject));
        return new($"The weather looks suitable to spray {weather.When(window)}", string.Join(" ", new[] { product is null ? "" : product.Name + ".", SprayWeather.Label, product?.BeeWarning == true ? SprayWeather.Bees : "" }.Where(t => t.Length > 0)),
            "/potager/spray" + (product is null ? "" : $"?for={product.Id}"), "spray", AboutOf(product?.Id), clock.DayOf(window.From).Day());
    }
}
