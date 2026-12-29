using System.Globalization;
using Prospera.Server.Feeds;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Feeds;

/// <summary>What some invented households' feeds did in some months.</summary>
internal sealed class Measured
{
    private static readonly string[] Times = ["week 1", "weeks 2 to 4", "after that"];

    public int[] Fetches { get; } = new int[3];
    public int[] Waits { get; } = new int[3];
    public int AccountWeeks { get; set; }
    public int WeeksWithWait { get; set; }
    public int WeeksWithTwo { get; set; }
    public int Payments { get; set; }
    public int Twice { get; set; }
    public int Missing { get; set; }
    public int WrongFor { get; set; }
    public Dictionary<string, int> Causes { get; } = [];
    public List<string> Wrong { get; } = [];

    public override string ToString() => string.Join('\n',
    [
        .. Times.Select((t, i) => string.Create(CultureInfo.InvariantCulture, $"{t}: {Waits[i]} of {Fetches[i]} fetches waited ({(Fetches[i] == 0 ? 0 : 100.0 * Waits[i] / Fetches[i]):0.00}%)")),
        string.Create(CultureInfo.InvariantCulture, $"after the first month: {WeeksWithWait} of {AccountWeeks} account weeks had a wait, {WeeksWithTwo} had more than one"),
        string.Create(CultureInfo.InvariantCulture, $"payments: {Payments}; there twice: {Twice}; not there: {Missing}; accounts with either: {WrongFor}"),
        .. Causes.OrderByDescending(c => c.Value).Select(c => $"  {c.Value,5}  {c.Key}"),
        .. Wrong.Take(20),
    ]);
}

/// <summary>
/// An account of ordinary habits, read by a feed for four months: coffees at one price, fares, equal weekly transfers, pays, bills and shopping. A file goes up to the day the feed starts, and in half of
/// them another is brought in later. How the bank writes a payment, what day it gives it, whether it says a balance and how late it posts differ from one household to the next.
/// </summary>
internal sealed class InventedHousehold(int seed)
{
    private const int Before = 90, Days = 120;
    private static readonly DateOnly Start = new(2026, 3, 2);

    private sealed record Payment(int Number, DateOnly Made, DateOnly Posted, long Cents, string Words);

    private readonly Random random = new(seed);
    private readonly List<Payment> payments = [];

    public static Measured Measure(int households, int first)
    {
        var measured = new Measured();
        for (var i = 0; i < households; i++) new InventedHousehold(first + i).Live(measured);
        return measured;
    }

    private bool Chance(double p) => random.NextDouble() < p;

    private void Live(Measured measured)
    {
        // What differs between banks and people.
        var (fileByPosting, feedByPosting, sameWords, fileIds) = (Chance(0.5), Chance(0.6), Chance(0.3), Chance(0.3));
        var balance = random.Next(3); // none, of what is posted, with what is on its way in it
        var (importsLater, approvesAgain, addsByHand) = (Chance(0.5), Chance(0.15), Chance(0.15));
        Habits(Chance(0.5));

        // What was there before the first file is in what the account opens with.
        var ledger = new InventedLedger(payments.Where(p => FileDay(p) < Start.AddDays(-Before)).Sum(p => p.Cents));
        var everyone = new HashSet<int>();
        ledger.File(File(Start.AddDays(-Before), Start), _ => []);
        Take(payments.Where(p => p.Posted <= Start && FileDay(p) >= Start.AddDays(-Before) && FileDay(p) <= Start));

        var (waitsThisWeek, typedOn) = (0, -100);
        var (laterOn, approvedOn) = (random.Next(20, 80), random.Next(30, 90));
        for (var day = 1; day <= Days; day++)
        {
            var today = Start.AddDays(day);
            if (addsByHand && day % 14 == 5 && payments.Where(p => p.Made == today.AddDays(-1) && p.Posted > today.AddDays(-1) && !everyone.Contains(p.Number)).MaxBy(p => -p.Cents) is { } remembered)
            {
                // Written down before the bank has it, in one's own words.
                ledger.Add(remembered.Made, remembered.Cents, "By hand");
                Take([remembered]);
                typedOn = day;
            }

            var ids = approvesAgain && day >= approvedOn ? "again" : "";
            var from = ledger.From(today);
            var posted = payments.Where(p => p.Posted < today).ToList();
            var read = new FeedRead([.. posted.Where(p => FeedDay(p) >= from).OrderByDescending(FeedDay)
                .Select(p => InventedLedger.Row(ids + p.Number, FeedDay(p), p.Cents, sameWords ? p.Words : "Card purchase " + p.Words))], from, today);
            var bank = balance == 0 ? null : new FeedBalance((balance == 1 ? posted : payments.Where(p => p.Made < today)).Sum(p => p.Cents), new DateTimeOffset(today.ToDateTime(new(5, 0)), TimeSpan.Zero));
            var isFirst = ledger.IsFirst;
            Take(posted.Where(p => FeedDay(p) >= from));
            var taken = ledger.Fetch(read, today, bank, rows => (Needed(rows), []));

            var time = day <= 7 ? 0 : day <= 28 ? 1 : 2;
            measured.Fetches[time]++;
            if (taken.Waits && !isFirst)
            {
                measured.Waits[time]++;
                waitsThisWeek++;
                var why = $"{string.Join(", ", taken.Plan!.Doubts)}{(day - typedOn <= 10 ? "; typed by hand before" : "")}{(importsLater && day > laterOn && day <= laterOn + 10 ? "; soon after another file" : "")}"
                    + $"{(ids.Length > 0 && day < approvedOn + 7 ? "; soon after approving again" : "")}{(balance == 0 ? "; no balance" : balance == 1 ? "; balance" : "; balance with what is on its way")}{(time == 2 ? "" : $"; {(time == 0 ? "week 1" : "weeks 2 to 4")}")}";
                measured.Causes[why] = measured.Causes.GetValueOrDefault(why) + 1;
            }

            if (day % 7 == 0)
            {
                if (day > 28)
                {
                    measured.AccountWeeks++;
                    if (waitsThisWeek > 0) measured.WeeksWithWait++;
                    if (waitsThisWeek > 1) measured.WeeksWithTwo++;
                }

                waitsThisWeek = 0;
            }

            if (importsLater && day == laterOn)
            {
                Take(posted.Where(p => FileDay(p) >= today.AddDays(-30)));
                ledger.File(File(today.AddDays(-30), today.AddDays(-1)), Needed);
            }
        }

        var (should, have) = (payments.Where(p => everyone.Contains(p.Number)).CountBy(p => p.Cents).ToDictionary(), ledger.All.CountBy(k => k.Cents).ToDictionary());
        var (twice, missing) = (0, 0);
        foreach (var cents in should.Keys.Union(have.Keys))
        {
            var more = have.GetValueOrDefault(cents) - should.GetValueOrDefault(cents);
            if (more != 0) measured.Wrong.Add($"{seed}: {cents} {more:+0;-0} filePosting={fileByPosting} feedPosting={feedByPosting} same={sameWords} ids={fileIds} balance={balance} later={(importsLater ? laterOn : 0)} again={(approvesAgain ? approvedOn : 0)} hand={addsByHand}");
            if (more > 0) twice += more;
            else missing -= more;
        }

        measured.Payments += everyone.Count;
        measured.Twice += twice;
        measured.Missing += missing;
        if (twice + missing > 0) measured.WrongFor++;

        DateOnly FileDay(Payment p) => fileByPosting ? p.Posted : p.Made;
        DateOnly FeedDay(Payment p) => feedByPosting ? p.Posted : p.Made;
        void Take(IEnumerable<Payment> seen) => everyone.UnionWith(seen.Select(p => p.Number));

        // Somebody who looks properly: as many of one amount go in as there really were.
        IEnumerable<int> Needed(IReadOnlyList<PlannedRow> rows)
        {
            foreach (var alike in rows.Where(r => r.State == RowState.PossibleDuplicate).GroupBy(r => r.Row.AmountCents))
            {
                var real = payments.Count(p => p.Cents == alike.Key && everyone.Contains(p.Number));
                var there = ledger.All.Count(k => k.Cents == alike.Key) + rows.Count(r => r.State == RowState.New && r.Row.AmountCents == alike.Key);
                foreach (var row in alike.Take(Math.Max(0, real - there))) yield return row.Row.Line;
            }
        }

        ParsedFile File(DateOnly from, DateOnly to)
        {
            var rows = payments.Where(p => p.Posted <= to && FileDay(p) >= from).OrderBy(FileDay).Select((p, i) => new ParsedRow(i + 1, FileDay(p), p.Cents, p.Words, fileIds ? $"F{p.Number}" : null)).ToList();
            return new(rows, [], Chance(0.6) ? payments.Where(p => p.Posted <= to).Sum(p => p.Cents) : null, null);
        }
    }

    private void Habits(bool isCard)
    {
        long[] coffees = [-(400 + (random.Next(5) * 50)), -(400 + (random.Next(5) * 50))];
        var (fare, transfer, pocket, pay, rent) = (-(300 + random.Next(300)), -(random.Next(2, 9) * 5000), -1000, 180_000 + random.Next(90_000), -(random.Next(400, 700) * 100));
        for (var day = Start.AddDays(-Before - 10); day <= Start.AddDays(Days); day = day.AddDays(1))
        {
            var isWork = day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
            if (Chance(isWork ? 0.7 : 0.3)) Buy(day, coffees[0], "CORNER COFFEE");
            if (Chance(0.12)) Buy(day, coffees[0], "CORNER COFFEE");
            if (Chance(0.15)) Buy(day, coffees[1], "OTHER COFFEE");
            if (isWork && Chance(0.6))
            {
                Buy(day, fare, "CITY TRANSPORT");
                Buy(day, fare, "CITY TRANSPORT");
            }

            for (var i = random.Next(3); i > 0; i--) Buy(day, -random.Next(500, 12_000), $"SHOP {random.Next(40)}");
            // A round price that is often the same.
            if (Chance(0.2)) Buy(day, -random.Next(1, 5) * 1000, $"SHOP {random.Next(40)}");
            if (isCard) continue;
            if (day.DayOfWeek == DayOfWeek.Friday)
            {
                Move(day, transfer, "TRANSFER SAVINGS");
                Move(day, pocket, "TRANSFER POCKET MONEY A");
                Move(day, pocket, "TRANSFER POCKET MONEY B");
            }

            if (day.DayOfWeek == DayOfWeek.Wednesday && day.DayNumber / 7 % 2 == 0) Move(day, pay, "PAY EXAMPLE PTY LTD");
            if (day.DayOfWeek == DayOfWeek.Monday) Move(day, rent, "RENT EXAMPLE AGENTS");
            if (day.Day == 12) Move(day, -1699, "STREAMING");
            if (day.Day == 20) Move(day, -8900, "PHONE");
        }

        // One to five days to post, mostly one or two, and longer over a weekend.
        void Buy(DateOnly day, long cents, string words)
        {
            var late = random.Next(10) switch { < 4 => 1, < 7 => 2, < 9 => 3, _ => random.Next(4, 6) };
            Add(day, day.AddDays(late), cents, words);
        }

        void Move(DateOnly day, long cents, string words) => Add(day, day, cents, words);
        void Add(DateOnly made, DateOnly posted, long cents, string words) => payments.Add(new(payments.Count, made, posted, cents, words));
    }
}

/// <summary>
/// How often a fetch waits for somebody, and whether anything is ever there twice or passed over without a word. Sixty households each time, and as many as <c>FEED_HOUSEHOLDS</c> says when the rules
/// are to be looked at: 300 take about a minute, and what they came to is in the output. <c>FEED_FIRST</c> chooses others.
/// </summary>
public sealed class FeedMeasureTests(ITestOutputHelper output)
{
    [Fact]
    public void Ordinary_households_are_seldom_asked_and_nothing_goes_wrong_without_a_word()
    {
        var measured = InventedHousehold.Measure(Told("FEED_HOUSEHOLDS", 60), Told("FEED_FIRST", 1000));
        output.WriteLine(measured.ToString());
        Assert.Equal((0, 0), (measured.Twice, measured.Missing));
        Assert.True(measured.Waits[2] * 50 <= measured.Fetches[2], measured.ToString());

        static int Told(string name, int otherwise) => int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var many) ? many : otherwise;
    }
}
