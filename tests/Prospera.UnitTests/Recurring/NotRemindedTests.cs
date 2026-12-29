using Prospera.Contracts.V1;
using Prospera.Server.Web;

namespace Prospera.UnitTests.Recurring;

public class NotRemindedTests
{
    private static readonly Person Alex = new() { Id = "a", DisplayName = "Alex", HasSignIn = true }, Sam = new() { Id = "s", DisplayName = "Sam" }, Kim = new() { Id = "k", DisplayName = "Kim" };

    private static string Of(RecurringItem item, params Person[] owners) => RecurringRead.NotReminded(item, owners.Select(o => new AccountOwner { PersonId = o.Id }), [Alex, Kim, Sam]);

    [Fact]
    public void A_bills_owners_without_a_sign_in_are_named()
    {
        var bill = new RecurringItem { Kind = RecurringKind.Bill };

        Assert.Equal("Sam isn't reminded until they sign in.", Of(bill, Alex, Sam));
        Assert.Equal("Kim and Sam aren't reminded until they sign in.", Of(bill, Alex, Sam, Kim));
        Assert.Equal("", Of(bill, Alex));
    }

    [Fact]
    public void Nothing_is_said_where_nobody_is_reminded()
    {
        Assert.Equal("", Of(new() { Kind = RecurringKind.Bill, RemindDays = -1 }, Alex, Sam));
        Assert.Equal("", Of(new() { Kind = RecurringKind.Income }, Alex, Sam));
    }
}
