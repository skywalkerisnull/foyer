using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

/// <summary>What the pages say of the rates and offsets in a bank's notes. Every name, date and rate is invented.</summary>
public sealed class NotedTextTests
{
    private static readonly DateOnly Today = new(2031, 12, 5);
    private static readonly HouseholdNames Names = new([new() { Id = "a", Name = "Pay account", Kind = AccountKind.Transaction }, new() { Id = "b", Name = "Rainy day", Kind = AccountKind.Savings }], [], [], []);

    [Fact]
    public void An_offer_names_an_entry_that_goes_and_two_notes_that_differ()
    {
        var noted = new NotedTerms
        {
            HasTerms = true, NotedNowBp = 510, Lines = { 1, 2, 3 },
            Rates =
            {
                Line(new(2030, 2, 3), 510, 535, NotedEffect.Added, byThen: true), Line(new(2030, 6, 9), 510, 485, NotedEffect.Added, other: 475),
                Line(new(2031, 1, 7), 510, 510, NotedEffect.Added), Line(new(2031, 2, 1), 510, 510, NotedEffect.Joined),
            },
            Result = new() { Rates = { Step(new(2030, 2, 3), 535), Step(new(2030, 6, 9), 485), Step(new(2031, 1, 7), 510) } },
        };
        foreach (var (i, rate) in noted.Rates.Take(3).Index()) rate.Line = i + 1;

        Assert.Equal(("5.35% already by 3 Feb 2030", "Now 5.1%"), NotedText.Line(noted.Rates[0]));
        Assert.Equal("Your bank's notes give this loan 3 rates you don't have.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.Equal(["Your 5.1% from 1 Feb 2031 is the bank's from 7 Jan 2031, so that entry goes.", "There are notes of 4.85% and 4.75% for 9 Jun 2030. The 4.85% came last."], NotedText.BesideRates(noted));
        Assert.Empty(NotedText.Besides(noted, Names.AccountName));
        Assert.Equal("With these, the forecast and the interest check go by 5.1% now and no offset account.", NotedText.Effect(noted, Names, Today));
        // With the bank's 5.1% not ticked, the entry stays.
        noted.Result.Rates.Add(Step(new(2031, 2, 1), 510));
        Assert.Single(NotedText.BesideRates(noted));
    }

    [Fact]
    public void An_offset_is_named_with_its_days_and_what_it_becomes()
    {
        var (pay, saver) = (Offset("a", NotedEffect.Added), Offset("b", NotedEffect.Differs));
        saver.Current.Add(new OffsetPeriod { AccountId = "b", From = new DateOnly(2031, 4, 1).ToProto() });
        var noted = new NotedTerms { HasTerms = true, Offsets = { pay, saver } };

        Assert.Equal("Your bank's notes give this loan 1 offset account you don't have: Pay account.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.Equal(("Pay account since 6 March 2031", "The bank named it on 7 Mar 2031"), NotedText.Line(pay, Names.AccountName, Today));
        Assert.Equal(("Rainy day since 6 March 2031", "The bank named it on 7 Mar 2031. You have it since 1 April 2031"), NotedText.Line(saver, Names.AccountName, Today));
        // What differs is said above the button too.
        Assert.Equal(["Not ticked: 1 offset account that differs from what you entered."], NotedText.Besides(noted, Names.AccountName));
        noted.Offsets.Remove(pay);
        Assert.Equal("Your bank's notes have Rainy day since 6 March 2031 as its offset. You have it since 1 April 2031.", NotedText.Offer(noted, Names.AccountName, Today));
    }

    [Theory]
    [InlineData(NotedOffsetReason.NotFound, "ending 7301, and no account here ends in that.")]
    [InlineData(NotedOffsetReason.Several, "More than one account here ends in that, so none is offered.")]
    [InlineData(NotedOffsetReason.Closed, "Pay account, which is closed, so it isn't offered.")]
    [InlineData(NotedOffsetReason.NotWhole, "only a part of Pay account, which can't be entered here, so it isn't offered.")]
    [InlineData(NotedOffsetReason.OtherLoan, "Pay account, which is another loan's offset on some of the same nights. Change that first.")]
    [InlineData(NotedOffsetReason.OtherKind, "Pay account, which isn't an everyday, savings or offset account, so it isn't offered.")]
    public void One_that_cannot_be_offered_is_named_with_the_reason(NotedOffsetReason reason, string says)
    {
        var one = Offset("a", NotedEffect.NotOffered);
        one.Reason = reason;

        Assert.Empty(NotedText.BesideOffsets(new() { Offsets = { one } }, Names.AccountName));
        var said = NotedText.Besides(new() { Offsets = { one } }, Names.AccountName).ToList();

        Assert.EndsWith($"{says} Without it, the interest check may not agree.", Assert.Single(said), StringComparison.Ordinal);
        Assert.Single(NotedText.Besides(new() { Offsets = { one }, Result = new() { Interest = new() { Charges = 19, Agreeing = 18, Unknown = 1 } } }, Names.AccountName));
    }

    [Theory]
    [InlineData(19, 19, 0, "and all 19 past charges agree.")]
    [InlineData(19, 17, 0, "and 17 of 19 past charges agree.")]
    [InlineData(19, 1, 0, "and 1 of 19 past charges agrees.")]
    [InlineData(19, 0, 0, "and 0 of 19 past charges agree.")]
    [InlineData(19, 18, 1, "and all 18 past charges that can be checked agree.")]
    [InlineData(1, 1, 0, "and the one past charge agrees.")]
    [InlineData(2, 0, 2, "and none of the past charges can be checked.")]
    public void How_many_past_charges_agree_is_said_before_and_after(int charges, int agreeing, int unknown, string says)
    {
        var noted = new NotedTerms
        {
            HasTerms = true, Lines = { 1 }, Undo = new() { Rates = { Step(new(2031, 2, 1), 510) } },
            Result = new()
            {
                Rates = { Step(new(2030, 2, 3), 535), Step(new(2031, 2, 1), 510) }, Offsets = { new OffsetPeriod { AccountId = "a", From = new DateOnly(2031, 3, 6).ToProto() } },
                Interest = new() { Charges = charges, Agreeing = agreeing, Unknown = unknown },
            },
        };

        Assert.Equal($"With it, the forecast and the interest check go by 5.1% now and 1 offset account, {says}", NotedText.Effect(noted, Names, Today));
        Assert.Equal($"1 rate and 1 offset account added from your bank's notes: Pay account. The rate is 5.1% now, {says}", NotedText.Done(noted, Names.AccountName, Today));
        noted.Lines.Clear();
        Assert.Equal("Nothing is ticked, so nothing would change.", NotedText.Effect(noted, Names, Today));
    }

    [Fact]
    public void Every_offset_account_on_offer_is_named_once_and_a_few_are_once_they_are_in()
    {
        static string Name(string id) => $"Saver {id}";
        var noted = new NotedTerms
        {
            HasTerms = true, Rates = { Line(new(2031, 1, 7), 485, 510, NotedEffect.Added) },
            Offsets = { Offset("1", NotedEffect.Added), Offset("2", NotedEffect.Added), Offset("1", NotedEffect.Added), Offset("3", NotedEffect.Added), Offset("4", NotedEffect.Same) },
        };

        Assert.Equal("Your bank's notes give this loan 1 rate and 3 offset accounts you don't have: Saver 1, Saver 2 and Saver 3.", NotedText.Offer(noted, Name, Today));
        noted.Offsets.Add(Offset("5", NotedEffect.Added));
        Assert.Equal("Your bank's notes give this loan 1 rate and 4 offset accounts you don't have: Saver 1, Saver 2, Saver 3 and Saver 5.", NotedText.Offer(noted, Name, Today));
        (noted.HasTerms, noted.NotedNowBp) = (false, 510);
        Assert.Equal("Your bank's notes give this loan's rate, now 5.1%, and 4 offset accounts: Saver 1, Saver 2, Saver 3 and Saver 5.", NotedText.Offer(noted, Name, Today));
        noted.Rates.Clear();
        Assert.Equal("Your bank's notes give this loan 4 offset accounts: Saver 1, Saver 2, Saver 3 and Saver 5.", NotedText.Offer(noted, Name, Today));

        var done = new NotedTerms { HasTerms = true, Undo = new(), Result = new() { Rates = { Step(new(2031, 1, 7), 510) }, Offsets = { new[] { "1", "2", "3" }.Select(id => new OffsetPeriod { AccountId = id }) } } };
        Assert.Equal("1 rate and 3 offset accounts added from your bank's notes: Saver 1, Saver 2 and Saver 3. The rate is 5.1% now.", NotedText.Done(done, Name, Today));
        done.Result.Offsets.Add(new OffsetPeriod { AccountId = "5" });
        Assert.Equal("1 rate and 4 offset accounts added from your bank's notes. The rate is 5.1% now.", NotedText.Done(done, Name, Today));
    }

    [Fact]
    public void However_much_there_is_to_know_it_is_said_in_a_few_sentences()
    {
        NotedRate Undecided(DateOnly from, int bp, int other)
        {
            var line = Line(from, 510, bp, NotedEffect.Added, other: other);
            line.Undecided = true;
            return line;
        }

        var noted = new NotedTerms
        {
            HasTerms = true, Lines = { 1 }, Result = new() { Rates = { Step(new(2030, 2, 3), 535) }, Offsets = { new OffsetPeriod { AccountId = "b" } } },
            Rates = { Line(new(2030, 2, 3), 510, 535, NotedEffect.Added), Line(new(2030, 4, 1), 460, 535, NotedEffect.Differs), Undecided(new(2030, 6, 9), 475, 485), Undecided(new(2030, 6, 9), 485, 475) },
            Offsets = { Offset("b", NotedEffect.Added), Offset("a", NotedEffect.NotOffered) },
        };
        noted.Offsets[1].Reason = NotedOffsetReason.Closed;

        Assert.Equal("Your bank's notes give this loan 2 rates and 1 offset account you don't have: Rainy day.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.Equal([
            "Not ticked: 1 rate that differs from what you entered and a day that the bank gives two rates for.",
            "The bank also names Pay account, which is closed, so it isn't offered. Without it, the interest check may not agree.",
        ], NotedText.Besides(noted, Names.AccountName));
        Assert.Equal("With it, the forecast and the interest check go by 5.35% now and 1 offset account. Rainy day becomes an offset account.", NotedText.Effect(noted, Names, Today));

        Assert.Equal(["There are notes of 4.75% and 4.85% for 9 Jun 2030, and nothing says which came last. Tick the one that holds."], NotedText.BesideRates(noted));

        noted.Rates.Add([Undecided(new(2030, 8, 1), 475, 485), Undecided(new(2030, 8, 1), 485, 475)]);
        noted.Offsets.Add(noted.Offsets[1].Clone());
        Assert.Equal([
            "Not ticked: 1 rate that differs from what you entered and 2 days that the bank gives two rates for.",
            "The bank also names 2 offset accounts that can't be offered, so the interest check may not agree.",
        ], NotedText.Besides(noted, Names.AccountName));
        Assert.Equal((2, 2), (NotedText.BesideRates(noted).Count(), NotedText.BesideOffsets(noted, Names.AccountName).Count()));
    }

    [Fact]
    public void Offsets_without_a_first_date_are_not_said_to_be_missing()
    {
        var noted = new NotedTerms
        {
            HasTerms = true, Lines = { 1, 2, 3 }, Offsets = { Undated("a"), Undated("b") },
            Rates = { Line(new(2030, 2, 3), 510, 535, NotedEffect.Added), Line(new(2031, 1, 7), 510, 485, NotedEffect.Added) },
        };

        Assert.Equal("Your bank's notes give this loan 2 rates you don't have, and the first dates of 2 offset accounts: Pay account and Rainy day.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.Equal("2 rates you don't have, and the first dates of 2 offset accounts", NotedText.Missing(noted));
        Assert.Equal("The bank's notes give 2 rates and the first dates of 2 offset accounts for Home loan", NotedText.InImport(noted, "Home loan"));
        noted.Lines.Clear();
        Assert.Empty(NotedText.Besides(noted, Names.AccountName));
        Assert.Equal(("Pay account since 6 March 2031", "The bank named it on 7 Mar 2031. You gave no first date"), NotedText.Line(noted.Offsets[0], Names.AccountName, Today));
        noted.Rates.Clear();
        noted.Offsets.RemoveAt(1);
        Assert.Equal("Your bank's notes give the first date of 1 offset account: Pay account.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.True(NotedText.HasAdded(noted));

        // One that somebody gave a date is only said to differ.
        (noted.Offsets[0].FirstDate, noted.Offsets[0].Current[0].From) = (false, Today.ToProto());
        Assert.EndsWith(". You have it since today", NotedText.Line(noted.Offsets[0], Names.AccountName, Today).Now, StringComparison.Ordinal);
        Assert.False(NotedText.HasAdded(noted));

        var done = new NotedTerms
        {
            Undo = new() { Offsets = { new OffsetPeriod { AccountId = "a" } } },
            Result = new() { Rates = { Step(new(2031, 1, 7), 510) }, Offsets = { new OffsetPeriod { AccountId = "a", From = new DateOnly(2031, 3, 6).ToProto() } } },
        };
        Assert.Equal("1 rate added from your bank's notes, with the first date of 1 offset account: Pay account. The rate is 5.1% now.", NotedText.Done(done, Names.AccountName, Today));
        done.Undo.Rates.Add(done.Result.Rates);
        Assert.Equal("First date of 1 offset account added from your bank's notes: Pay account. The rate is 5.1% now.", NotedText.Done(done, Names.AccountName, Today));

        static NotedOffset Undated(string account)
        {
            var one = Offset(account, NotedEffect.Differs);
            one.FirstDate = true;
            one.Current.Add(new OffsetPeriod { AccountId = account });
            return one;
        }
    }

    [Fact]
    public void What_is_ticked_is_not_said_to_be_left_out()
    {
        var noted = new NotedTerms
        {
            HasTerms = true, Lines = { 1 },
            Rates =
            {
                Line(new(2030, 2, 3), 510, 535, NotedEffect.Added), Line(new(2030, 4, 1), 460, 535, NotedEffect.Differs), Line(new(2030, 6, 9), 510, 475, NotedEffect.Added, other: 485),
                Line(new(2030, 6, 9), 510, 485, NotedEffect.Added, other: 475), Line(new(2030, 8, 1), 625, 475, NotedEffect.Differs), Line(new(2030, 8, 1), 625, 485, NotedEffect.Differs),
            },
            Offsets = { Offset("b", NotedEffect.Differs) },
        };
        foreach (var (i, rate) in noted.Rates.Index()) (rate.Line, rate.Undecided) = (i + 1, i is 2 or 3);
        noted.Offsets[0].Line = 7;

        // Two rates for one entry are one that differs.
        Assert.Equal("Not ticked: 2 rates and 1 offset account that differ from what you entered and a day that the bank gives two rates for.", Said(1));
        Assert.Equal("Not ticked: 1 rate and 1 offset account that differ from what you entered and a day that the bank gives two rates for.", Said(1, 2));
        Assert.Equal("Not ticked: 1 rate that differs from what you entered.", Said(1, 2, 4, 7));
        Assert.Null(Said(1, 2, 4, 6, 7));

        noted.Rates.Remove(noted.Rates[0]);
        foreach (var one in noted.Rates.Where(r => r.Undecided).ToList()) noted.Rates.Remove(one);
        noted.Offsets.Clear();
        Assert.EndsWith("Your bank's notes give 4.75% or 4.85% on 1 Aug 2030, where you have 6.25%.", NotedText.Offer(noted, Names.AccountName, Today), StringComparison.Ordinal);

        string? Said(params int[] lines)
        {
            noted.Lines.Clear();
            noted.Lines.Add(lines);
            return NotedText.Besides(noted, Names.AccountName).SingleOrDefault();
        }
    }

    [Fact]
    public void A_closed_loan_that_gives_an_account_up_is_named_while_that_is_ticked()
    {
        var names = new HouseholdNames([.. Names.Accounts, new() { Id = "c", Name = "Old loan", Kind = AccountKind.Mortgage }], [], [], []);
        var noted = new NotedTerms { HasTerms = true, Lines = { 1 }, Offsets = { Offset("a", NotedEffect.Added) }, Result = new() };
        (noted.Offsets[0].Line, noted.Offsets[0].From) = (1, new DateOnly(2031, 3, 20).ToProto());
        noted.Offsets[0].GivenUpBy.Add("c");

        Assert.EndsWith(" Old loan, which is closed, gives up Pay account from 20 Mar 2031.", NotedText.Effect(noted, names, Today), StringComparison.Ordinal);
        noted.Lines.Clear();
        Assert.DoesNotContain("Old loan", NotedText.Effect(noted, names, Today), StringComparison.Ordinal);
    }

    [Fact]
    public void Two_offsets_of_one_budget_are_told_apart_from_two_of_two()
    {
        Account[] offsets = [new() { Id = "a", Kind = AccountKind.Transaction }, new() { Id = "b", Kind = AccountKind.Offset }, new() { Id = "c", Kind = AccountKind.Savings }];

        Assert.True(LoanFigures.ShareABudget(offsets, [new() { AccountIds = { "a", "b" } }]));
        Assert.False(LoanFigures.ShareABudget(offsets, [new() { AccountIds = { "a", "c" } }, new() { AccountIds = { "b" } }]));
    }

    private static NotedOffset Offset(string account, NotedEffect effect) =>
        new() { Line = 1, AccountId = account, LastFour = "7301", NamedOn = new DateOnly(2031, 3, 7).ToProto(), From = new DateOnly(2031, 3, 6).ToProto(), Effect = effect };

    private static RateStep Step(DateOnly from, int bp) => new() { From = from.ToProto(), RateBp = bp };

    private static NotedRate Line(DateOnly from, int now, int bank, NotedEffect effect, bool byThen = false, int other = 0)
    {
        var line = new NotedRate { From = from.ToProto(), CurrentBp = now, NotedBp = bank, Effect = effect, ByThen = byThen };
        if (other > 0) line.OtherNotedBp.Add(other);
        return line;
    }
}
