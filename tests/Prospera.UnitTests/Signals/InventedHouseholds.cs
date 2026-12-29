using Prospera.Server.Forecasts;
using Prospera.Server.Forecasts.Signals;

namespace Prospera.UnitTests.Signals;

/// <summary>A flow, and what of it goes on a week from today, with the sign of its payments.</summary>
internal sealed record KnownFlow(PaymentFlow Flow, long TruthWeekly);

/// <summary>Records whose truth is known, up to <see cref="InventedHouseholds.Today"/>.</summary>
internal sealed record InventedHousehold(IReadOnlyList<KnownFlow> Known, IReadOnlyDictionary<Guid, DateOnly> Latest)
{
    public IReadOnlyList<PaymentFlow> Flows => [.. Known.Select(k => k.Flow)];

    /// <summary>What <c>PlanBuilder</c> gives as the records: no transfers, and nothing small.</summary>
    public IReadOnlyList<Payment> Records => [.. Known.Where(k => !k.Flow.IsTransfer).SelectMany(k => k.Flow.Payments).Where(p => Math.Abs(p.Cents) >= RecentPayments.LeastAlikeCents)];

    public InventedHousehold Reversed() => this with { Known = [.. Known.Select(k => k with { Flow = k.Flow with { Payments = [.. k.Flow.Payments.Reverse()] } })] };
}

/// <summary>Invented households, each the same for the same seed. Nothing in them is anybody's.</summary>
internal static class InventedHouseholds
{
    /// <summary>A Monday.</summary>
    public static readonly DateOnly Today = new(2026, 12, 28);

    public static readonly IReadOnlyDictionary<string, Func<int, InventedHousehold>> All = new Dictionary<string, Func<int, InventedHousehold>>
    {
        ["steady"] = s => new Maker(s).Steady().Done(),
        ["car, holiday, refund"] = s => new Maker(s).Steady().OneOffs().Done(),
        ["rent rose"] = s => new Maker(s).Steady().RentRose().Done(),
        ["new job"] = s => new Maker(s).Steady(pay: false).NewJob().Done(),
        ["old job ended"] = s => new Maker(s).Steady().JobEnded().Done(),
        ["quarterly and yearly bill"] = s => new Maker(s).Steady().Bills().Done(),
        ["December twice as dear"] = s => new Maker(s).Steady(december: 2).Done(),
        ["six weeks"] = s => new Maker(s, 6).Steady().Done(),
        ["nothing"] = s => new Maker(s).Done(),
        ["rent elsewhere for 5 weeks"] = s => new Maker(s, 52).Steady().RentElsewhere().Done(),
        ["savings raised"] = s => new Maker(s).Steady(saves: false).SavingsRaised().Done(),
        ["holiday withdrawals"] = s => new Maker(s).Steady().Withdrawals().Done(),
        ["monthly job for 3 months"] = s => new Maker(s).Steady(pay: false).MonthlyJob().Done(),
        ["account quiet since July"] = s => new Maker(s).Steady().Quiet().Done(),
        ["card from 13 weeks ago"] = s => new Maker(s, 52).Steady().Card().Done(),
        ["transfers twice a year"] = s => new Maker(s).Steady().TwiceAYear().Done(),
        ["middling one-offs"] = s => new Maker(s).Steady().MiddlingOneOffs().Done(),
        ["monthly rent elsewhere"] = s => new Maker(s).Steady().MonthlyRentElsewhere().Done(),
        ["groceries dearer"] = s => new Maker(s).Steady().GroceriesDearer().Done(),
        ["several large one-offs"] = s => new Maker(s).Steady().LargeOneOffs().Done(),
    };

    /// <summary>Ordinary spending with nothing in it to find.</summary>
    public static InventedHousehold Noise(int seed) => new Maker(seed).Steady().Done();

    private sealed class Maker(int seed, int weeks = 104)
    {
        private readonly Random random = new(seed);
        private readonly DateOnly since = Today.AddDays(-7 * weeks);
        private readonly List<KnownFlow> flows = [];
        private readonly Dictionary<Guid, DateOnly> latest = [];
        private readonly Guid everyday = Id(seed, 1), joint = Id(seed, 2);
        private int ids;

        private static Guid Id(int seed, int n) => new(seed, (short)(n >> 16), (short)n, 1, 2, 3, 4, 5, 6, 7, 8);

        private Payment Paid(DateOnly on, long cents, string text, Guid? account = null) => new(Id(seed, 100 + ids++), account ?? everyday, on, cents, text);

        /// <summary>Around the middle: two thirds are within the part of it either side, and now and then one is far more.</summary>
        private long About(long middle, double part)
        {
            var normal = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            return Math.Max(1, (long)(middle * Math.Exp(part * normal)));
        }

        private DateOnly WeeksAgo(int count) => Today.AddDays(-7 * count);

        /// <summary>One in between so many weeks ago, on any day of that week.</summary>
        private DateOnly Between(int far, int near) => WeeksAgo(random.Next(near, far + 1)).AddDays(random.Next(7));

        private static IEnumerable<DateOnly> Every(int days, DateOnly first, DateOnly before)
        {
            for (var on = first; on < before; on = on.AddDays(days)) yield return on;
        }

        private static IEnumerable<DateOnly> Monthly(int day, int months, DateOnly from, DateOnly before)
        {
            for (var on = new DateOnly(from.Year, from.Month, day); on < before; on = on.AddMonths(months))
            {
                if (on >= from) yield return on;
            }
        }

        private void Add(string name, bool moneyOut, IEnumerable<Payment> payments, long truth, bool isTransfer = false, DateOnly? both = null) =>
            flows.Add(new(new(name, moneyOut, [.. payments.Where(p => p.On >= since && p.On < Today)], new(WeeksAgo(Math.Min(13, weeks)), Today.AddDays(-1)), since, isTransfer, both, isTransfer ? null : moneyOut ? "out" : "in"), truth));

        /// <summary>Adds to what a flow has, without a change to what goes on.</summary>
        private void AddTo(string name, params Payment[] more)
        {
            var at = flows.FindIndex(f => f.Flow.Name == name);
            flows[at] = flows[at] with { Flow = flows[at].Flow with { Payments = [.. flows[at].Flow.Payments, .. more] } };
        }

        public Maker Steady(bool pay = true, bool saves = true, int december = 1)
        {
            var (groceries, fuel, meals) = (About(110_00, 0.2), About(75_00, 0.1), About(48_00, 0.2));
            long Dear(DateOnly on) => on.Month == 12 ? december : 1;
            // The mean of such a payment is a little above its middle, and a year with a dear December has 13 months' worth.
            long Truth(double each, double part, double times) => -(long)(each * Math.Exp(part * part / 2) * times * (11 + december) / 12);
            Add("groceries", true, Every(7, since, Today).SelectMany(w => new[] { 1, 5 }.Select(d => Paid(w.AddDays(d), -About(groceries, 0.3) * Dear(w), d == 1 ? "Any Market 123" : "Corner Store 9"))), Truth(groceries, 0.3, 2));
            Add("fuel", true, Every(7, since, Today).Where(_ => random.Next(10) < 7).Select(w => Paid(w.AddDays(random.Next(7)), -About(fuel, 0.15) * Dear(w), "Any Fuel")), Truth(fuel, 0.15, 0.7));
            Add("eating out", true, Every(1, since, Today).Where(_ => random.Next(7) < 2).Select(d => Paid(d, -About(meals, 0.5) * Dear(d), $"Cafe {"ABCDEFGH"[random.Next(8)]}")), Truth(meals, 0.5, 2));
            Add("phone", true, Monthly(12, 1, since, Today).Select(d => Paid(d, -65_00, "Any Phone")), -65_00 * 12 / 52);
            if (pay) Add("pay", false, Every(14, since.AddDays(3), Today).Select(d => Paid(d, 2_600_00, "Any Employer")), 1_300_00);
            if (saves) Add("to savings", false, Every(7, since.AddDays(4), Today).Select(d => Paid(d, 200_00, "")), 200_00, isTransfer: true);
            return this;
        }

        public Maker OneOffs()
        {
            Add("car", true, [Paid(Between(12, 1), -About(24_000_00, 0.2), "Any Motors")], 0);
            var away = Between(11, 3);
            AddTo("eating out", [.. Enumerable.Range(0, 6).Select(i => Paid(away.AddDays(i), -About(420_00, 0.15), $"Hotel {"KLMNOP"[i]}"))]);
            AddTo("groceries", Paid(Between(12, 1), About(900_00, 0.1), "Any Appliances refund"));
            return this;
        }

        public Maker RentRose()
        {
            var on = WeeksAgo(random.Next(4, 40));
            Add("rent", true, Every(7, since.AddDays(2), Today).Select(d => Paid(d, d < on ? -480_00 : -620_00, "Any Agent")), -620_00);
            return this;
        }

        public Maker NewJob()
        {
            var on = WeeksAgo(random.Next(4, 40));
            Add("pay", false, [.. Every(14, since.AddDays(3), on).Select(d => Paid(d, 2_600_00, "Old Employer")), .. Every(14, on.AddDays(3), Today).Select(d => Paid(d, 3_700_00, "New Employer"))], 1_850_00);
            return this;
        }

        public Maker JobEnded()
        {
            var on = WeeksAgo(random.Next(5, 40));
            Add("second job", false, Every(7, since.AddDays(1), on).Select(d => Paid(d, About(450_00, 0.1), "Second Employer")), 0);
            return this;
        }

        public Maker Bills()
        {
            Add("power", true, Monthly(random.Next(1, 28), 3, since.AddMonths(random.Next(3)), Today).Select(d => Paid(d, -About(420_00, 0.12), "Any Power")), -420_00 * 4 / 52);
            var month = random.Next(0, 12);
            Add("insurance", true, Enumerable.Range(0, 2).Select(i => Paid(since.AddDays(5 + (month * 30) + (i * 365)), -1_900_00 - (i * 90_00), "Any Insurer")), -1_990_00 / 52);
            return this;
        }

        public Maker RentElsewhere()
        {
            Add("rent", true, [.. Every(7, since.AddDays(2), WeeksAgo(5)).Select(d => Paid(d, -500_00, "Any Agent")), .. Every(7, WeeksAgo(5).AddDays(4), Today).Select(d => Paid(d, -600_00, "Other Homes", joint))], -600_00);
            return this;
        }

        public Maker SavingsRaised()
        {
            var on = WeeksAgo(random.Next(4, 40));
            Add("to savings", false, Every(7, since.AddDays(4), Today).Select(d => Paid(d, d < on ? 200_00 : 350_00, "")), 350_00, isTransfer: true);
            return this;
        }

        public Maker Withdrawals()
        {
            var on = WeeksAgo(random.Next(8, 30));
            Add("from savings", false, Every(7, on.AddDays(1), on.AddDays(28)).Select(d => Paid(d, 1_000_00, "")), 0, isTransfer: true);
            return this;
        }

        public Maker MonthlyJob()
        {
            Add("pay", false, new[] { new DateOnly(2026, 10, 15), new(2026, 11, 15), new(2026, 12, 15) }.Select(d => Paid(d, 5_500_00, "Any Employer")), 5_500_00 * 12 / 52);
            return this;
        }

        public Maker Quiet()
        {
            var last = new DateOnly(2026, 7, random.Next(1, 29));
            Add("to the quiet account", false, Every(7, since.AddDays(1), last).Select(d => Paid(d, 200_00, "")), 0, isTransfer: true, both: last);
            return this;
        }

        public Maker Card()
        {
            var card = Id(seed, 3);
            Add("card", true, Every(7, WeeksAgo(13), Today).SelectMany(w => new[] { 0, 3, 5 }.Select(d => Paid(w.AddDays(d), -About(130_00, 0.2), "Card shop", card))), -(long)(390_00 * Math.Exp(0.02)));
            return this;
        }

        public Maker TwiceAYear()
        {
            Add("to the fund", false, new[] { 2025, 2026 }.SelectMany(y => new[] { Paid(new(y, 6, random.Next(5, 25)), 4_000_00, ""), Paid(new(y, 12, random.Next(5, 25)), 7_000_00, "") }), 11_000_00 / 52, isTransfer: true);
            return this;
        }

        public Maker LargeOneOffs()
        {
            AddTo("to savings", [.. new long[] { 6_000_00, 30_000_00, 14_000_00, 2_500_00 }.Select((c, i) => Paid(Between(100 - (i * 25), 77 - (i * 25)), About(c, 0.1), ""))]);
            return this;
        }

        /// <summary>None of them near $1,000, all more than their flow has at once.</summary>
        public Maker MiddlingOneOffs()
        {
            AddTo("groceries", [.. Enumerable.Range(0, 5).Select(i => Paid(Between(102 - (i * 20), 85 - (i * 20)), -About(650_00, 0.2), $"Big Shop {"KLMNO"[i]}"))]);
            AddTo("fuel", Paid(Between(12, 1), -About(380_00, 0.15), "Tyres"));
            AddTo("eating out", Paid(Between(12, 1), -About(450_00, 0.2), "A party"));
            return this;
        }

        /// <summary>By four tenths, for what differs from week to week by nearly as much.</summary>
        public Maker GroceriesDearer()
        {
            var on = WeeksAgo(random.Next(5, 14));
            var at = flows.FindIndex(f => f.Flow.Name == "groceries");
            flows[at] = new(flows[at].Flow with { Payments = [.. flows[at].Flow.Payments.Select(p => p.On < on ? p : p with { Cents = p.Cents * 14 / 10 })] }, flows[at].TruthWeekly * 14 / 10);
            return this;
        }

        public Maker MonthlyRentElsewhere()
        {
            var on = Today.AddMonths(-random.Next(1, 9));
            Add("rent", true, [.. Monthly(1, 1, since, on).Select(d => Paid(d, -2_000_00, "Any Agent")), .. Monthly(3, 1, new(on.Year, on.Month, 28), Today).Select(d => Paid(d, -2_500_00, "Other Homes", joint))], -2_500_00 * 12 / 52);
            return this;
        }

        public InventedHousehold Done()
        {
            foreach (var account in flows.SelectMany(f => f.Flow.Payments).Select(p => p.Account).Distinct()) latest[account] = Today.AddDays(-1);
            return new(flows, latest);
        }
    }
}
