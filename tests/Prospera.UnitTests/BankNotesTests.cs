using Prospera.Contracts.V1;
using Prospera.Server.Loans;

namespace Prospera.UnitTests;

/// <summary>The words, dates and rates are invented, in the wordings a bank uses.</summary>
public sealed class BankNotesTests
{
    private static readonly DateOnly Row = new(2031, 3, 20);

    private static RateNote? Read(string text, long cents = 0, AccountKind kind = AccountKind.Mortgage, DateOnly? on = null) => BankNotes.Rate(kind, new(on ?? Row, cents, text));

    [Theory]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 4.37%", 437)]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INTEREST RATE IS 4.37%", 437)]
    [InlineData("  please  note from 4 APR 2031 your   debit int. rate is 4.37 %. ", 437)]
    [InlineData("Please Note\u00a0From 04 apr 2031, Your Debit Int Rate Is 4%", 400)]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 4.3%", 430)]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 4.370%", 437)]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 0.01%", 1)]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 25.00%", 2500)]
    public void A_change_holds_from_the_date_in_its_words(string text, int rateBp) => Assert.Equal(new(new(2031, 4, 4), rateBp, Row, false), Read(text));

    [Theory]
    [InlineData("PLEASE NOTE YOUR CURRENT DEBIT INTEREST RATE IS 4.37%")]
    [InlineData("please note your debit interest rate is 4.37 %")]
    public void Without_a_date_it_confirms_the_rate_on_its_own(string text) => Assert.Equal(new(Row, 437, Row, true), Read(text));

    [Theory]
    [InlineData("ACCOUNT #1234 ADDED AS OFFSET ACCOUNT")]
    [InlineData("AS FROM 04 Apr 2031, ACCOUNT IS NOW A 100% OFFSET ACCOUNT")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR ACCOUNT IS A 100% OFFSET")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 100%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR CREDIT INTEREST RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR OVERDRAFT DEBIT INTEREST RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT DEFAULT RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 4.37% LESS 0.50%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT MARGIN RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INDEX RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR BASE DEBIT INTEREST RATE IS 4.37%")]
    [InlineData("PLEASE NOTE FROM 04 Apr 2031 YOUR DISCOUNT DEBIT INT RATE IS 4.37%")]
    [InlineData("NEW RATE 4.37% FROM 04 Apr 2031")]
    [InlineData("INTEREST CHARGED")]
    [InlineData("")]
    public void Any_other_wording_is_left_alone(string text) => Assert.Null(Read(text));

    [Theory]
    [InlineData("04 Apr 2031", "0%")]
    [InlineData("04 Apr 2031", "0.00%")]
    [InlineData("04 Apr 2031", "25.01%")]
    // Not in whole basis points: rounding it would be a guess.
    [InlineData("04 Apr 2031", "4.375%")]
    [InlineData("31 Apr 2031", "4.37%")]
    [InlineData("00 Apr 2031", "4.37%")]
    [InlineData("04 Abc 2031", "4.37%")]
    [InlineData("04 Apr 0000", "4.37%")]
    [InlineData("04 Apr 2030", "4.37%")]
    [InlineData("04 Apr 2032", "4.37%")]
    public void A_rate_or_date_that_cannot_be_right_is_refused(string date, string rate) => Assert.Null(Read($"PLEASE NOTE FROM {date} YOUR DEBIT INT RATE IS {rate}"));

    [Fact]
    public void The_date_can_be_90_days_from_the_rows_own_and_no_more()
    {
        const string text = "PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 4.37%";
        var from = new DateOnly(2031, 4, 4);

        Assert.All([-90, 0, 90], days => Assert.NotNull(Read(text, on: from.AddDays(days))));
        Assert.All([-91, 91], days => Assert.Null(Read(text, on: from.AddDays(days))));
    }

    [Theory]
    [InlineData(AccountKind.Mortgage, true)]
    [InlineData(AccountKind.CarLoan, true)]
    [InlineData(AccountKind.OtherLoan, true)]
    [InlineData(AccountKind.Transaction, false)]
    [InlineData(AccountKind.Offset, false)]
    [InlineData(AccountKind.Savings, false)]
    [InlineData(AccountKind.CreditCard, false)]
    public void Only_a_loans_own_rows_are_read(AccountKind kind, bool isRead)
    {
        Assert.Equal(isRead, Read("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 14.20%", kind: kind) is not null);
        Assert.Equal(isRead, Read("PLEASE NOTE YOUR CURRENT DEBIT INTEREST RATE IS 14.20%", kind: kind) is not null);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void A_row_with_money_is_not_a_note(long cents) => Assert.Null(Read("PLEASE NOTE FROM 04 Apr 2031 YOUR DEBIT INT RATE IS 4.37%", cents));

    private static OffsetNote? Offset(string text, AccountKind kind, long cents = 0) => BankNotes.Offset(kind, new(Row, cents, text));

    [Theory]
    [InlineData("ACCOUNT #998877301 ADDED AS OFFSET ACCOUNT")]
    [InlineData("account # 99-887-7301 added as offset account.")]
    [InlineData("ACCOUNT 7301 ADDED AS OFFSET ACCOUNT")]
    public void A_loans_row_names_its_offset_on_its_own_date(string text)
    {
        Assert.Equal(new(OffsetNoteKind.Named, Row, "7301"), Offset(text, AccountKind.Mortgage));
        Assert.Null(Offset(text, AccountKind.Transaction));
        Assert.Null(Offset(text, AccountKind.Mortgage, 1));
    }

    [Theory]
    [InlineData("AS FROM 04 Apr 2031, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT", OffsetNoteKind.Whole)]
    [InlineData("as from 4 apr 2031 account is in a 100 % offset arrangement.", OffsetNoteKind.Whole)]
    [InlineData("AS FROM 04 Apr 2031, ACCOUNT IS IN A 100.00% OFFSET ARRANGEMENT", OffsetNoteKind.Whole)]
    [InlineData("AS FROM 04 Apr 2031, ACCOUNT IS IN A 99.99% OFFSET ARRANGEMENT", OffsetNoteKind.Partly)]
    [InlineData("AS FROM 04 Apr 2031, ACCOUNT IS IN A 60% OFFSET ARRANGEMENT", OffsetNoteKind.Partly)]
    [InlineData("FROM 04 Apr 2031, ACCOUNT NO LONGER IN AN OFFSET ARRANGEMENT", OffsetNoteKind.Ended)]
    internal void An_accounts_own_row_gives_the_date_in_its_words(string text, OffsetNoteKind kind)
    {
        Assert.All([AccountKind.Transaction, AccountKind.Savings, AccountKind.Offset], k => Assert.Equal(new(kind, new(2031, 4, 4)), Offset(text, k)));
        // The loan has the same row about itself.
        Assert.All([AccountKind.Mortgage, AccountKind.CreditCard], k => Assert.Null(Offset(text, k)));
        Assert.Null(Offset(text, AccountKind.Transaction, -1));
    }

    [Theory]
    [InlineData("ACCOUNT #301 ADDED AS OFFSET ACCOUNT", AccountKind.Mortgage)]
    [InlineData("ACCOUNT #998877301 REMOVED AS OFFSET ACCOUNT", AccountKind.Mortgage)]
    [InlineData("ACCOUNT #998877301 ADDED AS OFFSET ACCOUNT AND MORE", AccountKind.Mortgage)]
    [InlineData("AS FROM 31 Apr 2031, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT", AccountKind.Offset)]
    [InlineData("AS FROM 04 Apr 2032, ACCOUNT IS IN A 100% OFFSET ARRANGEMENT", AccountKind.Offset)]
    [InlineData("OFFSET", AccountKind.Offset)]
    public void Any_other_words_of_an_offset_are_left_alone(string text, AccountKind kind) => Assert.Null(Offset(text, kind));
}
