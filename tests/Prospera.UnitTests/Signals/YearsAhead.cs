using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>Invented households with years of records and a year after them, for what a year's course and a likely range would be worth. The same for the same seed.</summary>
internal sealed class YearsAhead
{
    /// <summary>What is paid on a day: how likely, how much in the mean, and how much that differs. With the sign of its flow.</summary>
    private sealed record Part(string Name, char Way, Func<DateOnly, double> Chance, Func<DateOnly, double> Mean, double Spread, string Text)
    {
        /// <summary>What its sign does to the money at hand.</summary>
        public int AtHand => Way == 'o' || Way == 't' ? -1 : 1;
    }

    public static readonly string[] Seasonal = ["December twice as dear", "December dearer, by another amount each year", "December a third dearer", "winter power", "school terms", "a yearly and a quarterly bill"],
        Without = ["steady", "noisy", "odd month last year", "a holiday in another month each year", "spending rose last year", "spending fell last year"],
        Changing = ["one-offs", "rent rose", "new job", "casual pay"];

    private readonly List<Part> parts = [];
    private readonly Random random;
    private int ids;

    /// <summary>A Monday, in another month for each seed.</summary>
    public DateOnly Today { get; }
    public DateOnly Since { get; }
    public IReadOnlyList<PaymentFlow> Flows { get; }
    public IReadOnlyList<Payment> Records { get; }

    /// <summary>What really came after, by day: more in than out is positive. It has what nobody could know.</summary>
    private readonly Dictionary<DateOnly, long> after = [];

    /// <param name="isPayPlanned">Whether a regular pay is a recurring item, and so in no average.</param>
    /// <param name="moves">Whether money goes to shares and off a loan, more and less each time.</param>
    /// <param name="jumps">Whether a lot goes to shares at once about every second year.</param>
    public YearsAhead(string kind, int weeks, int seed, bool isPayPlanned = false, bool moves = false, bool jumps = false)
    {
        random = new(seed);
        var first = new DateOnly(2026, 1, 1).AddMonths(seed % 12);
        Today = first.AddDays((8 - (int)first.DayOfWeek) % 7);
        Since = Today.AddDays(-7 * weeks);
        Add(kind);
        if (isPayPlanned && kind is not ("casual pay" or "new job")) parts.RemoveAll(p => p.Way == 'i');
        if (moves)
        {
            parts.Add(new("shares", 't', d => d.Day == 3 ? 1 : 0, _ => 900, 0.4, ""));
            parts.Add(new("loan", 't', _ => 1 / 70.0, _ => 2_500, 0.5, ""));
            if (jumps) parts.Add(new("shares", 't', _ => 1 / 700.0, _ => 20_000, 0.3, ""));
        }

        var end = Today.AddDays(7 * 52);
        var flows = new List<PaymentFlow>();
        foreach (var part in parts)
        {
            var paid = new List<Payment>();
            for (var on = Since; on < end; on = on.AddDays(1))
            {
                if (random.NextDouble() >= part.Chance(on)) continue;
                var cents = (long)(part.Mean(on) * 100 * Math.Exp((part.Spread * Normal()) - (part.Spread * part.Spread / 2)));
                if (cents == 0) continue;
                if (on < Today) paid.Add(new(new(seed, (short)(++ids >> 15), (short)(ids & 0x7fff), new byte[8]), Everyday, on, part.Way == 'o' ? -cents : cents, part.Text.Length > 0 ? part.Text : $"Shop {(char)('A' + random.Next(26))}{(char)('A' + random.Next(26))}"));
                else after[on] = after.GetValueOrDefault(on) + (part.AtHand * cents);
            }

            flows.Add(new(part.Name, part.Way == 'o', paid, new(Today.AddDays(-7 * Math.Min(13, weeks)), Today.AddDays(-1)), Since, IsTransfer: part.Way == 't', Group: part.Way switch { 'o' => "out", 'i' => "in", _ => null }, AtHand: part.Way == 't' ? -1 : 1));
        }

        // The parts of one category are one flow.
        Flows = [.. flows.GroupBy(f => (f.Name, f.MoneyOut)).Select(g => g.First() with { Payments = [.. g.SelectMany(f => f.Payments).OrderBy(p => p.On)] })];
        Records = [.. Flows.Where(f => !f.IsTransfer).SelectMany(f => f.Payments).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)];
    }

    private static readonly Guid Everyday = new("11111111-1111-1111-1111-111111111111");

    private double Normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());

    /// <summary>What is to be expected of spending on a day, in cents: what a forecast can know at best.</summary>
    public double Expected(DateOnly on) => parts.Where(p => p.Way == 'o').Sum(p => p.Chance(on) * p.Mean(on) * 100);

    /// <summary>What really came in less what went out, in some weeks from today.</summary>
    public long Came(int weeks) => after.Where(a => a.Key < Today.AddDays(7 * weeks)).Sum(a => a.Value);

    private void Add(string kind)
    {
        double Of(double middle, double part) => middle * Math.Exp(part * Normal());
        Func<DateOnly, double> On(params DayOfWeek[] days) => d => days.Contains(d.DayOfWeek) ? 1 : 0;
        Func<DateOnly, double> Each(double times) => _ => times;
        Func<DateOnly, double> Day(int day) => d => d.Day == day ? 1 : 0;
        // More or less than usual on a day, by what the household is.
        var odd = Today.AddMonths(-random.Next(2, 11));
        var turned = Today.AddDays(-7 * random.Next(16, 45));
        var away = Enumerable.Range(2020, 10).ToDictionary(y => y, _ => random.Next(1, 13));
        Func<DateOnly, double> times = kind switch
        {
            "December twice as dear" => d => d.Month == 12 ? 2 : 1,
            "December dearer, by another amount each year" => d => d.Month == 12 ? 1.2 + (away[d.Year] / 10.0) : 1,
            "December a third dearer" => d => d.Month == 12 ? 1.33 : 1,
            "odd month last year" => d => d.Year == odd.Year && d.Month == odd.Month ? 2.2 : 1,
            "a holiday in another month each year" => d => away[d.Year] == d.Month ? 2.2 : 1,
            "spending rose last year" => d => d < turned ? 1 : 1.35,
            "spending fell last year" => d => d < turned ? 1 : 0.74,
            _ => _ => 1,
        };
        var (groceries, fuel, meals, other) = (Of(120, 0.2), Of(75, 0.1), Of(50, 0.2), Of(85, 0.3));
        parts.Add(new("groceries", 'o', On(DayOfWeek.Tuesday, DayOfWeek.Saturday), d => groceries * times(d), 0.3, ""));
        parts.Add(new("fuel", 'o', Each(0.1), d => fuel * (kind.StartsWith("December", StringComparison.Ordinal) ? 1 : times(d)), 0.15, "Any Fuel"));
        parts.Add(new("eating out", 'o', Each(0.29), d => meals * times(d), 0.5, ""));
        parts.Add(new("shopping", 'o', Each(0.08), d => other * times(d), 0.6, ""));
        parts.Add(new("phone", 'o', Day(12), _ => 65, 0, "Any Phone"));
        var pay = Of(1_250, 0.1);
        if (kind == "casual pay") parts.Add(new("pay", 'i', On(DayOfWeek.Thursday), _ => pay, 0.35, "Any Employer"));
        else if (kind == "new job") parts.Add(new("pay", 'i', d => d.DayNumber % 14 == 3 ? 1 : 0, d => 2 * pay * (d < turned ? 1 : 1.3), 0, "Any Employer"));
        else parts.Add(new("pay", 'i', d => d.DayNumber % 14 == 3 ? 1 : 0, _ => 2 * pay, 0, "Any Employer"));
        switch (kind)
        {
            case "noisy":
                parts.Add(new("things", 'o', Each(1 / 25.0), _ => 420, 0.9, ""));
                break;
            case "one-offs":
                parts.Add(new("things", 'o', Each(1 / 25.0), _ => 420, 0.9, ""));
                parts.Add(new("large", 'o', Each(1 / 180.0), _ => 3_000, 0.6, ""));
                break;
            case "rent rose":
                parts.Add(new("rent", 'o', On(DayOfWeek.Wednesday), d => d < turned ? 480 : 560, 0, "Any Agent"));
                break;
            case "winter power":
                parts.Add(new("power", 'o', Day(18), d => d.Month is >= 6 and <= 9 ? 460 : 190, 0.1, "Any Power"));
                break;
            case "school terms":
                parts.Add(new("lessons", 'o', d => d.DayOfWeek == DayOfWeek.Monday && IsTerm(d) ? 1 : 0, _ => 260, 0.05, "Any School"));
                break;
            case "a yearly and a quarterly bill":
                var month = random.Next(1, 13);
                parts.Add(new("insurance", 'o', d => d.Month == month && d.Day == 9 ? 1 : 0, _ => 1_900, 0.03, "Any Insurer"));
                parts.Add(new("water", 'o', d => d.Month % 3 == month % 3 && d.Day == 20 ? 1 : 0, _ => 380, 0.1, "Any Water"));
                break;
        }

        static bool IsTerm(DateOnly d) => (d.Month * 100) + d.Day is (>= 128 and <= 402) or (>= 420 and <= 626) or (>= 714 and <= 918) or (>= 1006 and <= 1212);
    }
}
