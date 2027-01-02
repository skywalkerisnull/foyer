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
    private const string What = "prospera.coming_bills";

    public Found? Last { get; private set; }

    /// <summary>This home's.</summary>
    public static ComingBillsMemory Of(HomeMemory memory) => memory.Of(What, () => new ComingBillsMemory());

    public void Keep(HomeMemory memory, Found found)
    {
        Last = found;
        memory.Weighs(What, this, 500L * found.Bills.Count);
    }

    public sealed record Found(HouseholdMoment Moment, IReadOnlyList<ComingBill> Bills);
}

/// <summary>
/// Tells people of the bills that are coming up, each once for each <see cref="BillTelling"/>, and takes that back once there's no reason for it. All there is to tell someone in a round
/// is one notice, so a first round, or one after an import, never brings a burst. Amounts and names are only in the notice's words, which Foyer keeps closed.
/// </summary>
internal sealed class BillReminders(ProsperaDbContext db, INotifier notifier, ISettings settings, IZones zones, HouseholdClock household, HouseholdMoments moments, HomeMemory homes, ComingBills coming, TimeProvider clock, ILogger<BillReminders> logger)
{
    /// <summary>Not at any hour: quiet hours hold it. It stays on the list for as long as Foyer keeps one.</summary>
    public static NotificationKind Kind { get; } = new("bills", "Bills coming up", "What's due, when, and what it was last time. Bigger bills are said earlier.",
        GoodFor: TimeSpan.FromHours(12), ListedFor: NotificationKind.MostListed);

    /// <summary>How long after its date a telling is remembered. Well past <see cref="DaysMoved"/>, so a bill whose date moves is told of once; nobody sees it otherwise.</summary>
    private const int DaysKept = 60;
    /// <summary>How far the date of a bill that somebody added can be from the one it was likely on.</summary>
    private const int DaysMoved = 14;
    /// <summary>What a notice of more than one is about begins with this; what follows tells it from others.</summary>
    private const string Several = "bills:";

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
            try
            {
                sent += await TellAsync(listener.Subject, bills, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // The others are told all the same, and this one is tried again in the next round. Its words could be the bill's.
                logger.LogWarning("Reminding someone of bills failed ({Failure}). It is tried again in five minutes.", ex.GetType().Name);
                db.ChangeTracker.Clear();
            }
        }

        return sent;
    }

    private async Task<IReadOnlyList<ComingBill>> BillsAsync(CancellationToken ct)
    {
        // Kept with the moment from before it was read: a change since then has it worked out again.
        var now = await moments.NowAsync(ct);
        var memory = ComingBillsMemory.Of(homes);
        if (memory.Last is { } last && last.Moment == now) return last.Bills;
        var bills = await coming.FindAsync(ct);
        memory.Keep(homes, new(now, bills));
        return bills;
    }

    /// <returns>How many notices were sent.</returns>
    private async Task<int> TellAsync(string subject, IReadOnlyList<ComingBill> bills, CancellationToken ct)
    {
        // Someone who hasn't opened Prospera yet has nothing in it to be told of.
        if (await db.People.Where(p => p.Subject == subject).OrderBy(p => p.CreatedAt).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct) is not { } person) return 0;
        var (choices, zone) = (TellingChoices.Of(settings, subject), await zones.OfAsync(subject, ct));
        // From that time to the end of the day, so nothing is lost when nobody looked just then.
        if (TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime) < choices.At) return 0;

        var today = household.TodayIn(zone);
        var told = await db.BillReminders.AsNoTracking().Where(r => r.PersonId == person).ToListAsync(ct);
        // What was taken back and holds again, such as after a skip that was undone, is told again.
        var tell = BillTellings.ToTell(bills, person, choices, b => TodayFor(b, today)).Where(t => t.Bill.Due >= Past && !told.Exists(r => !r.Over && BillTellings.Covers(r.Telling, t.Telling) && Holds(r, t.Bill)))
            .OrderBy(t => t.Bill.Due).ThenByDescending(t => t.Bill.SizeCents).ThenBy(t => t.Bill.What).ToList();
        await WriteDownAsync(person, tell, told, ct);

        // Those of this round, and any that were written down when an earlier one stopped before it had sent them.
        var waiting = await db.BillReminders.Where(r => r.PersonId == person && r.At == null).ToListAsync(ct);
        var sent = 0;
        foreach (var notice in waiting.GroupBy(r => (r.Notice, Occasion: OccasionOf(r))))
        {
            var said = notice.Select(r => bills.FirstOrDefault(b => Holds(r, b)) is { } b ? AsTold(b, r.Telling) : null).OfType<ComingBill>().Distinct()
                .Where(b => b.Due >= TodayFor(b, today)).OrderBy(b => b.Due).ThenByDescending(b => b.SizeCents).ThenBy(b => b.What).ToList();
            // Foyer sends the same one once, whoever asks and however often, by what was written down and not by what is still in it.
            if (said.Count > 0 && await notifier.SendOnceAsync(ProsperaModule.Id, Kind, subject, $"{notice.Key.Notice} {notice.Key.Occasion}", new(notice.Min(r => r.Due), TimeOnly.MinValue, TimeSpan.Zero), Say(said, today, notice.Key.Notice, notice.Key.Occasion), ct)) sent++;
            foreach (var each in notice) each.At = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        return sent;
    }

    /// <summary>All of a round in one notice, and all of them or none: another round at the same time writes down nothing twice, and never sees half.</summary>
    /// <param name="told">What was written down for them before: one that was taken back is told as another time round, or Foyer would take it for the one it has sent.</param>
    private async Task WriteDownAsync(Guid person, List<(ComingBill Bill, BillTelling Telling)> tell, List<BillReminderEntity> told, CancellationToken ct)
    {
        if (tell.Count == 0) return;
        var ids = string.Join('\n', tell.Select(t => FormattableString.Invariant($"{t.Bill.What:N} {t.Bill.Due:yyyy-MM-dd} {t.Telling} {Again(t)}")));
        var notice = tell.Count == 1 ? $"bill:{tell[0].Bill.What:N}" : Several + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ids)))[..32];
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.InsertAllMissingAsync(tell.Select(t => new BillReminderEntity { PersonId = person, What = t.Bill.What, Due = t.Bill.Due, Telling = t.Telling, Notice = notice, Again = Again(t) }), ct);
        // One that was there and taken back is told once more, unless another round has just seen to it.
        foreach (var (bill, telling) in tell.Where(t => Again(t) > 0))
        {
            var again = Again((bill, telling));
            await db.BillReminders.Where(r => r.PersonId == person && r.What == bill.What && r.Due == bill.Due && r.Telling == telling && r.Over && r.Again < again)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Notice, notice).SetProperty(r => r.Over, false).SetProperty(r => r.At, (DateTimeOffset?)null).SetProperty(r => r.Again, again), ct);
        }

        await transaction.CommitAsync(ct);

        int Again((ComingBill Bill, BillTelling Telling) t) => told.Find(r => (r.What, r.Due, r.Telling) == (t.Bill.What, t.Bill.Due, t.Telling)) is { } before ? before.Again + 1 : 0;
    }

    private Notice Say(IReadOnlyList<ComingBill> bills, DateOnly today, string about, string occasion)
    {
        if (bills is not [var one])
        {
            var (many, named) = BillWords.Several(bills, b => TodayFor(b, today));
            // The year has only the ones that come seldom.
            return new(many, named, $"{RecurringForms.Page}?show={(bills.All(b => b.Frequency.IsSeldom()) ? "year" : "weeks")}", about, about, occasion);
        }

        var (title, body) = BillWords.One(one, TodayFor(one, today));
        return new(title, body, one.IsLikely ? $"{RecurringForms.Page}/found" : RecurringForms.OccurrencePage(one.What.ToString(), one.Due, one.Perhaps?.TransactionId), about, about, occasion);
    }

    /// <summary>Which time it is that a notice says so. A bill's next date, or its second telling, takes the place of the one before on the list, and mustn't go when that does.</summary>
    private static string OccasionOf(BillReminderEntity told) =>
        told.Notice.StartsWith(Several, StringComparison.Ordinal) ? told.Notice[Several.Length..] : FormattableString.Invariant($"{told.Due:yyyy-MM-dd} {told.Telling}{(told.Again == 0 ? "" : $" {told.Again}")}");

    /// <summary>What was due before this is past for everyone: whoever is furthest behind still has the day.</summary>
    private DateOnly Past => household.Today().AddDays(-1);

    /// <summary>Withdraws each notice that has nothing left in it.</summary>
    private async Task TakeBackAsync(IReadOnlyList<ComingBill> bills, CancellationToken ct)
    {
        var told = await db.BillReminders.Where(r => !r.Over).ToListAsync(ct);
        foreach (var each in told.Where(r => r.Due < Past || !bills.Any(b => Holds(r, b)))) each.Over = true;
        foreach (var (notice, occasion) in told.GroupBy(r => (r.Notice, OccasionOf(r))).Where(n => n.All(r => r.Over)).Select(n => n.Key)) await notifier.WithdrawAsync(ProsperaModule.Id, notice, occasion, ct);
        await db.SaveChangesAsync(ct);
        // What is written down next goes past these.
        db.ChangeTracker.Clear();
    }

    /// <summary>Whether what was told is of this bill, and still so.</summary>
    private static bool Holds(BillReminderEntity told, ComingBill bill) => BillTellings.Holds(told.Telling, bill) && IsOf(told, bill);

    /// <summary>The bill as its words go by what was written down, should something have changed before it was sent.</summary>
    private static ComingBill AsTold(ComingBill bill, BillTelling telling) => telling switch
    {
        BillTelling.Asked => bill,
        BillTelling.AskedLast => bill with { Unless = true },
        _ => bill with { Perhaps = null },
    };

    /// <summary>Whether what was told is of this bill. One told of as likely, and added since, goes by what paid it last.</summary>
    private static bool IsOf(BillReminderEntity told, ComingBill bill) =>
        told.What == bill.What && told.Due == bill.Due || told.What == bill.Last?.TransactionId && Math.Abs(told.Due.DayNumber - bill.Due.DayNumber) <= DaysMoved;

    private DateOnly TodayFor(ComingBill bill, DateOnly today) => bill.TimeZone is { } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var there) ? household.TodayIn(there) : today;
}

/// <summary>Looks every five minutes: it is about days, so a few minutes late is soon enough. What went wrong is logged by its kind alone, as its words could be the bill's.</summary>
internal sealed class BillReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BillReminderWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => BackgroundWork.UntilStoppedAsync(WorkAsync(stoppingToken), stoppingToken);

    /// <summary>The first round is after the first wait, not at start-up.</summary>
    private async Task WorkAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RoundAsync(scopes, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Looking for bills to remind people of failed ({Failure}). It is tried again in five minutes.", ex.GetType().Name);
            }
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
