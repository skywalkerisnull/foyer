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

        Assert.Equal(("5.35% by 3 Feb 2030", "Now 5.1%"), NotedText.Line(noted.Rates[0]));
        Assert.Equal("Your bank's notes give this loan 3 rates you don't have.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.Equal(["Your 5.1% from 1 Feb 2031 is the bank's from 7 Jan 2031, so that entry goes.", "There are notes of 4.85% and 4.75% for 9 Jun 2030. The 4.85% came last."], NotedText.Besides(noted, Names.AccountName));
        Assert.Equal("With these, the forecast and the interest check go by 5.1% now and no offset account.", NotedText.Effect(noted, Today));
    }

    [Fact]
    public void An_offset_is_named_with_its_days_and_what_it_becomes()
    {
        var (pay, saver) = (Offset("a", NotedEffect.Added), Offset("b", NotedEffect.Differs));
        saver.Current.Add(new OffsetPeriod { AccountId = "b", From = new DateOnly(2031, 4, 1).ToProto() });
        var noted = new NotedTerms { HasTerms = true, Offsets = { pay, saver } };

        Assert.Equal("Your bank's notes give this loan 1 offset account you don't have.", NotedText.Offer(noted, Names.AccountName, Today));
        Assert.Equal(("Pay account since 6 March 2031", "The bank named it on 7 Mar 2031"), NotedText.Line(pay, Names, Today));
        Assert.Equal(("Rainy day since 6 March 2031", "The bank named it on 7 Mar 2031. You have it since 1 April 2031. It becomes an offset account"), NotedText.Line(saver, Names, Today));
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

        var said = NotedText.Besides(new() { Offsets = { one } }, Names.AccountName).ToList();

        Assert.EndsWith(says, said[0], StringComparison.Ordinal);
        Assert.Equal("Without it, the interest check may not agree.", said[1]);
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

        Assert.Equal($"With it, the forecast and the interest check go by 5.1% now and 1 offset account, {says}", NotedText.Effect(noted, Today));
        Assert.Equal($"1 rate and 1 offset account added from your bank's notes. The rate is 5.1% now, {says}", NotedText.Done(noted, Today));
        noted.Lines.Clear();
        Assert.Equal("Nothing is ticked, so nothing would change.", NotedText.Effect(noted, Today));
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
