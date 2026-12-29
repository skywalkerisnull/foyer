using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Recurring;

/// <summary>The bills as they were found last, and when, so that they're only worked out again once something has changed.</summary>
internal sealed class ComingBillsMemory
{
    public (HouseholdMoment Moment, IReadOnlyList<ComingBill> Bills)? Last { get; set; }
}

/// <summary>
/// Tells people of the bills that are coming up, each once for each <see cref="BillTelling"/>, and takes that back once there's no reason for it. All there is to tell someone in a round
/// is one notice, so a first round, or one after an import, never brings a burst. Amounts and names are only in the notice's words, which Foyer keeps closed.
/// </summary>
internal sealed class BillReminders(ProsperaDbContext db, INotifier notifier, ISettings settings, IZones zones, HouseholdClock household, HouseholdMoments moments, ComingBillsMemory memory, ComingBills coming, TimeProvider clock)
{
    /// <summary>Not at any hour: quiet hours hold it. It stays on the list for as long as Foyer keeps one.</summary>
    public static NotificationKind Kind { get; } = new("bills", "Bills coming up", "What's due, when, and what it was last time. Bigger bills are said earlier.",
        GoodFor: TimeSpan.FromHours(12), ListedFor: NotificationKind.MostListed);

    /// <summary>How long after its date a telling is remembered.</summary>
    private const int DaysKept = 60;
    /// <summary>How far the date of a bill that somebody added can be from the one it was likely on.</summary>
    private const int DaysMoved = 14;

    /// <returns>How many notices were sent.</returns>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var listeners = await notifier.ListenersAsync(ProsperaModule.Id, Kind, ct);
        var forgotten = household.Today().AddDays(-DaysKept);
        await db.BillReminders.Where(r => r.Due < forgotten).ExecuteDeleteAsync(ct);
        if (listeners.Count == 0 && !await db.BillReminders.AnyAsync(r => !r.Over, ct)) return 0;

        var bills = await BillsAsync(ct);
        await TakeBackAsync(bills, ct);
        var sent = 0;
        foreach (var listener in listeners)
        {
            if (await TellAsync(listener.Subject, bills, ct)) sent++;
        }

        return sent;
    }

    private async Task<IReadOnlyList<ComingBill>> BillsAsync(CancellationToken ct)
    {
        // Kept with the moment from before it was read: a change since then has it worked out again.
        var now = await moments.NowAsync(ct);
        if (memory.Last is { } last && last.Moment == now) return last.Bills;
        var bills = await coming.FindAsync(ct);
        memory.Last = (now, bills);
        return bills;
    }

    private async Task<bool> TellAsync(string subject, IReadOnlyList<ComingBill> bills, CancellationToken ct)
    {
        // Someone who hasn't opened Prospera yet has nothing in it to be told of.
        if (await db.People.Where(p => p.Subject == subject).OrderBy(p => p.CreatedAt).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) is not { } person) return false;
        var (choices, zone) = (TellingChoices.Of(settings, subject), await zones.OfAsync(subject, ct));
        // From that time to the end of the day, so nothing is lost when nobody looked just then.
        if (TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime) < choices.At) return false;

        var today = household.TodayIn(zone);
        var told = await db.BillReminders.AsNoTracking().Where(r => r.PersonId == person).ToListAsync(ct);
        var tell = bills.Where(b => b.IsTheirs(person, choices)).Select(b => (Bill: b, Telling: BillTellings.On(TodayFor(b, today), b, choices)))
            .Where(t => t.Telling is { } telling && !told.Exists(r => r.Telling >= telling && IsOf(r, t.Bill)))
            .OrderBy(t => t.Bill.Due).ThenByDescending(t => t.Bill.SizeCents).ThenBy(t => t.Bill.What).ToList();
        if (tell.Count == 0) return false;

        var ids = string.Join('\n', tell.Select(t => FormattableString.Invariant($"{t.Bill.What:N} {t.Bill.Due:yyyy-MM-dd} {t.Telling}")));
        var all = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ids)))[..32];
        var one = tell.Count == 1 ? tell[0].Bill : null;
        var (title, body) = one is not null ? BillWords.One(one, TodayFor(one, today)) : BillWords.Several([.. tell.Select(t => t.Bill)], today);
        var about = one is not null ? $"bill:{one.What:N}" : $"bills:{all}";
        var path = one is null ? $"{RecurringForms.Page}?show=year" : one.IsLikely ? $"{RecurringForms.Page}/found" : RecurringForms.OccurrencePage(one.What.ToString(), one.Due);
        // Foyer sends the same ones once, whoever asks. Should this stop before they are written down here, they're told again only if another bill has come up beside them meanwhile.
        var sent = await notifier.SendOnceAsync(ProsperaModule.Id, Kind, subject, all, new(tell[0].Bill.Due, TimeOnly.MinValue, TimeSpan.Zero),
            new(title, body, path, about, about, one is null ? all : FormattableString.Invariant($"{one.Due:yyyy-MM-dd} {tell[0].Telling}")), ct);
        var at = clock.GetUtcNow();
        foreach (var (bill, telling) in tell)
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO bill_reminders (person_id, what, due, telling, notice, over, at) VALUES ({person}, {bill.What}, {bill.Due}, {telling!.Value.ToString()}, {about}, false, {at}) ON CONFLICT DO NOTHING", ct);
        }

        return sent;
    }

    /// <summary>Withdraws each notice that has nothing left in it.</summary>
    private async Task TakeBackAsync(IReadOnlyList<ComingBill> bills, CancellationToken ct)
    {
        var told = await db.BillReminders.Where(r => !r.Over).ToListAsync(ct);
        // Whoever is furthest behind still has the day.
        var past = household.Today().AddDays(-1);
        foreach (var each in told.Where(r => r.Due < past || !bills.Any(b => IsOf(r, b)))) each.Over = true;
        foreach (var notice in told.GroupBy(r => r.Notice).Where(n => n.All(r => r.Over))) await notifier.WithdrawAsync(ProsperaModule.Id, notice.Key, ct: ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Whether what was told is of this bill. One told of as likely, and added since, goes by what paid it last.</summary>
    private static bool IsOf(BillReminderEntity told, ComingBill bill) =>
        told.What == bill.What && told.Due == bill.Due || told.What == bill.Last?.TransactionId && Math.Abs(told.Due.DayNumber - bill.Due.DayNumber) <= DaysMoved;

    private DateOnly TodayFor(ComingBill bill, DateOnly today) => bill.TimeZone is { } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var there) ? household.TodayIn(there) : today;
}

/// <summary>Looks every five minutes. What went wrong is logged by its kind alone, as its words could be the bill's.</summary>
internal sealed class BillReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BillReminderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await RoundAsync(scopes, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Looking for bills to remind people of failed ({Failure}). It is tried again in five minutes.", ex.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Not while Prospera is turned off.</summary>
    public static async Task<int> RoundAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await scope.ServiceProvider.GetRequiredService<IParts>().IsOnAsync(ProsperaModule.Id, ct)) return 0;
        var sent = 0;
        await Telemetry.RoundAsync(ProsperaModule.Id, "bill reminders", async () => sent = await scope.ServiceProvider.GetRequiredService<BillReminders>().RunOnceAsync(ct));
        return sent;
    }
}
