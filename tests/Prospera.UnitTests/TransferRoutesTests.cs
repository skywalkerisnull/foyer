using System.Diagnostics;
using Prospera.Server.Transactions;

namespace Prospera.UnitTests;

public class TransferRoutesTests
{
    private static readonly Guid Pay = Guid.NewGuid(), Joint = Guid.NewGuid(), Savings = Guid.NewGuid(), Loan = Guid.NewGuid();
    private static readonly DateOnly Last = new(2026, 2, 3);

    private static TransferSide Row(Guid account, int day, long cents, string words, bool refused = false, Guid? waitsFor = null) =>
        new(Guid.CreateVersion7(), account, new DateOnly(2026, 3, day), cents, words, refused, waitsFor);

    /// <summary>What a person confirmed: money from one account, with its words, to another.</summary>
    private static TransferRoutes Learnt(params (Guid From, string Words, Guid To, int Times)[] confirmed)
    {
        var routes = new TransferRoutes();
        foreach (var (from, words, to, times) in confirmed) routes.Confirmed(from, false, words, to, times, Last);
        return routes;
    }

    private static HashSet<(Guid, Guid)> Pairs(TransferRoutes routes, params TransferSide[] rows) => [.. RouteMatcher.Pair(rows, routes, 3).Pairs.Select(p => (p.OutId, p.InId))];

    [Fact]
    public void The_same_amount_through_three_accounts_is_followed()
    {
        var (a, b, c, d) = (Row(Pay, 2, -500, "TO JOINT"), Row(Joint, 2, 500, "FROM PAY"), Row(Joint, 3, -500, "TO SAVINGS"), Row(Savings, 3, 500, "DEPOSIT"));

        Assert.Equal([(a.Id, b.Id), (c.Id, d.Id)], Pairs(Learnt((Pay, "TO JOINT", Joint, 1), (Joint, "TO SAVINGS", Savings, 1)), a, b, c, d));
        // Knowing one leaves the other pair without evidence, though it is the only one that is left.
        Assert.Equal([(a.Id, b.Id)], Pairs(Learnt((Pay, "TO JOINT", Joint, 1)), a, b, c, d));
        Assert.Empty(Pairs(new(), a, b, c, d));
    }

    [Fact]
    public void One_pair_can_settle_the_next()
    {
        // The later deposit could be from either account until the payment has the earlier one, which only it is near.
        var (a, b, later, c) = (Row(Pay, 2, -500, "TO JOINT"), Row(Joint, 2, 500, "DEPOSIT"), Row(Joint, 5, 500, "DEPOSIT"), Row(Loan, 8, -500, "REDRAW"));
        var routes = Learnt((Pay, "TO JOINT", Joint, 1), (Loan, "REDRAW", Joint, 1));

        Assert.Equal([(a.Id, b.Id), (c.Id, later.Id)], Pairs(routes, a, b, later, c));
        Assert.Empty(RouteMatcher.Pair([a, later, c], routes, 3).Pairs);
    }

    [Fact]
    public void Equal_repeats_between_two_accounts_pair_by_the_nearest_dates()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 1));
        TransferSide[] paid = [Row(Pay, 2, -500, "TO SAVINGS"), Row(Pay, 2, -500, "TO SAVINGS"), Row(Pay, 4, -500, "TO SAVINGS")];
        TransferSide[] received = [Row(Savings, 2, 500, "DEPOSIT"), Row(Savings, 2, 500, "DEPOSIT"), Row(Savings, 4, 500, "DEPOSIT")];

        var pairs = Pairs(routes, [.. paid, .. received]);

        Assert.Equal(3, pairs.Count);
        Assert.Contains((paid[2].Id, received[2].Id), pairs);
    }

    [Fact]
    public void A_payment_that_may_be_something_else_stands_in_the_way()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 1));
        var (paid, received) = (Row(Pay, 2, -500, "TO SAVINGS"), Row(Savings, 2, 500, "DEPOSIT"));
        Assert.Single(Pairs(routes, paid, received));

        // In the same account, but a shop as far as anyone knows, or already sorted, or a refund.
        Assert.Empty(Pairs(routes, paid, received, Row(Pay, 2, -500, "CORNER STORE")));
        Assert.Empty(Pairs(routes, paid, received, Row(Pay, 2, -500, "TO SAVINGS", refused: true)));
        Assert.Empty(Pairs(routes, paid, received, Row(Savings, 3, 500, "REFUND", refused: true)));
        // In another account.
        Assert.Empty(Pairs(routes, paid, received, Row(Loan, 2, -500, "ANYTHING")));
        // Words that never go there don't.
        Assert.Single(Pairs(Learnt((Pay, "TO SAVINGS", Savings, 1), (Loan, "ANYTHING", Pay, 1)), paid, received, Row(Loan, 2, -500, "ANYTHING")));
        // Too far away.
        Assert.Single(Pairs(routes, paid, received, Row(Loan, 6, -500, "ANYTHING")));
    }

    [Fact]
    public void Words_that_go_to_two_accounts_say_nothing()
    {
        var routes = Learnt((Pay, "TRANSFER", Savings, 4), (Pay, "TRANSFER", Loan, 2));
        var (paid, loan) = (Row(Pay, 2, -500, "TRANSFER"), Row(Loan, 2, 500, "DEPOSIT"));

        Assert.Empty(Pairs(routes, paid, loan));
        Assert.Null(routes.Always(paid));
        // Where the other side names the place, that is enough.
        routes.Confirmed(Loan, true, "DEPOSIT", Pay, 1, Last);
        Assert.Single(Pairs(routes, paid, loan));
        Assert.Empty(Pairs(routes, paid with { Words = "UNKNOWN" }, loan));
    }

    [Fact]
    public void Words_that_go_elsewhere_from_another_account_name_no_place()
    {
        var routes = Learnt((Pay, "TRANSFER", Savings, 4), (Joint, "TRANSFER", Loan, 4));
        var paid = Row(Pay, 2, -500, "TRANSFER");
        Assert.Empty(Pairs(routes, paid, Row(Savings, 2, 500, "DEPOSIT")));
        Assert.Null(routes.Always(paid));
    }

    [Fact]
    public void Two_that_say_the_same_with_a_new_reference_on_each_name_no_place()
    {
        var routes = Learnt((Pay, "TRANSFER #", Savings, 1), (Pay, "HOUSE MONEY", Savings, 1));
        Assert.Empty(Pairs(routes, Row(Pay, 2, -500, "TRANSFER #"), Row(Savings, 2, 500, "TRANSFER #")));
        Assert.Single(Pairs(routes, Row(Pay, 2, -500, "HOUSE MONEY"), Row(Savings, 2, 500, "HOUSE MONEY")));
    }

    /// <summary>A person marked what was paid, and Prospera found its other side.</summary>
    [Fact]
    public void What_may_usually_have_been_linked_makes_other_words_strange_too()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 1));
        routes.MayHaveLinked(Savings, true, "FROM PAY", Pay);
        var paid = Row(Pay, 2, -500, "TO SAVINGS");

        Assert.Single(Pairs(routes, paid, Row(Savings, 2, 500, "FROM PAY")));
        Assert.Empty(Pairs(routes, paid, Row(Savings, 2, 500, "FROM ZOE")));
        // Which of two is how that account writes it nobody has said.
        routes.MayHaveLinked(Savings, true, "FROM ZOE", Pay);
        Assert.Empty(Pairs(routes, paid, Row(Savings, 2, 500, "FROM PAY")));
        routes.Confirmed(Savings, true, "FROM PAY", Pay, 1, Last);
        Assert.Single(Pairs(routes, paid, Row(Savings, 2, 500, "FROM PAY")));
    }

    [Fact]
    public void What_came_for_a_mark_makes_other_words_strange_and_is_no_reason_itself()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 1));
        routes.Linked(Savings, true, "FROM PAY", Pay);
        var paid = Row(Pay, 2, -500, "TO SAVINGS");

        Assert.Single(Pairs(routes, paid, Row(Savings, 2, 500, "FROM PAY")));
        Assert.Empty(Pairs(routes, paid, Row(Savings, 2, 500, "FROM ZOE")));
        Assert.Empty(Pairs(routes, paid with { Words = "MIA" }, Row(Savings, 2, 500, "FROM PAY")));
        // Once a person has said how that account writes it, only those words will do.
        routes.Confirmed(Savings, true, "PAY SPLIT", Pay, 1, Last);
        Assert.Empty(Pairs(routes, paid, Row(Savings, 2, 500, "FROM PAY")));
    }

    [Fact]
    public void What_was_undone_as_often_as_confirmed_is_not_done_again()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 1));
        var (paid, received) = (Row(Pay, 2, -500, "TO SAVINGS"), Row(Savings, 2, 500, "DEPOSIT"));
        routes.Against(Pay, false, "TO SAVINGS", 1);
        Assert.Empty(Pairs(routes, paid, received));

        routes.Confirmed(Pay, false, "TO SAVINGS", Savings, 1, Last);
        Assert.Single(Pairs(routes, paid, received));

        // From the other side too, whatever the first says.
        routes.Against(Savings, true, "DEPOSIT", 1);
        Assert.Empty(Pairs(routes, paid, received));
    }

    [Fact]
    public void Refused_rows_and_words_that_say_nothing_are_never_linked()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 5), (Pay, "", Savings, 5));

        Assert.Empty(Pairs(routes, Row(Pay, 2, -500, "TO SAVINGS", refused: true), Row(Savings, 2, 500, "DEPOSIT")));
        Assert.Empty(Pairs(routes, Row(Pay, 2, -500, ""), Row(Savings, 2, 500, "DEPOSIT")));
    }

    [Fact]
    public void A_side_that_waits_is_only_completed_from_its_account_and_by_its_words()
    {
        var routes = Learnt((Pay, "TO JOINT", Joint, 3), (Joint, "TO SAVINGS", Savings, 3));
        // A chain whose first half was here first.
        var (a, b, c, d) = (Row(Pay, 2, -500, "TO JOINT", waitsFor: Joint), Row(Joint, 2, 500, "FROM PAY"), Row(Joint, 2, -500, "TO SAVINGS", waitsFor: Savings), Row(Savings, 2, 500, "DEPOSIT"));
        Assert.Equal([(a.Id, b.Id), (c.Id, d.Id)], Pairs(routes, a, b, c, d));

        // A person's mark isn't evidence of which of two it is.
        Assert.Empty(Pairs(new(), a, b));
        // What is marked and what isn't may each have its own.
        Assert.Empty(Pairs(routes, a, b, Row(Pay, 2, -500, "TO JOINT")));
    }

    [Fact]
    public void What_always_came_from_elsewhere_is_not_what_a_side_waits_for_but_stands_in_the_way()
    {
        var routes = Learnt((Pay, "TO SAVINGS", Savings, 3));
        // Learnt from the side that got it: such words on Savings came from Joint.
        routes.Confirmed(Savings, true, "FROM ROBIN", Joint, 3, Last);
        var (waiting, robins) = (Row(Pay, 5, -100, "TO SAVINGS", waitsFor: Savings), Row(Savings, 5, 100, "FROM ROBIN"));
        Assert.Empty(Pairs(routes, waiting, robins));
        // It may still be the one, so another that would do isn't taken for certain either.
        Assert.Empty(Pairs(routes, waiting, robins, Row(Savings, 6, 100, "DEPOSIT")));
        Assert.Single(Pairs(routes, waiting, Row(Savings, 6, 100, "DEPOSIT")));
    }

    [Fact]
    public void One_side_is_enough_where_the_other_accounts_records_do_not_reach()
    {
        var routes = Learnt((Pay, "TO LOAN", Loan, 3), (Pay, "TO SAVINGS", Savings, 2));
        var recorded = new Dictionary<Guid, (DateOnly, DateOnly)?> { [Loan] = (new(2026, 3, 5), new(2026, 3, 20)), [Savings] = null };
        TransferSide[] rows = [Row(Pay, 4, -500, "TO LOAN"), Row(Pay, 5, -500, "TO LOAN"), Row(Pay, 16, -500, "TO LOAN"), Row(Pay, 17, -500, "TO LOAN"), Row(Pay, 4, -500, "TO SAVINGS")];

        Assert.Equal([(rows[0].Id, Loan), (rows[3].Id, Loan)], RouteMatcher.OneSided(rows, routes, new HashSet<Guid>(), recorded, 3).Select(s => (s.Id, s.OtherAccountId)));
        Assert.Equal([rows[3].Id], RouteMatcher.OneSided(rows, routes, new HashSet<Guid> { rows[0].Id }, recorded, 3).Select(s => s.Id));
        Assert.Empty(RouteMatcher.OneSided([rows[0] with { Refused = true }], routes, new HashSet<Guid>(), recorded, 3));
        Assert.Equal("goes there every time, last on 3 Feb", RouteMatcher.OneSided(rows, routes, new HashSet<Guid>(), recorded, 3)[0].Reason);
        routes.Against(Pay, false, "TO LOAN", 3);
        Assert.Empty(RouteMatcher.OneSided(rows, routes, new HashSet<Guid>(), recorded, 3));
    }

    [Fact]
    public void What_a_person_says_now_is_enough_once_and_takes_the_place_of_what_was_known()
    {
        var routes = Learnt((Pay, "TRANSFER", Savings, 1));
        routes.Against(Pay, false, "TRANSFER", 4);
        var said = Row(Pay, 2, -500, "TRANSFER");
        routes.Said(said, Loan);

        Assert.Equal((Loan, said.Date), routes.Always(said));
        Assert.True(routes.Never(said, Savings));
        Assert.False(routes.InDoubt(said));
        routes.Said(Row(Pay, 2, -500, ""), Loan);
        Assert.Null(routes.Always(Row(Pay, 2, -500, "")));
    }

    [Fact]
    public void Two_hundred_thousand_rows_with_few_amounts_are_quick()
    {
        var accounts = new[] { Pay, Joint, Savings, Loan };
        var routes = Learnt((Pay, "TO JOINT", Joint, 9), (Joint, "TO SAVINGS", Savings, 9), (Savings, "TO LOAN", Loan, 9));
        string[] words = ["TO JOINT", "TO SAVINGS", "TO LOAN"];
        var start = new DateOnly(2016, 1, 1);
        // Fifty chains of transfers a day for ten years, in 400 amounts.
        var rows = Enumerable.Range(0, 200_000).Select(i =>
        {
            var (chain, step) = (i / 6, i % 6);
            return new TransferSide(Guid.NewGuid(), accounts[(step + 1) / 2], start.AddDays(chain % 3650), (step % 2 == 0 ? -1 : 1) * (1000 + chain % 400), step % 2 == 0 ? words[step / 2] : "DEPOSIT");
        }).ToList();

        var watch = Stopwatch.StartNew();
        var (pairs, _) = RouteMatcher.Pair(rows, routes, 3);

        TestContext.Current.TestOutputHelper?.WriteLine($"{pairs.Count} pairs in {watch.ElapsedMilliseconds} ms");
        Assert.True(pairs.Count > 99_000, $"{pairs.Count} pairs");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed.TotalSeconds:0.0} s");
    }
}
