using Prospera.Contracts.V1;
using Prospera.Server.Categories;

namespace Prospera.UnitTests.Categories;

public sealed class ProviderCategoriesTests
{
    private static readonly IReadOnlyList<KnownCategory> Starting =
        [.. StarterCategories.All.SelectMany(g => g.Names.Select(n => new KnownCategory(Guid.CreateVersion7(), n, g.Kind)))];

    [Theory]
    [InlineData("FOOD_AND_DRINK_GROCERIES", -1, "Groceries")]
    [InlineData("Groceries", -1, "Groceries")]
    [InlineData("  food & drink: groceries ", -1, "Groceries")]
    [InlineData("FOOD_AND_DRINK_BEER_WINE_AND_LIQUOR", -1, "Alcohol")]
    [InlineData("TRANSPORTATION_GAS", -1, "Fuel")]
    [InlineData("Gas and electricity", -1, "Electricity and gas")]
    [InlineData("BANK_FEES_INTEREST_CHARGE", -1, "Loan interest")]
    [InlineData("INCOME_WAGES", 1, "Salary")]
    public void A_word_of_the_list_is_one_of_ours(string word, long cents, string ours) => Assert.Equal(ours, NameOf(ProviderCategories.Suggest(word, cents, Starting)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" - ")]
    [InlineData("Other")]
    [InlineData("Uncategorized")]
    [InlineData("Gas")] // petrol or a heating bill
    [InlineData("FOOD_AND_DRINK")] // groceries or eating out
    [InlineData("TRANSFER_OUT_ACCOUNT_TRANSFER")]
    [InlineData("LOAN_PAYMENTS_MORTGAGE_PAYMENT")]
    [InlineData("INCOME_WAGES")] // money out
    public void Anything_else_suggests_nothing(string? word) => Assert.Null(ProviderCategories.Suggest(word, -1, Starting));

    [Fact]
    public void Money_in_is_never_spending_and_nothing_is_neither()
    {
        Assert.Null(ProviderCategories.Suggest("Groceries", 1, Starting));
        Assert.Null(ProviderCategories.Suggest("Groceries", 0, Starting));
    }

    [Fact]
    public void A_word_too_long_to_be_one_suggests_nothing() =>
        Assert.Null(ProviderCategories.Suggest("Groceries" + new string(' ', ProviderCategories.WordMax), -1, Starting));

    [Fact]
    public void A_category_that_was_renamed_or_is_there_twice_is_not_suggested()
    {
        Assert.Null(ProviderCategories.Suggest("Groceries", -1, [new(Guid.CreateVersion7(), "Supermarket", CategoryKind.Spending)]));
        Assert.Null(ProviderCategories.Suggest("Groceries", -1, [.. Starting, new(Guid.CreateVersion7(), "groceries", CategoryKind.Spending)]));
    }

    [Fact]
    public void Every_name_in_the_list_is_a_starting_category() => Assert.Subset(Starting.Select(c => c.Name).ToHashSet(), ProviderCategories.Names.ToHashSet());

    private static string? NameOf(Guid? id) => Starting.SingleOrDefault(c => c.Id == id)?.Name;
}
