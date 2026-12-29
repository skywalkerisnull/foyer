using System.Globalization;
using Prospera.Forecasting;
using Prospera.Forecasting.Checks;

namespace Prospera.UnitTests.Forecasting;

/// <summary>
/// How often the rate offered for a savings account is right, on thousands of invented ones: the figures in the design come from here. The same ones each time.
/// What is right is what the account's balance of the last month earns with its bonus, if it has one, by the rate at that month's end.
/// </summary>
public sealed class InterestPaidMeasure(ITestOutputHelper output)
{
    private const int Each = 400;

    /// <param name="offered">At least this many in a hundred are offered a rate.</param>
    /// <param name="near">Of those, at least this many in a hundred are within 0.05 of it, or 0.15 when it is a rate that moves.</param>
    /// <param name="wrong">At most this many in a thousand are out by more than 0.25.</param>
    [Theory]
    [InlineData("plain", 99, 99, 0)]
    [InlineData("small", 5, 98, 0)]
    [InlineData("bonus", 87, 99, 4)]
    [InlineData("change", 94, 87, 20)]
    [InlineData("tiers", 95, 98, 0)]
    [InlineData("all", 75, 94, 14)]
    [InlineData("month missing", 5, 87, 20)]
    // Half a year of a rate that moves in most months, held against what it is on the day of the offer.
    [InlineData("moving", 84, 82, 18)]
    // The bank's balance is always there but in these: an opening somebody typed, with nothing to hold it against or with a balance that shows it is wrong.
    [InlineData("typed", 0, 0, 0)]
    [InlineData("typed wrong", 0, 0, 0)]
    [InlineData("opening unknown", 0, 0, 0)]
    public void Of_many_invented_accounts_the_rate_offered_is_near_or_there_is_none(string kind, int offered, int near, int wrong)
    {
        var random = new Random(20261230);
        var (told, close, near15, alone, far, worst) = (0, 0, 0, 0, 0, 0m);
        for (var i = 0; i < Each * 5; i++)
        {
            var (account, records) = Make(random, kind, (PaidOn)(i % 5));
            if (InterestChecker.Paid(records) is not { IsProven: true } rate) continue;
            told++;
            if (rate.Moving.Count > 0) alone++;
            var apart = Math.Abs(rate.RateBp - (kind == "moving" ? account.NowBp : account.TrueBp));
            if (apart <= 15.5m) near15++;
            if (apart <= 5.5m) close++;
            if (apart > 25) far++;
            if (far <= 6 && apart > 25) output.WriteLine($"  {account.PaidOn} {rate.RateBp} for {account.TrueBp:0}, {rate.Agreeing} agree {rate.Less} less; missed {string.Join(',', account.Missed ?? [])} rates {string.Join(' ', account.Rates.Select(r => $"{r.RateBp} from {r.From:MMdd}"))} [{string.Join(' ', rate.Periods.Select(p => $"{p.LowestBp}-{p.HighestBp}"))}]");
            worst = Math.Max(worst, apart);
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{kind}: of {Each * 5}, {100m * told / (Each * 5):0.0}% offered; of those {100m * close / Math.Max(1, told):0.0}% within 0.05, {100m * near15 / Math.Max(1, told):0.0}% within 0.15 ({100m * alone / Math.Max(1, told):0.0}% the last month alone) and {far} ({100m * far / Math.Max(1, told):0.00}%) out by over 0.25; worst {worst / 100:0.00}"));
        Assert.InRange(100m * told / (Each * 5), offered, 100);
        Assert.InRange(100m * (kind == "moving" ? near15 : close) / Math.Max(1, told), near, 100);
        Assert.InRange(1000m * far / Math.Max(1, told), 0, wrong);
    }

    private static (InventedSavings, PaidRecords) Make(Random random, string kind, PaidOn on)
    {
        var all = kind is "all" or "month missing" or "typed" or "typed wrong" or "opening unknown";
        bool Has(string what, int inTen) => kind == what || (all && random.Next(10) < inTen);
        var opening = Has("small", 2) ? random.Next(100_00, 3_000_00) : random.Next(3_000_00, 150_000_00);
        var moves = new List<Entry>();
        var (months, held) = (random.Next(4, 14), (long)opening);
        for (var day = InventedSavings.Opened.AddDays(random.Next(1, 14)); day < InventedSavings.Opened.AddMonths(months + 1); day = day.AddDays(random.Next(3, 30)))
        {
            var cents = random.Next(3) == 0 ? -(long)(held * random.NextDouble() * 0.3) : (long)(opening * random.NextDouble() * 0.12);
            held += cents;
            moves.Add(new(day, cents));
        }

        // A third never move at all.
        if (random.Next(3) == 0) moves.Clear();
        var whole = random.Next(4) == 0 ? 1 : 5;
        var rate = random.Next(100 / whole, 550 / whole) * whole;
        var rates = new List<RateStep> { new(InventedSavings.Opened, rate) };
        for (var changes = Has("change", 4) ? random.Next(1, 3) : 0; changes > 0; changes--)
        {
            rate = Math.Max(50, rate + new[] { -50, -25, -25, -15, -10, 10, 25, 25, 50 }[random.Next(9)]);
            rates.Add(new(InventedSavings.Opened.AddDays(random.Next(20, months * 30)), rate));
        }

        if (kind == "moving")
        {
            // Steady at first, and then on some day of most months 0.10 to 0.30 more or less, mostly the same way.
            (months, rate) = (random.Next(8, 14), random.Next(450, 600));
            rates = [new(InventedSavings.Opened, rate)];
            var way = random.Next(2) == 0 ? -1 : 1;
            for (var month = months - 6; month < months; month++)
            {
                if (random.Next(5) == 0) continue;
                rate += random.Next(10, 31) * (random.Next(6) == 0 ? -way : way);
                rates.Add(new(InventedSavings.Opened.AddMonths(month).AddDays(random.Next(0, 28)), rate));
            }
        }

        var bonus = kind == "moving" || Has("bonus", 4);
        if (bonus && kind != "moving") rates = [.. rates.Select(r => r with { RateBp = Math.Max(5, r.RateBp / 8) })];
        // Without its bonus of 2.5% it is under four fifths of itself.
        if (kind == "moving") rates = [.. rates.Select(r => r with { RateBp = r.RateBp - 250 })];
        List<int> missed = kind == "moving" ? [random.Next(0, 12)] : bonus ? [.. Enumerable.Range(0, months).Where(_ => random.Next(6) == 0)] : [];
        long? cap = Has("tiers", 2) ? (long)(opening * (0.4 + random.NextDouble())) : null;
        var account = new InventedSavings(on, opening, [.. rates.GroupBy(r => r.From).Select(g => g.Last()).OrderBy(r => r.From)], moves, months, kind == "moving" ? 250 : bonus ? random.Next(20, 90) * 5 : 0, missed, random.Next(2) == 0, cap, random.Next(0, 40) * 5, random.Next(4) == 0).Run();
        // Typed by somebody, wrong by up to a fifth or not at all given: nothing of the bank's, or a balance on the last day that differs.
        if (kind == "typed") return (account, account.Records(banks: []));
        if (kind == "typed wrong") return (account, account.Records(wrongBy: (long)(opening * (0.01 + random.NextDouble() * 0.19)) * (random.Next(2) == 0 ? 1 : -1)));
        if (kind == "opening unknown") return (account, account.Records(wrongBy: -opening));
        if (kind != "month missing" || account.Paid.Count < 5) return (account, account.Records());

        // A payment that isn't there, with what else moved that month.
        var records = account.Records();
        var lost = account.Paid[random.Next(1, account.Paid.Count - 1)].On;
        bool Stays(Entry e) => (e.On.Year, e.On.Month) != (lost.Year, lost.Month);
        return (account, records with { Account = records.Account with { Entries = [.. records.Account.Entries.Where(Stays)] }, Paid = [.. records.Paid.Where(Stays)] });
    }
}
