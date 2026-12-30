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
    public int Answers { get; set; }
    /// <summary>Wrong answers that put in one that was there, and that took one for another; of a fetch and of a file.</summary>
    public (int Extra, int Lost) InFetches { get; set; }
    public (int Extra, int Lost) InFiles { get; set; }
    /// <summary>What is still wrong once somebody has done what the pages offer for one payment, and three more fetches have come.</summary>
    public int StillTwice { get; set; }
    public int StillMissing { get; set; }

    public override string ToString() => string.Join('\n',
    [
        .. Times.Select((t, i) => string.Create(CultureInfo.InvariantCulture, $"{t}: {Waits[i]} of {Fetches[i]} fetches waited ({(Fetches[i] == 0 ? 0 : 100.0 * Waits[i] / Fetches[i]):0.00}%)")),
        string.Create(CultureInfo.InvariantCulture, $"after the first month: {WeeksWithWait} of {AccountWeeks} account weeks had a wait, {WeeksWithTwo} had more than one"),
        string.Create(CultureInfo.InvariantCulture, $"payments: {Payments}; there twice: {Twice}; not there: {Missing}; accounts with either: {WrongFor}"),
        .. Answers == 0 || InFetches == default ? (string[])[] : [string.Create(CultureInfo.InvariantCulture, $"of {Answers} answers, wrong in fetches: {InFetches}, in files: {InFiles}; after the pages' own remedies there twice: {StillTwice}; not there: {StillMissing}")],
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

    /// <param name="wrongly">How often somebody answers the wrong way round whether a row is one that is here.</param>
    public static Measured Measure(int households, int first, double wrongly = 0)
    {
        var measured = new Measured();
        for (var i = 0; i < households; i++) new InventedHousehold(first + i).Live(measured, wrongly);
        return measured;
    }

    private bool Chance(double p) => random.NextDouble() < p;

    private void Live(Measured measured, double wrongly)
    {
        // Its own chance, so that the household is the same one whatever is answered.
        var mistakes = new Random(seed);
        var off = new Dictionary<long, int>();
        // Which payment each row really is, by its line in the last file or its id in a feed.
        var (byLine, byId) = (new List<int>(), new Dictionary<string, int>(StringComparer.Ordinal));
        // What differs between banks and people.
        var (fileByPosting, feedByPosting, sameWords, fileIds) = (Chance(0.5), Chance(0.6), Chance(0.3), Chance(0.3));
        var balance = random.Next(3); // none, of what is posted, with what is on its way in it
        var (importsLater, approvesAgain, addsByHand) = (Chance(0.5), Chance(0.15), Chance(0.15));
        Habits(Chance(0.5));

        // What was there before the first file is in what the account opens with.
        var ledger = new InventedLedger(payments.Where(p => FileDay(p) < Start.AddDays(-Before)).Sum(p => p.Cents));
        var everyone = new HashSet<int>();
        foreach (var kept in ledger.File(File(Start.AddDays(-Before), Start), _ => []).Saved) kept.Of = byLine[kept.Line - 1];
        Take(payments.Where(p => p.Posted <= Start && FileDay(p) >= Start.AddDays(-Before) && FileDay(p) <= Start));

        var (waitsThisWeek, typedOn) = (0, -100);
        var (laterOn, approvedOn) = (random.Next(20, 80), random.Next(30, 90));
        for (var day = 1; day <= Days; day++) LiveOne(day);

        void LiveOne(int day)
        {
            var today = Start.AddDays(day);
            if (addsByHand && day % 14 == 5 && payments.Where(p => p.Made == today.AddDays(-1) && p.Posted > today.AddDays(-1) && !everyone.Contains(p.Number)).MaxBy(p => -p.Cents) is { } remembered)
            {
                // Written down before the bank has it, in one's own words.
                ledger.Add(remembered.Made, remembered.Cents, "By hand").Of = remembered.Number;
                Take([remembered]);
                typedOn = day;
            }

            var ids = approvesAgain && day >= approvedOn ? "again" : "";
            var from = ledger.From(today);
            var posted = payments.Where(p => p.Posted < today).ToList();
            foreach (var p in posted) byId[FeedIds.Of(InventedLedger.Provider, ids + p.Number)!] = p.Number;
            var read = new FeedRead([.. posted.Where(p => FeedDay(p) >= from).OrderByDescending(FeedDay)
                .Select(p => InventedLedger.Row(ids + p.Number, FeedDay(p), p.Cents, sameWords ? p.Words : "Card purchase " + p.Words))], from, today);
            var bank = balance == 0 ? null : new FeedBalance((balance == 1 ? posted : payments.Where(p => p.Made < today)).Sum(p => p.Cents), new DateTimeOffset(today.ToDateTime(new(5, 0)), TimeSpan.Zero));
            var isFirst = ledger.IsFirst;
            Take(posted.Where(p => FeedDay(p) >= from));
            var taken = ledger.Fetch(read, today, bank, rows => (Answer(rows, isFile: false), []));
            foreach (var kept in taken.Saved) kept.Of = byId[kept.FeedIds[0]];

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
                foreach (var kept in ledger.File(File(today.AddDays(-30), today.AddDays(-1)), rows => Answer(rows, isFile: true)).Saved) kept.Of = byLine[kept.Line - 1];
            }
        }

        var (twice, missing) = Compare(isLast: wrongly == 0);
        if (wrongly > 0)
        {
            // Somebody who sees it later puts it right by what the pages offer for one payment, and the next fetches leave it so.
            var (extra, lost) = Differs();
            foreach (var kept in extra)
            {
                // As many of them as there are payments, whichever came of which: any that isn't a file's can be deleted by itself.
                var gone = Differs().Lost.Count;
                if (Alike(kept).Where(k => !k.IsFromFile).OrderBy(k => Differs(without: k).Lost.Count > gone ? 1 : 0).FirstOrDefault() is { } one) ledger.Delete(one);
            }

            foreach (var number in lost)
            {
                if (ledger.Said.Keys.FirstOrDefault(id => byId[id] == number) is { } id) ledger.Separate(id).Of = number;
            }

            (wrongly, var before) = (0, measured.Fetches.ToArray());
            off.Clear();
            foreach (var cents in ledger.All.Select(k => k.Cents).Concat(payments.Select(p => p.Cents)).Distinct()) off[cents] = Net(cents);
            for (var day = Days + 1; day <= Days + 3; day++) LiveOne(day);
            before.CopyTo(measured.Fetches, 0);
            var (stillTwice, stillMissing) = Compare(isLast: true);
            measured.StillTwice += stillTwice;
            measured.StillMissing += stillMissing;
        }

        measured.Payments += everyone.Count;
        measured.Twice += twice;
        measured.Missing += missing;
        if (twice + missing > 0) measured.WrongFor++;

        // By the payment itself: a transaction is the one it was made of, or one whose id it was given, and each payment has one of its own. So a repeat and a loss never make up for each other.
        (List<Kept> Extra, List<int> Lost) Differs(Kept? without = null)
        {
            var all = ledger.All.Where(k => k != without).ToList();
            var owner = new Dictionary<int, Kept>();
            var may = all.ToDictionary(k => k.Id, k => k.FeedIds.Select(i => byId[i]).Prepend(k.Of).Where(everyone.Contains).Distinct().ToList());
            var extra = all.Where(k => !Place(k, [])).ToList();
            return (extra, [.. everyone.Where(n => !owner.ContainsKey(n)).Order()]);

            bool Place(Kept kept, HashSet<int> tried)
            {
                foreach (var number in may[kept.Id])
                {
                    if (!tried.Add(number) || (owner.TryGetValue(number, out var other) && !Place(other, tried))) continue;
                    owner[number] = kept;
                    return true;
                }

                return false;
            }
        }

        // It, and what shares a payment with it, and what shares one with those.
        List<Kept> Alike(Kept kept)
        {
            var (all, numbers) = (new List<Kept> { kept }, new HashSet<int>());
            for (var i = 0; i < all.Count; i++)
            {
                numbers.UnionWith(all[i].FeedIds.Select(id => byId[id]).Append(all[i].Of));
                all.AddRange(ledger.All.Where(k => !all.Contains(k) && (numbers.Contains(k.Of) || k.FeedIds.Exists(id => numbers.Contains(byId[id])))).ToList());
            }

            return all;
        }

        int Net(long cents) => ledger.All.Count(k => k.Cents == cents) - payments.Count(p => p.Cents == cents && everyone.Contains(p.Number));

        (int Twice, int Missing) Compare(bool isLast)
        {
            var (extra, lost) = Differs();
            if (isLast)
            {
                foreach (var (number, isTwice) in extra.Select(k => (k.Of, true)).Concat(lost.Select(n => (n, false))))
                {
                    var p = payments[number];
                    measured.Wrong.Add($"{seed}: {(isTwice ? "twice" : "missing")} {p.Cents} {p.Words} made {p.Made:yyyy-MM-dd} posted {p.Posted:yyyy-MM-dd}; balance={balance} fileDay={(fileByPosting ? "posted" : "made")} feedDay={(feedByPosting ? "posted" : "made")} later={(importsLater ? laterOn : 0)} hand={addsByHand}; "
                        + $"here: {string.Join(" | ", ledger.All.Where(k => k.Of == number).Select(k => $"{k.Date:yyyy-MM-dd} {k.Words} {(k.IsFromFile ? "file" : k.IsFromFeed ? "feed" : "hand")} ids {string.Join(',', k.FeedIds.Select(i => byId[i]))}"))}");
                }
            }

            var (twice, missing) = (extra.Count, lost.Count);
            return (twice, missing);
        }

        DateOnly FileDay(Payment p) => fileByPosting ? p.Posted : p.Made;
        DateOnly FeedDay(Payment p) => feedByPosting ? p.Posted : p.Made;
        void Take(IEnumerable<Payment> seen) => everyone.UnionWith(seen.Select(p => p.Number));

        // Now and then the wrong way round, a row at a time.
        IEnumerable<int> Answer(IReadOnlyList<PlannedRow> rows, bool isFile)
        {
            var included = Needed(rows).ToHashSet();
            foreach (var row in rows.Where(r => r.State == RowState.PossibleDuplicate))
            {
                measured.Answers++;
                if (wrongly == 0 || mistakes.NextDouble() >= wrongly) continue;
                var isExtra = included.Add(row.Row.Line);
                if (!isExtra) included.Remove(row.Row.Line);
                off[row.Row.AmountCents] = off.GetValueOrDefault(row.Row.AmountCents) + (isExtra ? 1 : -1);
                var (one, other) = isFile ? measured.InFiles : measured.InFetches;
                var now = isExtra ? (one + 1, other) : (one, other + 1);
                if (isFile) measured.InFiles = now;
                else measured.InFetches = now;
            }

            return included;
        }

        // Somebody who looks properly: as many of one amount go in as there really were.
        IEnumerable<int> Needed(IReadOnlyList<PlannedRow> rows)
        {
            foreach (var alike in rows.Where(r => r.State == RowState.PossibleDuplicate).GroupBy(r => r.Row.AmountCents))
            {
                var real = payments.Count(p => p.Cents == alike.Key && everyone.Contains(p.Number));
                // What they got wrong before they don't know of, so it doesn't put the next answer right.
                var there = -off.GetValueOrDefault(alike.Key) + ledger.All.Count(k => k.Cents == alike.Key) + rows.Count(r => r.State == RowState.New && r.Row.AmountCents == alike.Key);
                foreach (var row in alike.Take(Math.Max(0, real - there))) yield return row.Row.Line;
            }
        }

        ParsedFile File(DateOnly from, DateOnly to)
        {
            var given = payments.Where(p => p.Posted <= to && FileDay(p) >= from).OrderBy(FileDay).ToList();
            byLine.Clear();
            byLine.AddRange(given.Select(p => p.Number));
            var rows = given.Select((p, i) => new ParsedRow(i + 1, FileDay(p), p.Cents, p.Words, fileIds ? $"F{p.Number}" : null)).ToList();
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
    /// <summary>As many again, whose people answer one question in ten the wrong way round. What a fetch got wrong can be put right a payment at a time; what a file did, by removing the file.</summary>
    [Fact]
    public void What_somebody_answers_wrongly_about_a_fetch_can_be_put_right_afterwards()
    {
        var measured = InventedHousehold.Measure(Told("FEED_HOUSEHOLDS", 60), Told("FEED_FIRST", 1000), wrongly: 0.1);
        output.WriteLine(measured.ToString());
        Assert.True(measured.Twice + measured.Missing > 0);
        Assert.True(measured.StillTwice + measured.StillMissing <= measured.InFiles.Extra + measured.InFiles.Lost, measured.ToString());
    }

    [Fact]
    public void Ordinary_households_are_seldom_asked_and_nothing_goes_wrong_without_a_word()
    {
        var measured = InventedHousehold.Measure(Told("FEED_HOUSEHOLDS", 60), Told("FEED_FIRST", 1000));
        output.WriteLine(measured.ToString());
        Assert.Equal((0, 0), (measured.Twice, measured.Missing));
        Assert.True(measured.Waits[2] * 50 <= measured.Fetches[2], measured.ToString());
    }

    private static int Told(string name, int otherwise) => int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var many) ? many : otherwise;
}
