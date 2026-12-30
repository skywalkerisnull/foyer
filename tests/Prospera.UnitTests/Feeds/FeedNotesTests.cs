using Prospera.Contracts.V1;
using Prospera.Server.Feeds;
using Prospera.Server.Feeds.Providers.BankSync;
using Prospera.Server.Feeds.Providers.Redbark;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;
using Prospera.Server.Loans;

namespace Prospera.UnitTests.Feeds;

/// <summary>The rows of no money that a bank puts on a loan to say its rate and offsets: the interest check and the loan's rates go by them.</summary>
public class FeedNotesTests
{
    private const string Rate = "PLEASE NOTE FROM 01 DEC 2026 YOUR DEBIT INTEREST RATE IS 5.25%", Offset = "ACCOUNT # 123456789 ADDED AS OFFSET ACCOUNT";
    private static readonly DateOnly Start = new(2026, 11, 1), Day = new(2026, 11, 5);
    private static readonly FeedAccountRef Loan = new("bank-1", "acct_example1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<FeedRead> BankSyncAsync(params string[] rows) => new BankSyncProvider(new InventedBankSync(_ => InventedBankSync.Page(string.Join(',', rows))), TimeProvider.System)
        .ReadAsync(new(new Dictionary<string, string> { ["api_key"] = "bsk_invented_0123456789" }, new CountedPace()), Loan, Start, Start.AddDays(20), Ct);

    private static Task<FeedRead> RedbarkAsync(params string[] rows) => new RedbarkProvider(new InventedRedbark(_ => InventedRedbark.Page(string.Join(',', rows))), TimeProvider.System)
        .ReadAsync(new(new Dictionary<string, string> { ["api_key"] = InventedRedbark.Key }, new CountedPace()), Loan, Start, Start.AddDays(20), Ct);

    /// <summary>Both notes, wherever the provider has the words, with two of a day told apart.</summary>
    public static TheoryData<string, string[]> Written => new()
    {
        { "banksync", [BankSync("n1", Rate, null), BankSync("n2", "Interest rate", Offset)] },
        { "banksync", [BankSync("n1", "Loan", Rate), BankSync("n1", Offset, null)] },
        { "redbark", [Redbark("n1", Rate), Redbark("n2", Offset)] },
        { "redbark", [Redbark("n1", "PLEASE NOTE", ",\"extended_description\":\"FROM 01 DEC 2026 YOUR DEBIT INTEREST RATE IS 5.25%\""), Redbark("n2", "LOAN", $",\"extended_description\":null,\"reference\":\"{Offset}\"")] },
        { "redbark", [Redbark("", Rate, direction: ""), Redbark("", Offset, direction: "")] },
    };

    private static string BankSync(string id, string words, string? original) => InventedBankSync.Row(id, "2026-11-05", "0", words, "\"pending\":false" + (original is null ? "" : $",\"originalDescription\":\"{original}\""));

    private static string Redbark(string id, string words, string more = "", string direction = "debit") => InventedRedbark.Row(id, "2026-11-05", 0, words, direction, more: more);

    [Theory]
    [MemberData(nameof(Written))]
    public async Task A_note_is_given_with_the_words_that_can_be_read(string provider, string[] rows)
    {
        var read = provider == "redbark" ? await RedbarkAsync(rows) : await BankSyncAsync(rows);

        Assert.Equal((2, 0, false), (read.Rows.Count, read.Unreadable, read.Rows.Any(r => r.IsDisputed)));
        Assert.Equal(2, read.Rows.Select(r => r.Id).Distinct().Count());
        var notes = read.Rows.Select(r => new NoteRow(r.Date, r.AmountCents, r.Description)).ToList();
        Assert.Equal(new RateNote(new(2026, 12, 1), 525, Day, false), Assert.Single(notes.Select(n => BankNotes.Rate(AccountKind.Mortgage, n)).OfType<RateNote>()));
        Assert.Equal(new OffsetNote(OffsetNoteKind.Named, Day, "6789"), Assert.Single(notes.Select(n => BankNotes.Offset(AccountKind.Mortgage, n)).OfType<OffsetNote>()));
    }

    [Fact]
    public async Task One_that_cant_be_read_keeps_all_its_words_and_a_payment_only_the_usual()
    {
        var read = await RedbarkAsync(Redbark("n1", "LOAN REVIEW", ",\"extended_description\":\"Call us\""), InventedRedbark.Row("p1", "2026-11-05", -500, "SHOP", more: ",\"extended_description\":\"Call us\""));
        Assert.Equal(["LOAN REVIEW Call us", "SHOP"], read.Rows.Select(r => r.Description));
    }

    private static InventedLedger Going()
    {
        var ledger = new InventedLedger();
        ledger.Fetch(new([InventedLedger.Row("a", Start.AddDays(1), -5_00, "BAKER")], Start, Start.AddDays(10)), Start.AddDays(10), person: _ => ([], []));
        return ledger;
    }

    private static FeedRead Read(int to, params (string Id, int Day, string Words)[] notes) =>
        new([InventedLedger.Row("a", Start.AddDays(1), -5_00, "BAKER"), .. notes.Select(n => InventedLedger.Row(n.Id, Start.AddDays(n.Day), 0, n.Words))], Start, Start.AddDays(to));

    [Fact]
    public void Notes_go_in_by_themselves_and_two_of_a_day_are_two()
    {
        var ledger = Going();
        var first = ledger.Fetch(Read(11, ("n1", 10, Rate), ("n2", 10, Offset)), Start.AddDays(11));
        Assert.Equal((false, 2), (first.Waits, first.Saved.Count));
        // Others beside them, one from long before, and new ids for the same ones.
        var second = ledger.Fetch(Read(12, ("n3", 10, Rate), ("n4", 10, Offset), ("n5", 11, "PLEASE NOTE YOUR DEBIT INT RATE IS 5.25%"), ("n6", 1, "WELCOME")), Start.AddDays(12));
        Assert.Equal((false, 2), (second.Waits, second.Saved.Count));
    }

    [Fact]
    public void The_same_note_from_a_file_and_a_feed_is_one_whichever_comes_first()
    {
        var ledger = Going();
        ledger.File(new([new(1, Start.AddDays(8), 0, Rate, null)], [], null, null), _ => []);
        // The feed has it a day later, beside another.
        var fetched = ledger.Fetch(Read(11, ("n1", 9, Rate), ("n2", 9, Offset)), Start.AddDays(11));
        Assert.Equal((false, 1), (fetched.Waits, fetched.Saved.Count));

        var file = ledger.File(new([new(1, Start.AddDays(9), 0, Offset, null)], [], null, null), _ => []);
        Assert.Equal(RowState.AlreadyImported, Assert.Single(file.Rows).State);
        Assert.Equal(2, ledger.All.Count(k => k.Cents == 0));
    }

    [Fact]
    public void One_that_had_an_amount_is_still_something_that_changed()
    {
        var read = new FeedRead([InventedLedger.Row("a", Start.AddDays(1), 0, "BAKER")], Start, Start.AddDays(11));
        Assert.Equal([FeedDoubt.Changed], Going().Fetch(read, Start.AddDays(11)).Plan!.Doubts);
    }

    [Fact]
    public void Notes_say_nothing_of_which_way_round_a_bank_writes()
    {
        FeedLine[] lines = [.. Enumerable.Range(1, 4).Select(i => new FeedLine(i, $"example:{i}", Start.AddDays(i), 0, Rate))];
        Assert.Null(FeedSigns.Amounts(lines, lines.Select(l => new FeedExisting(Guid.NewGuid(), l.Date, 0, "RATE", 1, [])), isDebt: true));
    }
}

/// <summary>From one provider to the other, and new accounts for the same bank once an approval has ended.</summary>
public class FeedMoveTests
{
    private static readonly DateOnly Start = new(2026, 3, 2);

    /// <summary>The account is matched to one at another provider, or to a new one at the same: it carries on from how far it was whole.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void It_carries_on_without_a_payment_twice_or_a_gap(bool otherWords)
    {
        var payments = Enumerable.Range(0, 60).SelectMany(d => new[] { (Id: $"c{d}", Day: d, Cents: -4_50L, Words: "COFFEE"), (Id: $"s{d}", Day: d, Cents: -10_00L - d, Words: $"SHOP {d}") }).ToList();
        FeedRead Read(InventedLedger of, int today, string ids, bool isOther)
        {
            var from = of.From(Start.AddDays(today));
            return new([.. payments.Where(p => p.Day < today && Start.AddDays(p.Day) >= from).Select(p => InventedLedger.Row(ids + p.Id, Start.AddDays(p.Day), p.Cents, isOther ? "EFTPOS " + p.Words : p.Words))], from, Start.AddDays(today));
        }

        var ledger = new InventedLedger { Begins = Start };
        for (var day = 1; day <= 30; day++) ledger.Fetch(Read(ledger, day, "old", false), Start.AddDays(day), person: _ => ([], []));
        Assert.Equal((60, Start.AddDays(29)), (ledger.All.Count, ledger.CoveredTo));

        // Ten days without either. What a match does: shown first, and from before where it was whole.
        ledger.IsFirst = true;
        ledger.Begins = ledger.CoveredTo!.Value.AddDays(-FeedDays.LookBack);
        var first = ledger.Fetch(Read(ledger, 40, "new", otherWords), Start.AddDays(40), person: _ => ([], []));

        Assert.Equal((80, 20), (ledger.All.Count, first.Saved.Count));
        Assert.Equal(Start.AddDays(39), ledger.CoveredTo);
        Assert.All(payments.Where(p => p.Day < 40).GroupBy(p => (p.Day, p.Cents)), g => Assert.Equal(g.Count(), ledger.All.Count(k => k.Date == Start.AddDays(g.Key.Day) && k.Cents == g.Key.Cents)));
        for (var day = 41; day <= 50; day++) Assert.False(ledger.Fetch(Read(ledger, day, "new", otherWords), Start.AddDays(day)).Waits);
        Assert.Equal(100, ledger.All.Count);
    }
}
