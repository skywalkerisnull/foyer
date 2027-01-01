using Mise.Contracts.Plans.V1;
using Mise.Server.Web;

namespace Mise.UnitTests.Web;

public class ShopListTests
{
    private static readonly DateOnly Today = new(2031, 3, 5);

    [Theory]
    [InlineData("2031-03-05", true, "2031-03-05")]
    [InlineData("2031-03-05_2031-03-11", false, "2031-03-05_2031-03-11")]
    [InlineData("2031-03-05_2031-03-05", false, "2031-03-05_2031-03-05")]
    public void An_address_names_a_week_or_some_days(string text, bool week, string written)
    {
        Assert.True(ShopList.TryParse(text, out var list));
        Assert.Equal((week, written), (list.IsWeek, list.Text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("today")]
    [InlineData("2031-03-05_")]
    [InlineData("2031-03-11_2031-03-05")]
    [InlineData("2031-03-05_2031-03-06_2031-03-07")]
    public void Anything_else_is_no_list(string? text) => Assert.False(ShopList.TryParse(text, out _));

    [Theory]
    [InlineData(0, "today")]
    [InlineData(1, "yesterday")]
    [InlineData(4, "Saturday")]
    [InlineData(7, "26 February")]
    public void A_day_is_said_as_people_say_it(int ago, string said) => Assert.Equal(said, ShopText.Day(Today.AddDays(-ago), Today));

    [Fact]
    public void Days_are_said_once_over_a_month_they_share()
    {
        Assert.Equal("Wednesday 5 to Tuesday 11 March", ShopText.Days(Today, Today.AddDays(6)));
        Assert.Equal("Wednesday 5 March to Wednesday 2 April", ShopText.Days(Today, Today.AddDays(28)));
        Assert.Equal("Wednesday 5 March", ShopText.Days(Today, Today));
    }

    [Theory]
    [InlineData(ShoppingStartKind.Unticked, 14, "14 things unticked.")]
    [InlineData(ShoppingStartKind.Unticked, 1, "1 thing unticked.")]
    [InlineData(ShoppingStartKind.Done, 0, "Done shopping.")]
    public void What_was_done_is_said_with_its_number(ShoppingStartKind kind, int count, string said) => Assert.Equal(said, ShopText.Started(new ShoppingStart { Kind = kind, Count = count }));
}
