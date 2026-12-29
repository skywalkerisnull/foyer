using Prospera.Server.Transactions;

namespace Prospera.UnitTests.Transactions;

/// <summary>
/// Invented households whose truth is known, imported a week at a time, where one sender passes money on. That sender also shares out money, regularly and once, some of it is saved,
/// and people are paid by transfer: in amounts that meet by chance. What Prospera zeroes out by itself must never be spending or income.
/// </summary>
public sealed class StraightThroughHouseholdsTests
{
    private const string Sender = "ALEXANDRA M EXAMPLE";
    private const int Households = 400, Weeks = 52;
    private static readonly DateOnly Start = new(2026, 1, 5);
    private static readonly long[] Round = [20_00, 30_00, 50_00, 60_00, 80_00, 100_00, 120_00, 150_00, 200_00, 250_00, 400_00, 500_00];
    private static readonly long[] Odd = [13_50, 18_95, 24_50, 32_75, 45_00, 47_80, 65_00, 72_35, 85_00, 99_95, 115_00, 137_40, 165_00, 212_35, 385_00];
    private static readonly string[] Asked = ["Groceries", "Contribution", "Housekeeping", "Holiday savings", "Thanks", "Birthday present", "House kitty", "Invoice 4471", "Money for bills", ""];
    private static readonly string[] Kitties = ["Kitty", "Our pool", "Rainy day", "Nest egg", "Bali", "The usual", "Us two"];
    private static readonly string[] Paid = ["Cleaner", "Piano lessons", "Mower man", "Window repair", "Dentist", "Swimming club", "Invoice 8812", "Birthday cake", "Holiday house bond", "Babysitter"];
    private static readonly string[] Passed = ["Lifeline", "Dentist", "Swimming club", "Piano lessons", "Tennis", "Orthodontist"];

    /// <summary>What a row really is. The two sides of money that went straight through have the same number, and nothing else has one.</summary>
    private sealed record Real(ThroughRow Row, string Kind, int Through = 0);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)] // Everyone also puts by the very amount that came in, on the same day.
    [InlineData(false, true)] // In words that no list has.
    [InlineData(true, true)]
    public void Nothing_that_was_spent_earned_or_saved_is_zeroed_out(bool putBy, bool ownWords)
    {
        var (wrong, left, right, there) = (new List<string>(), new List<string>(), 0, 0);
        var (ticked, unticked, tickedWrong) = (new HashSet<Guid>(), new HashSet<Guid>(), 0);
        for (var seed = 0; seed < Households; seed++)
        {
            var all = Household(new Random(51_000 + seed), putBy, ownWords);
            var real = all.ToDictionary(r => r.Row.Id);
            there += all.Count(r => r.Through > 0) / 2;
            var (here, made) = (new List<ThroughRow>(), new List<ThroughPair>());
            for (var week = 0; week < Weeks; week++)
            {
                var fresh = all.Where(r => r.Row.Date >= Start.AddDays(7 * week) && r.Row.Date < Start.AddDays(7 * (week + 1))).Select(r => r.Row).ToList();
                if (fresh.Count == 0) continue;
                here.AddRange(fresh);
                // As Prospera does after an import.
                foreach (var back in StraightThroughMatcher.CameAgain(here, made)) made.Remove(back);
                var held = made.SelectMany(p => new[] { p.OutId, p.InId }).ToHashSet();
                var isFresh = fresh.Select(r => r.Id).ToHashSet();
                var asked = StraightThroughMatcher.Find([.. here.Select(r => held.Contains(r.Id) ? r with { Hold = ThroughHold.Taken } : r)], new(here.Where(r => r.AmountCents > 0).Select(r => r.Description)), 3, Until(here))
                    .Where(p => isFresh.Contains(p.OutId) || isFresh.Contains(p.InId)).ToList();
                var found = asked.Where(p => p.IsCertain).ToList();
                // Those that a person sees after this import.
                ticked.UnionWith(asked.Where(p => !p.IsCertain && p.IsLikely && IsRight(p)).Select(p => p.OutId));
                unticked.UnionWith(asked.Where(p => !p.IsCertain && !p.IsLikely && IsRight(p)).Select(p => p.OutId));
                tickedWrong += asked.Count(p => !p.IsCertain && p.IsLikely && !IsRight(p));
                made.AddRange(found);
                wrong.AddRange(found.Where(p => !IsRight(p)).Select(Told));
            }

            right += made.Count(IsRight);
            left.AddRange(made.Where(p => !IsRight(p)).Select(Told));

            bool IsRight(ThroughPair p) => real[p.OutId].Through > 0 && real[p.OutId].Through == real[p.InId].Through;
            string Told(ThroughPair p) => $"{real[p.InId].Kind} + {real[p.OutId].Kind}: {real[p.InId].Row.AmountCents} \"{real[p.InId].Row.Description}\" and \"{real[p.OutId].Row.Description}\", {p.Reason}";
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{Households} households, {Weeks} weeks each: {wrong.Count} wrong by itself, {left.Count} of them still there at the end; {right} of {there} right by itself, {ticked.Count} asked and ticked, {unticked.Count} asked and unticked. {tickedWrong} others asked and ticked.");
        foreach (var kind in wrong.CountBy(w => w[..w.IndexOf(':', StringComparison.Ordinal)])) TestContext.Current.TestOutputHelper?.WriteLine($"  {kind.Value} {kind.Key}");
        // Not nothing where both sides call a contribution the same in words that no list has: its first looks just like money that went straight through. That is why it starts switched off.
        if (ownWords) wrong.RemoveAll(w => w.StartsWith("contribution + put by", StringComparison.Ordinal));
        Assert.True(wrong.Count == 0 && left.Count == 0, $"{wrong.Count} wrong, {left.Count} left at the end, such as: {string.Join("; ", wrong.Take(9))}");
        // Finding nothing would be right too, and of no use.
        Assert.True(right * 10 > there * 3, $"Only {right} of {there} were found.");
    }

    /// <summary>As it starts, with nothing done by itself and nobody answering: whoever looks after any import finds nothing ticked that didn't go straight through. In words that no list has, a new contribution put by the same day can be, where it comes every four months: no more than were counted.</summary>
    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 5)]
    [InlineData(true, true, 18)]
    public void Nothing_that_was_spent_earned_or_saved_starts_ticked(bool putBy, bool ownWords, int most)
    {
        var (wrong, ticks, there, asked, unticked) = (new Dictionary<(Guid, Guid), string>(), new HashSet<(Guid, Guid)>(), 0, 0, 0);
        for (var seed = 0; seed < Households; seed++)
        {
            var all = Household(new Random(51_000 + seed), putBy, ownWords);
            var real = all.ToDictionary(r => r.Row.Id);
            there += all.Count(r => r.Through > 0) / 2;
            IReadOnlyList<ThroughPair> pairs = [];
            for (var week = 1; week <= Weeks; week++)
            {
                var here = all.Where(r => r.Row.Date < Start.AddDays(7 * week)).Select(r => r.Row).ToList();
                pairs = StraightThroughMatcher.Find(here, new(here.Where(r => r.AmountCents > 0).Select(r => r.Description)), 3, Until(here));
                foreach (var pair in pairs.Where(p => p.IsLikely))
                {
                    ticks.Add((pair.OutId, pair.InId));
                    if (!IsRight(pair)) wrong.TryAdd((pair.OutId, pair.InId), $"{real[pair.InId].Kind} + {real[pair.OutId].Kind}{(pair.IsCertain ? ", same words" : "")}: week {week}, {real[pair.InId].Row.AmountCents} \"{real[pair.InId].Row.Description}\" and \"{real[pair.OutId].Row.Description}\"");
                }
            }

            asked += pairs.Count(IsRight);
            unticked += pairs.Count(p => IsRight(p) && !p.IsLikely);

            bool IsRight(ThroughPair p) => real[p.OutId].Through > 0 && real[p.OutId].Through == real[p.InId].Through;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{Households} households, put by {putBy}, own words {ownWords}: {wrong.Count} of {ticks.Count} ticks wrong in any week. At the end {asked} of {there} real ones are asked about, {unticked} of them unticked ({100.0 * unticked / asked:0} in 100).");
        foreach (var kind in wrong.Values.CountBy(w => w[..w.IndexOf(':', StringComparison.Ordinal)])) TestContext.Current.TestOutputHelper?.WriteLine($"  {kind.Value} {kind.Key}");
        Assert.All(wrong.Values, w => Assert.StartsWith("contribution + put by", w, StringComparison.Ordinal));
        Assert.True(wrong.Count <= most, $"{wrong.Count} wrong, such as: {string.Join("; ", wrong.Values.Take(9))}");
        Assert.True(unticked * 100 <= asked * 41, $"{unticked} of {asked} are left to tick.");
    }

    /// <summary>The last day of the records.</summary>
    private static Dictionary<Guid, DateOnly> Until(IReadOnlyList<ThroughRow> rows) => rows.GroupBy(r => r.AccountId).ToDictionary(g => g.Key, g => g.Max(r => r.Date));

    private static List<Real> Household(Random random, bool putBy, bool ownWords)
    {
        var (rows, account, through) = (new List<Real>(), Guid.NewGuid(), 0);
        // Contributions: every week, fortnight, month or four months, from some week on. In half of the homes some of each is put by a day or two later.
        foreach (var every in new[] { 7, 14, 30, 30, 122 }.Where(_ => random.Next(2) == 0))
        {
            var (cents, text, saved, first, late) = (Amount(), Pick(ownWords ? Kitties : Asked), random.Next(2) == 0, random.Next(0, 200), random.Next(0, 3));
            for (var day = first; day < 7 * Weeks; day += every)
            {
                Add(day, cents, Sender + text, "contribution");
                if (putBy || saved) Add(day + (putBy ? 0 : late), -cents, $"ONLINE D{random.Next(1000, 9999)} {(ownWords ? Pick(Kitties) : random.Next(2) == 0 ? "Savings" : text)}", "put by");
            }
        }

        // Pay, and rent that can be as much.
        var (pay, payday) = (Amount() * 10, random.Next(0, 14));
        for (var day = payday; day < 7 * Weeks; day += 14) Add(day, pay, "EXAMPLE WORKS PTY LTD SALARY", "pay");
        for (var day = payday + 1; day < 7 * Weeks; day += 30) Add(day, random.Next(4) == 0 ? -pay : -1_730_00, $"ONLINE D{random.Next(1000, 9999)} Rent", "rent");
        for (var i = 0; i < 14; i++) Add(random.Next(7 * Weeks), Amount(), Sender + Pick(Asked), "money once");
        for (var i = 0; i < 45; i++) Add(random.Next(7 * Weeks), -Amount(), $"ONLINE D{random.Next(1000, 9999)} {Pick(Paid)}", "paid by transfer");
        for (var i = 0; i < 80; i++) Add(random.Next(7 * Weeks), -(random.Next(2) == 0 ? Amount() : random.Next(3_00, 180_00)), $"VISA PURCHASE ANY SHOP {i}", "purchase");
        // What really went straight through: an amount of its own nearly always, the same words more often than not.
        for (var i = 0; i < 12; i++)
        {
            var (day, cents, text) = (random.Next(7 * Weeks), random.Next(4) == 0 ? Amount() : random.Next(8_00, 190_00), Pick(Passed));
            through++;
            Add(day, cents, Sender + text, "through", through);
            Add(day + (random.Next(8) == 0 ? 1 : 0), -cents, $"ONLINE D{random.Next(1000, 9999)} {(random.Next(3) > 0 ? text : Pick(Paid))}", "through", through);
        }

        return [.. rows.OrderBy(r => r.Row.Date)];

        long Amount() => random.Next(2) == 0 ? Pick(Round) : Pick(Odd);
        T Pick<T>(T[] of) => of[random.Next(of.Length)];
        void Add(int day, long cents, string text, string kind, int number = 0) => rows.Add(new(new(Guid.NewGuid(), account, Start.AddDays(day), cents, text), kind, number));
    }
}
