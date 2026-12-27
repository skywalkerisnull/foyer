using System.Globalization;
using Microsoft.AspNetCore.Http.Extensions;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;

namespace Prospera.Server.Web;

/// <summary>What the money flow page calls things, and where they lead.</summary>
internal static class FlowText
{
    public const string Page = "/prospera/flow";

    /// <summary>The view by category, in the page's address.</summary>
    public const string Categories = "categories";

    /// <summary>The page for a day in a period; for a pay cycle, with the income it goes by.</summary>
    public static string Url(string payItemId, Google.Type.Date? date, bool planned = false, bool categories = false)
    {
        var query = new QueryBuilder();
        if (payItemId.Length > 0) query.Add("pay", payItemId);
        if (date is not null) query.Add("date", DayText.ForInput(date.ToDay()));
        if (planned || categories) query.Add("view", planned ? PlannedView.Name : Categories);
        return Page + query.ToQueryString();
    }

    /// <summary><c>December 2026</c>, or <c>17 Dec 2026 to today</c>.</summary>
    public static string Period(GetFlowResponse flow) => flow.Period == FlowPeriod.Month
        ? flow.From.ToDay().ToString("MMMM yyyy", CultureInfo.InvariantCulture)
        : $"{DayText.Short(flow.From)} to {(flow.Ongoing ? "today" : DayText.Short(flow.To))}";

    /// <summary>What the far end of a movement is called. Going to it unless <paramref name="from"/>.</summary>
    public static string End(FlowEnd end, bool from) => end.Kind switch
    {
        FlowEndKind.NotSorted => "Not sorted yet",
        FlowEndKind.OnItsWay => $"On its way {(from ? "from" : "to")} {end.Name}",
        FlowEndKind.MissingSide => $"{end.Name}, {TransferText.NotInRecords}",
        FlowEndKind.Spending when from => $"Back from {end.Name}",
        _ => end.Name,
    };

    /// <summary><c>3 transfers</c>, <c>1 card payment</c> or <c>1 transaction</c>.</summary>
    public static string Count(GetFlowResponse flow, FlowMovement movement)
    {
        var word = IsCardPayment(flow, movement) ? "card payment" : new[] { movement.From.Kind, movement.To.Kind }.Any(k => k is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.NotSorted) ? "transaction" : "transfer";
        return string.Create(CultureInfo.InvariantCulture, $"{movement.Count:N0} {word}{(movement.Count == 1 ? "" : "s")}");
    }

    /// <summary>Whether it pays a credit card from another account. What it pays for was counted when it was bought.</summary>
    public static bool IsCardPayment(GetFlowResponse flow, FlowMovement movement) =>
        movement.From.Kind == FlowEndKind.Account && movement.To.Kind == FlowEndKind.Account && flow.Accounts.Any(a => a.AccountId == movement.To.AccountId && a.Kind == AccountKind.CreditCard);

    /// <summary><c>28 Nov</c>, or <c>5 Nov to 19 Nov</c>.</summary>
    public static string Days(DateOnly first, DateOnly last)
    {
        return first == last ? Day(first) : $"{Day(first)} to {Day(last)}";

        static string Day(DateOnly day) => day.ToString("d MMM", CultureInfo.InvariantCulture);
    }

    /// <summary>The transactions of the period that a movement is made of, or near enough: those of its account, and its category when it has one.</summary>
    public static string Transactions(GetFlowResponse flow, string accountId, FlowMovement? movement = null) => new TransactionFilter
    {
        AccountId = accountId, From = DayText.ForInput(flow.From.ToDay()), To = DayText.ForInput(flow.To.ToDay()), CategoryId = movement?.CategoryId ?? "",
        Uncategorised = movement is not null && (movement.From.Kind == FlowEndKind.NotSorted || movement.To.Kind == FlowEndKind.NotSorted),
    }.Url();

    /// <summary>What is known to have come in from outside and left for it, what went to loans, and what nobody has said about yet, which may be transfers.</summary>
    public static (long In, long Out, long Loans, long NotSortedIn, long NotSortedOut) Totals(GetFlowResponse flow)
    {
        var loans = flow.Accounts.Where(a => a.Kind.IsLoan()).Select(a => a.AccountId).ToHashSet();
        return (flow.Movements.Where(m => IsOutside(m.From)).Sum(m => m.AmountCents), flow.Movements.Where(m => IsOutside(m.To)).Sum(m => m.AmountCents),
            flow.Movements.Where(m => m.From.Kind is not (FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.NotSorted) && loans.Contains(m.To.AccountId)).Sum(m => m.AmountCents),
            flow.Movements.Where(m => m.From.Kind == FlowEndKind.NotSorted).Sum(m => m.AmountCents), flow.Movements.Where(m => m.To.Kind == FlowEndKind.NotSorted).Sum(m => m.AmountCents));

        static bool IsOutside(FlowEnd end) => end.Kind is FlowEndKind.Income or FlowEndKind.Spending;
    }
}
