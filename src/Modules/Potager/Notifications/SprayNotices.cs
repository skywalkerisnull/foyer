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

    public static readonly TimeSpan WaitsFor = TimeSpan.FromDays(14);

    public static string AboutOf(Guid? product) => $"spray:{product?.ToString() ?? "anything"}";

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var now = clock.Now;
        await db.SprayWaits.Where(w => w.Until <= now).ExecuteDeleteAsync(ct);
        var waits = await db.SprayWaits.AsNoTracking().Include(w => w.Product).ToListAsync(ct);
        if (waits.Count == 0) return 0;
        var listeners = (await notifier.ListenersAsync(PotagerModule.Id, Kind, ct)).Select(l => l.Subject).ToHashSet();
        var sent = 0;
        foreach (var asked in waits.Where(w => listeners.Contains(w.Subject)).GroupBy(w => w.ProductId))
        {
            var product = asked.First().Product;
            var limits = weather.Limits(product);
            if (await weather.ReadAsync(limits, ct) is not { } home || weather.TooOld(home)) continue;
            if (SprayWindows.Tell(now, clock.Zone, SprayRules.In(SprayRules.Assess(home, now, clock.Zone, limits))) is not { } window) continue;
            foreach (var wait in asked)
            {
                // Remembered by the wait, so it's said once however the forecast wavers.
                if (await notifier.SendOnceAsync(PotagerModule.Id, Kind, wait.Subject, wait.Id.ToString(), wait.Until, Words(wait.Subject, window, product), ct)) sent++;
                await db.SprayWaits.Where(w => w.Id == wait.Id).ExecuteDeleteAsync(ct);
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
