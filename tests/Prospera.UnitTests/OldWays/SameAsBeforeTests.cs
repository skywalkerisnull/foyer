using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests.OldWays;

/// <summary>What replaced the ways that compared everything with everything says the same, row for row, of thousands of invented files and accounts with much in them that is alike.</summary>
public sealed class SameAsBeforeTests
{
    private const int Cases = 4000;
    private static readonly DateOnly Start = new(2026, 2, 1);
    private static readonly string[] Shops = ["Coffee", "COFFEE", " coffee ", "Corner shop", "PENDING Coffee", "Bus"];

    /// <summary>In no order, so that an order of ids that is relied on shows.</summary>
    private static Guid Id(Random random)
    {
        var bytes = new byte[16];
        random.NextBytes(bytes);
        return new(bytes);
    }

    private static T One<T>(Random random, IReadOnlyList<T> of) => of[random.Next(of.Count)];

    private static string? BankId(Random random, int some) => random.Next(100) < some ? $"id{random.Next(30)}" : null;

    [Fact]
    public void Files_are_planned_the_same()
    {
        var states = new Dictionary<(RowState, bool, bool, bool), int>();
        var moved = 0;
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            // From all on one day and of one amount to a month of a few; from no ids to nearly all with one.
            var (days, amounts, ids, words) = (random.Next(1, 25), One(random, new long[][] { [-450], [-450, 0], [-450, 450, 0], [-450, -900, 1200, 0, -5] }), One(random, [0, 0, 30, 90]), random.Next(1, Shops.Length + 1));
            var rows = Enumerable.Range(1, random.Next(1, 45)).Select(line => new ParsedRow(line, Start.AddDays(random.Next(days)), One(random, amounts), Shops[random.Next(words)], BankId(random, ids))).ToList();
            // A file can have a row twice, to the letter.
            foreach (var twice in rows.Where(_ => random.Next(8) == 0).ToList()) rows.Add(twice with { Line = rows.Count + 1 });
            var here = Enumerable.Range(0, random.Next(45)).Select(_ => new ExistingRow(
                Id(random), Start.AddDays(random.Next(-6, days + 6)), One(random, amounts), MatchText.From(Shops[random.Next(words)]), BankId(random, ids), random.Next(1, 4))).ToList();
            // Some of the file is here already, moved by a few days or not.
            here.AddRange(rows.Where(_ => random.Next(3) == 0).ToList().Select(r => new ExistingRow(Id(random), r.Date.AddDays(random.Next(3) == 0 ? random.Next(-4, 5) : 0), r.AmountCents, MatchText.From(r.Description), random.Next(2) == 0 ? r.BankId : null, 1)));
            if (random.Next(2) == 0)
            {
                here.AddRange(here.Where(_ => random.Next(3) == 0).ToList().Select(e =>
                {
                    var like = One(random, rows);
                    return new ExistingRow(e.Id, like.Date, like.AmountCents, MatchText.From(like.Description), random.Next(2) == 0 ? like.BankId : null, 0, true);
                }));
            }

            var insisted = random.Next(3) == 0 ? rows.Where(_ => random.Next(4) == 0).Select(r => r.Line).ToHashSet() : null;
            var (similar, byCount) = (random.Next(3, 15), random.Next(4) != 0);

            var before = OldPlanner.Plan(rows, here, similar, insisted, byCount);
            var now = ImportPlanner.Plan(rows, here, similar, insisted, byCount);
            Assert.True(before.SequenceEqual(now), $"Seed {seed}: {string.Join('\n', before.Zip(now).Where(p => p.First != p.Second))}");
            foreach (var p in now)
            {
                var kind = (p.State, p.RepeatsInFile, p.Answered, p.SameBankId);
                states[kind] = states.GetValueOrDefault(kind) + 1;
            }

            if (byCount && !now.SequenceEqual(ImportPlanner.Plan(rows, here, similar, insisted))) moved++;

            var balance = random.Next(-20, 20) * 450L;
            var file = new ParsedFile(rows, [], balance + rows.Sum(r => r.AmountCents), balance) { Settles = random.Next(4) != 0 };
            var (was, @is) = (OldPlanner.Separate(file, before, here, (Start.AddDays(-30), 0), balance), ImportPlanner.Separate(file, now, here, (Start.AddDays(-30), 0), balance));
            Assert.True(was.SequenceEqual(@is), $"Seed {seed} is separated otherwise.");
        }

        // Otherwise it would show nothing.
        Assert.Equal(6, states.Count(s => s.Value > 200));
        Assert.True(moved > 200, $"{moved}");
    }

    [Fact]
    public void Rows_that_the_balance_says_are_separate_are_the_same()
    {
        var (separated, cancelled) = (0, 0);
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            // The file begins on the last day here, with some of what that day has.
            var amounts = One(random, new long[][] { [-450], [-450, -451], [-450, 1300, -7], [500, 200, -100], [-450, 450] });
            var here = Enumerable.Range(0, random.Next(1, 9)).Select(i => new ExistingRow(Id(random), Start, One(random, amounts), MatchText.From(One(random, Shops)), null, 1 + i)).ToList();
            var rows = here.Where(_ => random.Next(2) == 0).Select(e => (Start, e.AmountCents, e.MatchText))
                .Concat(Enumerable.Range(0, random.Next(6)).Select(_ => (Start.AddDays(random.Next(4)), One(random, amounts), One(random, Shops)))).Select((r, i) => new ParsedRow(i + 1, r.Item1, r.Item2, r.Item3, null)).ToList();
            if (rows.Count == 0) continue;
            var file = new ParsedFile(rows, [], 100_00 + rows.Sum(r => r.AmountCents), 100_00) { Settles = true };
            var plan = ImportPlanner.Plan(rows, here, 3);

            var before = OldPlanner.Separate(file, plan, here, (Start.AddDays(-9), 0), 100_00);
            Assert.Equal(before, ImportPlanner.Separate(file, plan, here, (Start.AddDays(-9), 0), 100_00));
            if (!before.SequenceEqual(plan)) separated++;
            else if (plan.Any(p => p.State == RowState.AlreadyImported)) cancelled++;
        }

        Assert.True(separated > 300 && cancelled > 300, $"{separated}, {cancelled}");
    }

    [Fact]
    public void So_many_sums_that_it_cant_be_told_is_said_of_the_same_days()
    {
        var (separated, untold) = (0, 0);
        for (var seed = 0; seed < 40; seed++)
        {
            var random = new Random(seed);
            // Each amount doubles the sums, up to about the 100,000 that are looked at. The same amount again goes over that part of the way.
            var amounts = Enumerable.Range(0, random.Next(14, 18)).Select(i => 10_00L << i).ToList();
            for (var again = random.Next(4); again > 0; again--) amounts.Add(One(random, amounts));
            if (random.Next(4) == 0) amounts.Add(-random.Next(1, 10_00));
            var here = amounts.Select((cents, i) => new ExistingRow(Id(random), Start, cents, $"SHOP {i}", null, 1)).ToList();
            ParsedRow[] rows = [new(1, Start, here[0].AmountCents, here[0].MatchText, null), new(2, Start.AddDays(1), 7_77, "New", null)];
            var file = new ParsedFile(rows, [], 100_00 + rows.Sum(r => r.AmountCents), 100_00) { Settles = true };
            var plan = ImportPlanner.Plan(rows, here, 3);

            var before = OldPlanner.Separate(file, plan, here, (Start.AddDays(-9), 0), 100_00);
            Assert.Equal(before, ImportPlanner.Separate(file, plan, here, (Start.AddDays(-9), 0), 100_00));
            if (before.SequenceEqual(plan)) untold++;
            else separated++;
        }

        Assert.True(separated > 5 && untold > 5, $"{separated}, {untold}");
    }

    [Fact]
    public void An_imports_repeats_are_the_same()
    {
        var found = 0;
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            var (account, imports) = (Id(random), Enumerable.Range(0, random.Next(1, 4)).Select(_ => (Guid?)Id(random)).Append(null).ToList());
            var (days, amounts, ids) = (random.Next(1, 20), random.Next(1, 4), One(random, [0, 30, 90]));
            var rows = Enumerable.Range(0, random.Next(1, 60)).Select(_ => new HeldRow(
                Id(random), account, One(random, imports), Start.AddDays(random.Next(days)), 100 * random.Next(amounts), false, false, false, false, random.Next(100) < ids)).ToList();
            var byAmount = rows.GroupBy(r => r.AmountCents).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Date).ThenBy(r => r.Id).ToList());
            var similar = random.Next(8);
            foreach (var import in rows.Where(r => r.ImportId is not null).GroupBy(r => r.ImportId!.Value))
            {
                var before = OldLookalikes.Find(import, byAmount, import.Key, similar);
                Assert.Equal(before, Lookalikes.Find(import, byAmount, import.Key, similar, new()));
                found += before.Count;
            }
        }

        Assert.True(found > Cases, $"{found}");
    }

    [Fact]
    public void Descriptions_say_the_same()
    {
        string[] parts = ["X", "x", "XX", "*", "**", ".", "..", "...", "#", "-", " ", "1", "12", "3333", "482913", "TO", "XAVIER", "25 DEC", "25/12/2026", "\u0001", "xXx", "8:15"];
        var (account, references) = (Guid.NewGuid(), 0);
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            var texts = Enumerable.Range(0, random.Next(1, 25)).Select(_ => string.Concat(Enumerable.Range(0, random.Next(1, 10)).Select(_ => One(random, parts)))).ToList();
            // Alike but for the number, some of which come again.
            texts.AddRange(Enumerable.Range(0, random.Next(20)).Select(_ => $"TRANSFER {random.Next(1, 300)} TO XX{random.Next(3)}"));
            var each = texts.CountBy(t => t).Select(t => (account, random.Next(2) == 0, t.Key, t.Value)).ToList();
            var (before, now) = (new OldTransferWords(each), new TransferWords(each));
            foreach (var (_, moneyIn, text, _) in each)
            {
                var said = before.Of(account, moneyIn, text);
                Assert.Equal(said, now.Of(account, moneyIn, text));
                if (said.Contains(TransferWords.Reference) && !text.Contains(TransferWords.Reference)) references++;
            }
        }

        Assert.True(references > 200, $"{references}");
    }

    [Fact]
    public void What_hides_the_start_of_a_number_is_the_same_whichever_marks_it_is()
    {
        string[] gaps = [" ", "  ", " 25/12/2026 ", " 24 DEC ", " 8:15 ", "\t", "\u00a0"];
        string[] marks = ["", "", "XX", "x", "*", "**", "..", ".", "...", "#", "XX-", "* ", "X*", "*X", ".. - ", "Xx.", "\u0660"];
        var references = SameWords(Cases * 2, random => Enumerable.Range(0, random.Next(4, 26))
            .Select(_ => $"TRANSFER{One(random, gaps)}{One(random, marks)}{random.Next(1, 40)}{One(random, gaps)}{(random.Next(4) == 0 ? One(random, marks) + random.Next(3) : "")}")).References;

        Assert.True(references > 1000, $"{references}");
    }

    [Fact]
    public void A_number_that_comes_again_on_another_day_is_no_reference_as_before()
    {
        var (references, kept) = SameWords(Cases * 2, random =>
        {
            var most = random.Next(10, 200);
            // Two that differ only by their dates are two descriptions, and say one number.
            return Enumerable.Range(0, random.Next(4, 40)).Select(_ => $"TRANSFER {random.Next(1, most)}{One(random, ["", " 25/12", " 26/12", " 8:15"])}");
        });

        Assert.True(references > 1000 && kept > 1000, $"{references}, {kept}");
    }

    /// <summary>Holds what is made of some descriptions against what was, and counts those with a reference taken out and the others.</summary>
    private static (int References, int Kept) SameWords(int cases, Func<Random, IEnumerable<string>> descriptions)
    {
        var (account, references, kept) = (Guid.NewGuid(), 0, 0);
        for (var seed = 0; seed < cases; seed++)
        {
            var each = descriptions(new(seed)).CountBy(t => t).Select(t => (account, true, t.Key, t.Value)).ToList();
            var (before, now) = (new OldTransferWords(each), new TransferWords(each));
            foreach (var (_, _, text, _) in each)
            {
                var said = before.Of(account, true, text);
                Assert.Equal(said, now.Of(account, true, text));
                if (said.Contains($" {TransferWords.Reference}", StringComparison.Ordinal)) references++;
                else kept++;
            }
        }

        return (references, kept);
    }

    [Fact]
    public void The_same_transfers_are_clear()
    {
        var (clear, unclear) = (0, 0);
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            var accounts = Enumerable.Range(0, random.Next(2, 5)).Select(_ => Id(random)).ToList();
            var (days, amounts, marked) = (random.Next(1, 40), random.Next(1, 6), One(random, [0, 10, 40]));
            var rows = Enumerable.Range(0, random.Next(2, 40)).Select(_ => new Candidate(Id(random), One(random, accounts), Start.AddDays(random.Next(days)), 100 * random.Next(-amounts, amounts + 1), Is(), Is(), Is(), Is())).ToList();
            var apart = random.Next(8);

            var before = TransferMatcher.Suggest(rows, apart);
            var now = TransferMatcher.Sides(rows, apart, new());
            Assert.Equal(before.Where(s => s.Unambiguous), now.Clear);
            Assert.Equal(before.SelectMany(s => new[] { s.OutId, s.InId }).ToHashSet().Order(), now.All.Order());
            clear += now.Clear.Count;
            unclear += before.Count - now.Clear.Count;

            // As it is asked for what may have gone straight through.
            var sorted = rows.Where(c => c.Sorted).Select(c => c.Id).ToHashSet();
            Assert.Equal(before.Where(s => !s.Undone && !sorted.Contains(s.OutId) && !sorted.Contains(s.InId)).SelectMany(s => new[] { s.OutId, s.InId }).Distinct().Order(),
                TransferMatcher.Sides([.. rows.Where(c => c is { Undone: false, Sorted: false })], apart, new()).All.Order());

            bool Is() => random.Next(100) < marked;
        }

        Assert.True(clear > 1000 && unclear > 1000, $"{clear}, {unclear}");
    }

    [Fact]
    public void The_same_transfers_are_linked_by_what_was_learnt()
    {
        string[] words = ["TO SAVER", "TO JOINT", "TRANSFER #", "TRANSFER", "DEPOSIT", "FROM PAY", ""];
        var (made, open) = (0, 0);
        for (var seed = 0; seed < Cases * 3; seed++)
        {
            var random = new Random(seed);
            var accounts = Enumerable.Range(0, random.Next(2, 5)).Select(_ => Id(random)).ToList();
            var (routes, tidy) = (new TransferRoutes(), random.Next(4) != 0);
            for (var i = random.Next(1, 7); i > 0; i--)
            {
                var (from, to) = (One(random, accounts), One(random, accounts));
                if (from == to) continue;
                var said = One(random, words);
                // Mostly as in a real home: what is written says where it goes, and always the same.
                if (tidy) (from, said) = (accounts.Find(a => a != to), words[accounts.IndexOf(to)]);
                switch (random.Next(8))
                {
                    case 0: routes.Linked(from, random.Next(2) == 0, said, to); break;
                    case 1: routes.Against(from, random.Next(2) == 0, said, 1); break;
                    default: routes.Confirmed(from, random.Next(3) == 0, said, to, random.Next(1, 5), Start); break;
                }
            }

            var (days, amounts, strange, marked) = (random.Next(1, 14), random.Next(1, 3), One(random, [0, 20, 60]), One(random, [0, 5, 20]));
            var rows = Enumerable.Range(0, random.Next(2, 36)).Select(_ => new TransferSide(Id(random), One(random, accounts), Start.AddDays(random.Next(days)), (random.Next(2) == 0 ? -100 : 100) * random.Next(amounts + 1),
                random.Next(100) < strange ? $"SHOP {random.Next(4)}{(random.Next(3) == 0 ? " #" : "")}" : One(random, words), random.Next(100) < marked, random.Next(100) < marked ? One(random, accounts) : null)).ToList();
            // And some that are transfers, both sides of them.
            for (var i = random.Next(12); tidy && i > 0; i--)
            {
                var (to, on, cents) = (One(random, accounts), Start.AddDays(random.Next(days)), 100 * random.Next(1, amounts + 3));
                rows.Add(new(Id(random), accounts.Find(a => a != to), on, -cents, words[accounts.IndexOf(to)]));
                rows.Add(new(Id(random), to, on.AddDays(random.Next(3)), cents, random.Next(100) < strange ? $"SHOP {random.Next(4)}" : "DEPOSIT"));
            }

            var apart = random.Next(5);

            var before = OldRouteMatcher.Pair(rows, routes, apart);
            var now = RouteMatcher.Pair(rows, routes, apart);
            Assert.True(before.Pairs.SequenceEqual(now.Pairs), $"Seed {seed}: {before.Pairs.Count} and {now.Pairs.Count}");
            Assert.Equal(before.Open.Order(), now.Open.Order());
            (made, open) = (made + now.Pairs.Count, open + now.Open.Count);
        }

        Assert.True(made > 5000 && open > 5000, $"{made}, {open}");
    }

    [Fact]
    public void The_same_transfers_are_linked_where_several_wordings_lead_to_one_account()
    {
        var (made, several) = (0, 0);
        for (var seed = 0; seed < Cases * 5; seed++)
        {
            var random = new Random(seed);
            var accounts = Enumerable.Range(0, random.Next(2, 5)).Select(_ => Id(random)).ToList();
            var routes = new TransferRoutes();
            foreach (var (from, to) in accounts.SelectMany(from => accounts.Where(to => to != from).Select(to => (from, to))))
            {
                if (random.Next(3) == 0) continue;
                var (a, b) = (accounts.IndexOf(from), accounts.IndexOf(to));
                for (var way = random.Next(3); way >= 0; way--) routes.Confirmed(from, false, $"TO {b} W{way}", to, random.Next(1, 4), Start);
                if (random.Next(3) == 0) routes.Confirmed(to, true, $"FROM {a}", from, 1, Start);
                // Words that are only known from Prospera's own links.
                if (random.Next(2) == 0) routes.Linked(to, true, One(random, ["DEPOSIT", $"FROM {a}", "IN #", ""]), from);
                if (random.Next(8) == 0) routes.Against(from, false, $"TO {b} W0", random.Next(1, 5));
            }

            var (days, marked, rows) = (random.Next(1, 9), One(random, [0, 0, 0, 10]), new List<TransferSide>());
            for (var i = random.Next(1, 14); i > 0; i--)
            {
                var (from, to) = (One(random, accounts), One(random, accounts));
                if (from == to) continue;
                var (on, cents) = (Start.AddDays(random.Next(days)), 100 * random.Next(1, 3));
                // One side of some isn't here.
                if (random.Next(6) != 0) Add(from, on, -cents, random.Next(8) == 0 ? $"SHOP {random.Next(3)}" : $"TO {accounts.IndexOf(to)} W{random.Next(3)}");
                if (random.Next(6) != 0) Add(to, on.AddDays(random.Next(-1, 4)), cents, One(random, ["DEPOSIT", "DEPOSIT", $"FROM {accounts.IndexOf(from)}", "IN #", "", $"SHOP {random.Next(3)}"]));
            }

            var apart = random.Next(6);
            var before = OldRouteMatcher.Pair(rows, routes, apart);
            var now = RouteMatcher.Pair(rows, routes, apart);
            Assert.True(before.Pairs.SequenceEqual(now.Pairs), $"Seed {seed}: {before.Pairs.Count} and {now.Pairs.Count}");
            Assert.Equal(before.Open.Order(), now.Open.Order());
            made += now.Pairs.Count;
            var byId = rows.ToDictionary(r => r.Id);
            several += now.Pairs.Count(p => (byId[p.OutId], byId[p.InId]) is var (paid, got) && rows.Exists(r => r.AccountId == paid.AccountId && r.AmountCents == paid.AmountCents
                && Math.Abs(r.Date.DayNumber - got.Date.DayNumber) <= apart && r.Words != paid.Words && paid.Words.StartsWith("TO ", StringComparison.Ordinal) && r.Words.StartsWith(paid.Words[..^1], StringComparison.Ordinal)));

            void Add(Guid account, DateOnly on, long cents, string words) =>
                rows.Add(new(Id(random), account, on, cents, words, random.Next(100) < marked, random.Next(100) < marked ? One(random, accounts) : null));
        }

        // Of those, where another that says it in other words fitted as well.
        Assert.True(made > 2000 && several > 200, $"{made}, {several}");
    }

    [Fact]
    public void The_same_went_straight_through()
    {
        string[] came = ["ALEXANDRA M EXAMPLELifeline", "ALEXANDRA M EXAMPLEKitty", "SAM EXAMPLE", "Salary", "Refund shop", "Osko payment Lifeline"];
        string[] went = ["ONLINE D1234 Lifeline", "ONLINE D1235 Swimming", "VISA shop", "Shop", "Transfer Lifeline"];
        var (certain, asked) = (0, 0);
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            var accounts = Enumerable.Range(0, random.Next(1, 3)).Select(_ => Id(random)).ToList();
            var (days, amounts) = (random.Next(1, 60), random.Next(1, 7));
            var rows = Enumerable.Range(0, random.Next(2, 24)).Select(_ =>
            {
                var cents = random.Next(-amounts, amounts + 1) * 1234L;
                return new ThroughRow(Id(random), One(random, accounts), Start.AddDays(random.Next(days)), cents, One(random, cents > 0 ? came : went), One(random, [ThroughHold.None, ThroughHold.None, ThroughHold.None, ThroughHold.Undone, ThroughHold.Taken]), random.Next(9) == 0);
            }).ToList();
            // And some that came and went, of sums that nothing else has.
            for (var i = random.Next(4); i > 0; i--)
            {
                var (account, on, cents) = (One(random, accounts), Start.AddDays(random.Next(days)), 100_01L + i);
                rows.Add(new(Id(random), account, on, cents, One(random, came)));
                rows.Add(new(Id(random), account, on.AddDays(random.Next(-1, 3)), -cents, One(random, went)));
            }

            var (words, newest, apart) = (new StraightThroughWords(rows.Where(r => r.AmountCents > 0).Select(r => r.Description)), accounts.ToDictionary(a => a, _ => Start.AddDays(70)), random.Next(9));

            var before = OldThrough.Find(rows, words, apart, newest);
            Assert.Equal(before, StraightThroughMatcher.Find(rows, words, apart, newest));
            Assert.Equal(before.Where(p => p.IsCertain), StraightThroughMatcher.Find(rows, words, apart, newest, onlyCertain: true));
            certain += before.Count(p => p.IsCertain);
            asked += before.Count(p => !p.IsCertain);
        }

        Assert.True(certain > 100 && asked > 1000, $"{certain}, {asked}");
    }

    [Fact]
    public void Suggestions_that_share_transactions_are_in_the_same_groups()
    {
        for (var seed = 0; seed < Cases; seed++)
        {
            var random = new Random(seed);
            var (outs, ins) = (Enumerable.Range(0, random.Next(1, 12)).Select(_ => Id(random)).ToList(), Enumerable.Range(0, random.Next(1, 12)).Select(_ => Id(random)).ToList());
            var suggestions = Enumerable.Range(0, random.Next(1, 20)).Select(_ => new Suggestion(One(random, outs), One(random, ins), false)).ToList();

            Assert.Equal(Old(suggestions).Select(g => (string.Join(',', g.Outs), string.Join(',', g.Ins))), TransferMatcher.Groups(suggestions).Select(g => (string.Join(',', g.Outs), string.Join(',', g.Ins))));
        }

        static List<SuggestionGroup> Old(IEnumerable<Suggestion> suggestions)
        {
            var groups = new Dictionary<Guid, (HashSet<Guid> Outs, HashSet<Guid> Ins)>();
            foreach (var (outId, inId, _, _, _) in suggestions)
            {
                var (a, b) = (groups.GetValueOrDefault(outId), groups.GetValueOrDefault(inId));
                var group = a.Outs is not null ? a : b.Outs is not null ? b : ([], []);
                if (a.Outs is not null && b.Outs is not null && a.Outs != b.Outs)
                {
                    group.Outs.UnionWith(b.Outs);
                    group.Ins.UnionWith(b.Ins);
                }

                group.Outs.Add(outId);
                group.Ins.Add(inId);
                foreach (var id in group.Outs.Concat(group.Ins)) groups[id] = group;
            }

            return [.. groups.Values.DistinctBy(g => g.Outs).Select(g => new SuggestionGroup(g.Outs, g.Ins))];
        }
    }
}
