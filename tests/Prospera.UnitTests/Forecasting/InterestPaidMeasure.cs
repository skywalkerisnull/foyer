using System.Globalization;
using Prospera.Forecasting;
using Prospera.Forecasting.Checks;

namespace Prospera.UnitTests.Forecasting;

/// <summary>
/// How often the rate offered for a savings account is right, on thousands of invented ones: the figures in the design come from here. The same ones each time.
/// What is right is what the account's balance of the last month earns with its bonus, if it has one.
/// </summary>
public sealed class InterestPaidMeasure(ITestOutputHelper output)
{
    private const int Each = 400;

    /// <param name="offered">At least this many in a hundred are offered a rate.</param>
    /// <param name="near">Of those, at least this many in a hundred are within 0.05 of it.</param>
    /// <param name="wrong">At most this many in a thousand are out by more than 0.25.</param>
    [Theory]
    [InlineData("plain", 99, 99, 0)]
    [InlineData("small", 5, 98, 0)]
    [InlineData("bonus", 84, 99, 4)]
    [InlineData("change", 53, 98, 0)]
    [InlineData("tiers", 62, 99, 0)]
    [InlineData("all", 60, 97, 4)]
    [InlineData("month missing", 4, 90, 20)]
    [InlineData("opening unknown", 0, 0, 0)]
    // Nothing can tell that an opening somebody gave is wrong when the balance hardly moves: the rate is out by as much as the balance is.
    [InlineData("opening wrong", 0, 0, 500)]
    public void Of_many_invented_accounts_the_rate_offered_is_near_or_there_is_none(string kind, int offered, int near, int wrong)
    {
        var random = new Random(20261230);
        var (told, close, far, worst) = (0, 0, 0, 0m);
        for (var i = 0; i < Each * 5; i++)
        {
            var (account, records) = Make(random, kind, (PaidOn)(i % 5));
            if (InterestChecker.Paid(records) is not { } rate) continue;
            told++;
            var apart = Math.Abs(rate.RateBp - account.TrueBp);
            if (apart <= 5.5m) close++;
            if (apart > 25) far++;
            if (far <= 6 && apart > 25) output.WriteLine($"  {account.PaidOn} {rate.RateBp} for {account.TrueBp:0}, {rate.Agreeing} agree {rate.Less} less; missed {string.Join(',', account.Missed ?? [])} rates {string.Join(' ', account.Rates.Select(r => $"{r.RateBp} from {r.From:MMdd}"))} [{string.Join(' ', rate.Periods.Select(p => $"{p.LowestBp}-{p.HighestBp}"))}]");
            worst = Math.Max(worst, apart);
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{kind}: of {Each * 5}, {100m * told / (Each * 5):0.0}% offered; of those {100m * close / Math.Max(1, told):0.0}% within 0.05 and {far} ({100m * far / Math.Max(1, told):0.00}%) out by over 0.25; worst {worst / 100:0.00}"));
        Assert.InRange(100m * told / (Each * 5), offered, 100);
        Assert.InRange(100m * close / Math.Max(1, told), near, 100);
        Assert.InRange(1000m * far / Math.Max(1, told), 0, wrong);
    }

    private static (InventedSavings, PaidRecords) Make(Random random, string kind, PaidOn on)
    {
        var all = kind is "all" or "month missing" or "opening unknown" or "opening wrong";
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

        var bonus = Has("bonus", 4);
        if (bonus) rates = [.. rates.Select(r => r with { RateBp = Math.Max(5, r.RateBp / 8) })];
        List<int> missed = bonus ? [.. Enumerable.Range(0, months).Where(_ => random.Next(6) == 0)] : [];
        long? cap = Has("tiers", 2) ? (long)(opening * (0.4 + random.NextDouble())) : null;
        var account = new InventedSavings(on, opening, [.. rates.GroupBy(r => r.From).Select(g => g.Last()).OrderBy(r => r.From)], moves, months, bonus ? random.Next(20, 90) * 5 : 0, missed, random.Next(2) == 0, cap, random.Next(0, 40) * 5, random.Next(4) == 0).Run();
        // Its balance here begins at nothing, or is wrong by up to a fifth.
        if (kind == "opening unknown") return (account, account.Records(wrongBy: -opening) with { OpeningIsKnown = false });
        if (kind == "opening wrong") return (account, account.Records(wrongBy: (long)(opening * (random.NextDouble() - 0.5) * 0.4)));
        if (kind != "month missing" || account.Paid.Count < 5) return (account, account.Records());

        // A payment that isn't there, with what else moved that month.
        var records = account.Records();
        var lost = account.Paid[random.Next(1, account.Paid.Count - 1)].On;
        bool Stays(Entry e) => (e.On.Year, e.On.Month) != (lost.Year, lost.Month);
        return (account, records with { Account = records.Account with { Entries = [.. records.Account.Entries.Where(Stays)] }, Paid = [.. records.Paid.Where(Stays)] });
    }
}
