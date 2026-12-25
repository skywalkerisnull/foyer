using Prospera.Forecasting.Checks;
using Prospera.Server.Loans;

namespace Prospera.UnitTests;

public sealed class InterestTransactionsTests
{
    private static readonly DateOnly Day = new(2026, 6, 1);

    private static LoanLine Whole(string text, long cents, string? category = null) => new(Guid.NewGuid(), false, Day, cents, text, category);

    [Theory]
    [InlineData("INTEREST CHARGED", -100, null, 100, 0)]
    [InlineData("DEBIT", -100, "Unit loan interest", 100, 0)]
    // Sorted as something else, it is still what the bank called it.
    [InlineData("LOAN INTEREST", -100, "Home", 100, 0)]
    [InlineData("INTEREST RATE LOCK FEE", -100, null, 0, 0)]
    [InlineData("INTEREST PAYMENT RECEIVED", 100, null, 0, 0)]
    [InlineData("REPAYMENT", 100, null, 0, 0)]
    [InlineData("REVERSAL OF FEE", 100, null, 0, 0)]
    [InlineData("INTEREST REVERSAL", 100, null, 0, 100)]
    [InlineData("INTEREST ADJUSTMENT", -100, null, 0, -100)]
    [InlineData("ACCOUNT KEEPING FEE", -100, "Interest and fees", 0, 0)]
    [InlineData("INTEREST CREDIT", 100, null, 0, 100)]
    [InlineData("INTEREST ADJ", 100, null, 0, 100)]
    [InlineData("DIRECT CREDIT INTEREST PAYMENT", 100, null, 0, 0)]
    [InlineData("INTEREST PAYMENT CREDIT", 100, "Loan interest", 0, 0)]
    // Money out that says credit is still a charge.
    [InlineData("CREDIT INTEREST CHARGED", -100, null, 100, 0)]
    public void Interest_and_its_corrections_are_told_apart(string text, long cents, string? category, long charged, long corrected)
    {
        var (charges, corrections) = InterestTransactions.Find([Whole(text, cents, category)]);

        Assert.Equal((charged, corrected), (charges.Sum(c => c.Cents), corrections.Sum(c => c.Cents)));
    }

    [Fact]
    public void Of_a_split_one_the_interest_counts_or_all_of_it_when_no_part_says()
    {
        var id = Guid.NewGuid();
        LoanLine Part(long cents, string category) => new(id, true, Day, cents, "INTEREST AND FEES", category);

        Assert.Equal([new Entry(Day, 90)], InterestTransactions.Find([Part(-90, "Loan interest"), Part(-10, "Fees")]).Charges);
        var shared = Guid.NewGuid();
        Assert.Equal([new Entry(Day, 100)], InterestTransactions.Find([new(shared, true, Day, -60, "INTEREST", "Home"), new(shared, true, Day, -40, "INTEREST", "Rental")]).Charges);
    }
}
