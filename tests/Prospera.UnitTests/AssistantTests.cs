using Prospera.Contracts.V1;
using Prospera.Server.Mcp;
using Prospera.Server.Web;

namespace Prospera.UnitTests;

public class AssistantTests
{
    [Fact]
    public void A_name_goes_out_on_one_line_without_hidden_characters_and_is_cut()
    {
        Assert.Equal("Rent and power", Said.Name("Rent\u200b and\u202e\n power\0"));
        Assert.Equal(new string('a', 100), Said.Name(new string('a', 101)));
        // A character of two halves is never cut in two.
        Assert.Equal(new string('a', 99), Said.Name(new string('a', 99) + "\U0001F697"));
        Assert.Equal(new string('a', 98) + "\U0001F697", Said.Name(new string('a', 98) + "\U0001F697z"));
    }

    [Theory]
    [InlineData(0, "$0.00")]
    [InlineData(123_450, "$1,234.50")]
    [InlineData(-4_505, "-$45.05")]
    public void Money_is_plain_text_and_cents(long cents, string text) => Assert.Equal(new Money(text, cents), Said.Money(cents));

    [Fact]
    public void Percentages_and_kinds_are_words()
    {
        Assert.Equal(("6.25%", "33.33%", "-0.5%"), (Said.Percent(625), Said.Percent(3_333), Said.Percent(-50)));
        Assert.Equal("loan not cleared", Said.Words(Prospera.Contracts.V1.ForecastWarningKind.LoanNotCleared));
    }

    [Fact]
    public void The_change_record_says_which_assistant_did_it_and_for_whom()
    {
        var change = new Change { RecordType = "rule", Action = "created", Fields = { new ChangedField { Field = "text", NewValue = "SHOP" }, new ChangedField { Field = "assistant", NewValue = "Helper" } } };
        var said = ChangeText.Describe(change, new Dictionary<string, string>());
        Assert.Equal("added a rule, through the AI assistant Helper", said.Text);
        Assert.Equal("SHOP", Assert.Single(said.Lines).New);

        var renamed = new Change { RecordType = "category", Action = "changed", Fields = { new ChangedField { Field = "name", OldValue = "Pets", NewValue = "Dog" }, new ChangedField { Field = "assistant", NewValue = "Helper" } } };
        Assert.Equal("changed the name of a category from Pets to Dog, through the AI assistant Helper", ChangeText.Describe(renamed, new Dictionary<string, string>()).Text);

        // What someone agreed to is said as it was then.
        var allowed = new Change { RecordType = "assistant", Action = "allowed", Fields = { new ChangedField { Field = "until_date", NewValue = "2027-03-30" } } };
        Assert.DoesNotContain("categories", ChangeText.Describe(allowed, new Dictionary<string, string>()).Text, StringComparison.Ordinal);
        allowed.Fields.Add(new ChangedField { Field = "may_change", NewValue = "Categories and rules" });
        Assert.StartsWith("allowed AI assistants to read their figures and the joint ones, to add and rename categories, and to add rules until ", ChangeText.Describe(allowed, new Dictionary<string, string>()).Text, StringComparison.Ordinal);
    }
}
