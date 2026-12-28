using System.Text;
using Prospera.Contracts.V1;
using Prospera.Server;
using Prospera.Server.Imports;
using Prospera.Server.Imports.Parsing;

namespace Prospera.UnitTests.Imports;

public class BankWordsTests
{
    private static IReadOnlyList<PlannedRow> Planned(IReadOnlyList<ParsedRow> rows, IReadOnlyList<ExistingRow> existing, IReadOnlySet<int>? insisted = null) =>
        ImportPlanner.Plan(rows, existing, ProsperaSettings.DuplicateDays.Usually(), insisted);

    private static readonly (Guid Id, string Name)[] Categories = [.. new[] { "Groceries", "Eating out", "Medical", "Internet and phone" }.Select(n => (Guid.NewGuid(), n))];

    [Theory]
    [InlineData("GROCERIES", "Groceries")]
    [InlineData("Restaurants & takeaway", "Eating out")]
    [InlineData("  Phone  &  internet ", "Internet and phone")]
    [InlineData("Shopping", null)] // could be several
    [InlineData("Petrol", null)] // plain, but this household has no such category
    public void A_word_is_matched_only_where_its_meaning_is_plain(string word, string? category) =>
        Assert.Equal(category, Categories.Where(c => c.Id == BankWords.Meaning(word, Categories)).Select(c => c.Name).SingleOrDefault());

    [Fact]
    public void Two_categories_of_one_name_are_asked_about()
    {
        (Guid, string)[] twice = [.. Categories, (Guid.NewGuid(), "Other"), (Guid.NewGuid(), "other"), (Guid.NewGuid(), "Eating out")];
        Assert.Null(BankWords.Meaning("Other", twice));
        Assert.Null(BankWords.Meaning("Restaurants & takeaway", twice));
        Assert.Equal(Categories[0].Id, BankWords.Meaning("Groceries", twice));
    }

    [Theory]
    [InlineData("Internal transfers", true)]
    [InlineData("Transfer", true)]
    [InlineData("Transport", false)]
    public void Transfers_are_told_from_the_rest(string word, bool isOne) => Assert.Equal(isOne, BankWords.IsTransfer(word));

    [Fact]
    public void A_file_gives_the_word_beside_each_row_and_none_where_it_is_empty()
    {
        var file = Encoding.UTF8.GetBytes("Date,Amount,Details,Category\n03/02/2026,-20.00,Corner store,Groceries\n04/02/2026,-5.00,Coffee,\n05/02/2026,-6.00,Bus,Paid 123456789\n");
        var rows = CsvParser.Parse(file, new CsvMapping(true, 0, 2, 1, null, null, null, "dd/MM/yyyy", false)).Rows;
        Assert.Equal(("Groceries", (string?)null), (rows[0].BankCategory, rows[1].BankCategory));
        Assert.DoesNotContain("123456789", rows[2].BankCategory);
    }

    [Theory]
    [InlineData(null, ImportRepeats.Unspecified)] // no balance to go by
    [InlineData(0L, ImportRepeats.TheSame)]
    [InlineData(-10_00L, ImportRepeats.Separate)]
    [InlineData(-5_00L, ImportRepeats.Unspecified)] // some of them: a person says which
    public void A_balance_settles_repeats_only_when_all_or_none_of_them_fit(long? difference, ImportRepeats expected)
    {
        var day = new DateOnly(2026, 2, 3);
        ParsedRow[] rows = [new(2, day, -5_00, "Coffee shop", null), new(3, day, -5_00, "Coffee stall", null), new(4, day, -7_00, "Bus", null)];
        var existing = new[] { "one", "two" }.Select(t => new ExistingRow(Guid.NewGuid(), day, -5_00, t, null, 1));
        var plan = Planned(rows, [.. existing]);
        Assert.Equal(2, plan.Count(p => p.State == RowState.PossibleDuplicate));
        Assert.Equal(expected, AccountFiles.Settle(difference, plan));
    }
}
