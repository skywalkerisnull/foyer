using Mise.Contracts.Plans.V1;
using Mise.Server.Plans;

namespace Mise.Server.Web;

/// <summary>
/// Which shopping list an address names: a week's by any of its days ("2031-03-04"), or some days' by the first and the last
/// ("2031-03-05_2031-03-11"). Both are days, never "today", so a tick kept on a phone overnight is still for the list it was made on.
/// </summary>
public readonly record struct ShopList(DateOnly From, DateOnly? Until)
{
    /// <summary>The page for going now, as far as the home looks.</summary>
    public const string Today = "/mise/shopping/today";

    public bool IsWeek => Until is null;

    /// <summary>As it's written in an address.</summary>
    public string Text => Until is { } until ? $"{Weeks.ToText(From)}_{Weeks.ToText(until)}" : Weeks.ToText(From);

    public string Url => $"/mise/shopping/{Text}";

    /// <summary>The list as its forms name it: a week by its middle day (<see cref="Weeks.Middle"/>).</summary>
    public ShopList ForForms => IsWeek ? new(Weeks.Middle(From), null) : this;

    public ShoppingDays Days => new() { FromDate = Weeks.ToText(From), UntilDate = Weeks.ToText(Until ?? From.AddDays(6)) };

    public static ShopList Of(ShoppingList list) => list.WeekStart.Length > 0
        ? new(Weeks.TryParse(list.WeekStart, out var week) ? week : default, null)
        : new(Weeks.TryParse(list.FromDate, out var from) ? from : default, Weeks.TryParse(list.UntilDate, out var until) ? until : default);

    public static bool TryParse(string? text, out ShopList list)
    {
        list = default;
        if (Weeks.TryParse(text, out var week))
        {
            list = new(week, null);
            return true;
        }

        if (text?.Split('_') is not [var first, var last] || !Weeks.TryParse(first, out var from) || !Weeks.TryParse(last, out var until) || until < from) return false;
        list = new(from, until);
        return true;
    }
}
