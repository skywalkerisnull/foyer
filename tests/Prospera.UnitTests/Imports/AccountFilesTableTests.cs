using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

/// <summary>
/// Files of every kind after one another, in twos and threes, into every kind of account. Whatever the order, the account comes to what the bank
/// has, or somebody is asked, or told that a file waits. Every row is invented.
/// </summary>
public class AccountFilesTableTests
{
    /// <summary>Whole: its balances settle it. One: a single row, its balance as the bank means it or turned over, as a card that shows debt as positive has it.</summary>
    public enum Kind { Whole, One, OneTurned, NoBalance, Unreadable }

    /// <summary>One that isn't here; one that is and has nothing, opened before, amid or after the files; and one with an opening somebody gave.</summary>
    public enum Into { New, EmptyBefore, EmptyAmid, EmptyAfter, Used }

    private static bool IsEmpty(Into into) => into is Into.EmptyBefore or Into.EmptyAmid or Into.EmptyAfter;

    private sealed record Part(FileToPlan File, IReadOnlyList<ParsedRow> Rows, long After);

    private static readonly Kind[] Kinds = Enum.GetValues<Kind>();

    public static TheoryData<Into, long> Accounts
    {
        get
        {
            var data = new TheoryData<Into, long>();
            foreach (var into in Enum.GetValues<Into>())
            {
                data.Add(into, 1_000_00);
                data.Add(into, -1_000_00);
            }

            return data;
        }
    }

    private static IEnumerable<Kind[]> Orders() =>
        (from a in Kinds from b in Kinds select new[] { a, b }).Concat(from a in Kinds from b in Kinds from c in Kinds select new[] { a, b, c });

    /// <summary>A fortnight each, one after the other, with what the bank has after each.</summary>
    private static List<Part> Parts(Kind[] kinds, long opening)
    {
        var (parts, balance) = (new List<Part>(), opening);
        foreach (var (i, kind) in kinds.Index())
        {
            var day = new DateOnly(2026, 9, 1).AddDays(14 * i);
            ParsedRow[] all = [new(1, day, -11_00 - i, $"Fuel {i}", null), new(2, day.AddDays(3), 40_00 + i, $"Refund {i}", null), new(3, day.AddDays(6), -23_50 - i, $"Shop {i}", null)];
            ParsedRow[] rows = kind is Kind.One or Kind.OneTurned ? all[..1] : all;
            var (before, after) = (balance, balance + rows.Sum(r => r.AmountCents));
            var file = kind switch
            {
                Kind.Whole => new ParsedFile(rows, [], after, before),
                Kind.One => new ParsedFile(rows, [], after, before) { Settles = false },
                Kind.OneTurned => new ParsedFile(rows, [], -after, -after - rows[0].AmountCents) { Settles = false },
                Kind.NoBalance => new ParsedFile(rows, [], null, null),
                _ => null,
            };
            // What an account that is here has without any of them is what it opened with.
            parts.Add(new(new(Guid.NewGuid(), file, [], opening, CanOpen: file is not null, LatestCents: opening), rows, balance = after));
        }

        return parts;
    }

    private static (AccountFiles Plan, List<Part> Parts) Plan(Into into, Kind[] kinds, long opening)
    {
        var account = into switch { Into.New => null, Into.EmptyBefore => new AccountNow(new(2026, 8, 1), 0, true), Into.EmptyAmid => new AccountNow(new(2026, 9, 17), 0, true), Into.EmptyAfter => new AccountNow(new(2026, 12, 1), 0, true), _ => new AccountNow(new(2026, 8, 1), opening, false) };
        var parts = Parts(kinds, opening);
        if (IsEmpty(into)) parts = [.. parts.Select(p => p with { File = p.File with { BalanceCents = null, LatestCents = 0 } })];
        var plan = new AccountFiles(account, ProsperaSettings.DuplicateDays.Usually());
        foreach (var id in AccountFiles.Order(account, parts.Select(p => (p.File.Id, p.File.File?.Rows.Min(r => (DateOnly?)r.Date), p.File.File?.Rows.Max(r => (DateOnly?)r.Date))))) plan.Add(parts.Single(p => p.File.Id == id).File);
        plan.Finish();
        return (plan, parts);
    }

    /// <summary>What is wrong with a plan; null when it comes out right, asks, or says what waits.</summary>
    private static string? WrongWith(Into into, AccountFiles plan, List<Part> parts, long opening)
    {
        var (kept, held) = (parts.Where(p => plan.Files.Single(f => f.Id == p.File.Id).Hold == ImportHold.Unspecified).ToList(), plan.Files.Where(f => f.Hold != ImportHold.Unspecified).ToList());
        if (!kept.SelectMany(p => p.Rows).SequenceEqual(plan.Rows.OrderBy(r => r.Date))) return "its rows aren't those of the files that go in";
        if (kept.Count == 0) return plan.Opening is null ? null : "it moves the opening with nothing";
        var carries = plan.Files.Where(f => f.NewOpening is not null).ToList();
        if (carries.Exists(f => parts.Single(p => p.File.Id == f.Id).File.File is var own && (own!.Rows[0].Date, own.ImpliedOpeningCents) != (f.NewOpening!.Value.Date, f.NewOpening.Value.Cents))) return "a file carries an opening it doesn't suggest";
        if (into == Into.New && !plan.OpeningKnown) return null;
        if (IsEmpty(into) && plan.BalanceUnsaid) return plan.Opening is null && carries.Count == 0 ? null : "it says the balance isn't settled, and settles it";
        if (IsEmpty(into) && carries.Count != 1) return "no file carries the opening";
        var has = (plan.Opening?.Cents ?? opening) + plan.Rows.Sum(r => r.AmountCents);
        // Used, and without one file: what is short is that file's, which says that it waits.
        return has == kept[^1].After || (into == Into.Used && held.Count > 0) ? null : $"it comes to {has} and the bank has {kept[^1].After}";
    }

    [Theory]
    [MemberData(nameof(Accounts))]
    public void Whatever_the_order_the_balance_is_right_or_someone_is_asked_or_told(Into into, long opening)
    {
        var wrong = Orders().Select(kinds => (kinds, Plan(into, kinds, opening))).Select(p => (p.kinds, Why: WrongWith(into, p.Item2.Plan, p.Item2.Parts, opening))).Where(p => p.Why is not null)
            .Select(p => $"{string.Join(", ", p.kinds)}: {p.Why}").ToList();

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {Orders().Count()}:\n{string.Join('\n', wrong)}");
    }

    [Theory]
    [MemberData(nameof(Accounts))]
    public void Files_that_join_up_all_go_in_by_themselves(Into into, long opening)
    {
        foreach (var kinds in Orders().Where(k => k[0] == Kind.Whole && k.All(kind => kind is Kind.Whole or Kind.One || (kind == Kind.OneTurned && into != Into.Used))))
        {
            var (plan, parts) = Plan(into, kinds, opening);

            Assert.All(plan.Files, f => Assert.Equal(ImportHold.Unspecified, f.Hold));
            Assert.Equal(parts[^1].After, (plan.Opening?.Cents ?? opening) + plan.Rows.Sum(r => r.AmountCents));
            Assert.True(plan.OpeningKnown);
            Assert.False(plan.BalanceUnsaid);
        }
    }
}
