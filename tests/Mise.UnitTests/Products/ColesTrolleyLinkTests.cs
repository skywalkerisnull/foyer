using Mise.Contracts.Plans.V1;
using Mise.Contracts.Products.V1;
using Mise.Server.Coles;
using Mise.Server.Plans;

namespace Mise.UnitTests.Products;

public class ColesTrolleyLinkTests
{
    private static CoveredItem Item(string name, string code = "", int packs = 0, Store store = Store.Coles, bool ticked = false,
        ShoppingItemCheck check = ShoppingItemCheck.Unspecified, bool answered = false)
    {
        var item = new ShoppingItem { Key = name + "#" + code, Name = name, Checked = ticked, Check = check, Answered = answered };
        if (code.Length > 0) item.Product = new ShoppingProduct { Store = store, Stockcode = code, Name = $"Coles {name}", Packs = packs };
        var need = new ShoppingNeed(Guid.NewGuid().ToString(), name, false, "", 1, default);
        return new CoveredItem(new BuiltItem(item, [need], _ => packs), [new MetNeed(need, ticked, 0, null, HomeAnswer.Ask)]);
    }

    [Fact]
    public void The_link_names_the_partner_and_each_product_with_its_packs()
    {
        var trolley = ColesTrolleyLink.Build([Item("arborio rice", "5988586", 2), Item("beef mince", "8465788", 3)], [], 99);

        Assert.Equal("https://coles.com.au/ext-cart?cid=partner:referral:recipes&product_ids=5988586_2,8465788_3", ColesTrolleyLink.Url(trolley.Lines, "partner"));
        Assert.Equal(["Coles arborio rice", "Coles beef mince"], trolley.Lines.Select(l => l.Name));
        Assert.Empty(trolley.LeftOut);
    }

    [Fact]
    public void Only_whats_still_to_buy_from_Coles_goes()
    {
        var trolley = ColesTrolleyLink.Build(
        [
            Item("rice", "1", 1), Item("eggs", "2", 1, ticked: true), Item("onions"), Item("bread", "3", 1, Store.Woolworths),
            Item("salt", "4", 1, check: ShoppingItemCheck.Staple), Item("flour", "5", 1, check: ShoppingItemCheck.Staple, answered: true),
        ], [], 99);

        Assert.Equal(["1", "5"], trolley.Lines.Select(l => l.Stockcode));
        Assert.Equal(["onions", "bread"], trolley.LeftOut);
        Assert.Equal(1, trolley.ToCheck);
    }

    [Fact]
    public void The_same_product_is_one_line_and_an_unknown_number_of_packs_is_one()
    {
        var trolley = ColesTrolleyLink.Build([Item("cheese", "7", 2), Item("grated cheese", "7"), Item("ham", "8"), Item("water", "9", 999)], [], 99);

        Assert.Equal([("7", 3, true), ("8", 1, true), ("9", 99, false)], trolley.Lines.Select(l => (l.Stockcode, l.Quantity, l.QuantityUnknown)));
    }

    [Fact]
    public void Nothing_can_break_out_of_the_link()
    {
        Assert.StartsWith("https://coles.com.au/ext-cart?cid=a%26b%3Dc:referral", ColesTrolleyLink.Url([], "a&b=c"));
        Assert.Equal(["odd"], ColesTrolleyLink.Build([Item("odd", "1_9,2", 1)], [], 99).LeftOut);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void What_was_sent_for_a_week_comes_off_what_it_needs_now(bool freshSince)
    {
        var mince = Item("mince", "7", 3);
        var at = new DateTimeOffset(2031, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var sent = new SentPacks("7", "Coles mince", 1, at, mince.Built.Needs.ToDictionary(n => n.Key, n => n.Quantity), ByWeek: true);

        // More people since: the rest is offered, and a fresh shop doesn't lose it.
        Assert.Equal(2, Assert.Single(ColesTrolleyLink.Build([mince], [sent], 99, freshSince ? at.AddDays(1) : null).Lines).Quantity);
        Assert.Empty(ColesTrolleyLink.Build([mince], [sent with { Quantity = 3 }], 99, freshSince ? at.AddDays(1) : null).Lines);
    }
}
