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

    /// <summary>The page for a time; for one account, with that.</summary>
    public static string Url(FlowTime time, bool planned = false, bool categories = false, string account = "")
    {
        var query = new QueryBuilder();
        if (time.Slug.Length > 0) query.Add("period", time.Slug);
        if (time.Pay.Length > 0) query.Add("pay", time.Pay);
        if (time.Date is { } date) query.Add("date", DayText.ForInput(date));
        if (time.Day != 0 && time.Day != time.Date?.Day) query.Add("day", time.Day.ToString(CultureInfo.InvariantCulture));
        if (account.Length > 0) query.Add("account", account);
        if (planned || categories) query.Add("view", planned ? PlannedView.Name : Categories);
        return Page + query.ToQueryString();
    }

    /// <summary><c>December 2026</c>, <c>17 Dec 2026 to today</c> from one pay to the next, or <c>25 Nov to 29 Dec</c>.</summary>
    /// <param name="thisYear">The present year, which needs no saying; null says it.</param>
    public static string Period(GetFlowResponse flow, int? thisYear = null) => flow.Period switch
    {
        FlowPeriod.Month => flow.From.ToDay().ToString("MMMM yyyy", CultureInfo.InvariantCulture),
        FlowPeriod.PayCycle => $"{DayText.Short(flow.From)} to {(flow.Ongoing ? "today" : DayText.Short(flow.To))}",
        _ => Span(flow.From.ToDay(), flow.To.ToDay(), thisYear),
    };

    /// <summary><c>25 Nov to 29 Dec</c>, with the year when it isn't the present one, and with both when they differ.</summary>
    public static string Span(DateOnly from, DateOnly to, int? thisYear) =>
        from.Year != to.Year ? $"{DayText.Short(from)} to {DayText.Short(to)}" : Days(from, to) + (to.Year == thisYear ? "" : string.Create(CultureInfo.InvariantCulture, $" {to.Year}"));

    /// <summary>What the far end of a movement is called. Going to it unless <paramref name="from"/>.</summary>
    public static string End(FlowEnd end, bool from) => end.Kind switch
    {
        FlowEndKind.NotSorted => "Not sorted yet",
        FlowEndKind.OnItsWay => $"On its way {(from ? "from" : "to")} {end.Name}",
        FlowEndKind.MissingSide => $"{end.Name}, {TransferText.NotInRecords}",
        FlowEndKind.Spending when from => $"Back from {end.Name}",
        FlowEndKind.OtherMoney => $"Other money into {end.Name}",
        FlowEndKind.NotMatched => "Not said what for",
        _ => end.Name,
    };

    /// <summary><c>3 transfers</c>, <c>1 card payment</c> or <c>1 transaction</c>.</summary>
    public static string Count(GetFlowResponse flow, FlowMovement movement)
    {
        var word = IsCardPayment(flow, movement) || movement.To.Kind == FlowEndKind.NotMatched ? "card payment" : new[] { movement.From.Kind, movement.To.Kind }.Any(k => k is FlowEndKind.Income or FlowEndKind.Spending or FlowEndKind.NotSorted or FlowEndKind.OtherMoney) ? "transaction" : "transfer";
        return string.Create(CultureInfo.InvariantCulture, $"{movement.Count:N0} {word}{(movement.Count == 1 ? "" : "s")}");
    }

    /// <summary>What went the other way between the same two, such as <c>; $200.00 came back</c>, or nothing.</summary>
    /// <param name="flow">What the movement is in.</param>
    /// <param name="movement">What is told.</param>
    /// <param name="into">Whether it is told among what came into an account, and not what left it.</param>
    public static string Other(GetFlowResponse flow, FlowMovement movement, bool into)
    {
        var cents = flow.Movements.Where(m => Same(m.From, movement.To) && Same(m.To, movement.From) && !Same(m.From, m.To)).Sum(m => m.AmountCents);
        return cents == 0 ? "" : $"; {MoneyText.Format(cents)} {(into ? "went the other way" : "came back")}";

        // One that paid the account followed is told apart from one it paid.
        static bool Same(FlowEnd a, FlowEnd b) => a.AccountId == b.AccountId && a.Name == b.Name && KindOf(a) == KindOf(b);
        static FlowEndKind KindOf(FlowEnd end) => end.Kind == FlowEndKind.OtherAccount ? FlowEndKind.Account : end.Kind;
    }

    /// <summary>Whether it pays a credit card from another account. What it pays for was counted when it was bought.</summary>
    public static bool IsCardPayment(GetFlowResponse flow, FlowMovement movement) =>
        movement.From.Kind is FlowEndKind.Account or FlowEndKind.OtherAccount && movement.To.Kind == FlowEndKind.Account && flow.Accounts.Any(a => a.AccountId == movement.To.AccountId && a.Kind == AccountKind.CreditCard);

    /// <summary>The flow with only what the account followed is about, for the picture and the way it went. The flow itself when none is.</summary>
    public static GetFlowResponse Around(GetFlowResponse flow)
    {
        if (flow.Followed is not { } followed) return flow;
        var around = new GetFlowResponse { Period = flow.Period, From = flow.From, To = flow.To, Ongoing = flow.Ongoing, PayItemId = flow.PayItemId, Followed = followed, Movements = { followed.Movements } };
        around.Accounts.AddRange(flow.Accounts.Where(a => followed.AccountIds.Contains(a.AccountId)));
        around.Loops.AddRange(flow.Loops.Where(l => l.AccountIds.Any(followed.AccountIds.Contains)));
        return around;
    }

    /// <summary>What to say of where the money of the account followed went on to: nothing when it paid no other account.</summary>
    /// <param name="both">Whether what came back is drawn too: then nothing is left out that would have to be explained.</param>
    public static string WentOn(GetFlowResponse flow, bool both = false)
    {
        if (flow.Followed is not { } followed) return "";
        List<string> back = both ? [] : followed.Movements.Where(m => m.From.Kind == FlowEndKind.Account && m.From.AccountId == followed.AccountId && m.To.Kind == FlowEndKind.Account && !followed.AccountIds.Contains(m.To.AccountId)).Select(m => m.To.Name).ToList();
        var (on, names) = (followed.AccountIds.Count > 1 ? " Where that went to another of your accounts, it is followed on from there" : "", AccountText.List(back));
        return back.Count == 0 ? (on.Length > 0 ? on + "." : "") : on.Length > 0 ? $"{on}, but not into {names}, because as much came back." : $" It isn't followed into {names}, because as much came back.";
    }

    /// <summary>What to know about an account on the way from the one followed: which of what left it can be said to be from there.</summary>
    public static IEnumerable<string> OnTheWay(GetFlowResponse flow, string accountId, string followedName)
    {
        if (flow.Followed is not { } followed || accountId == followed.AccountId) yield break;
        if (followed.Cards.FirstOrDefault(c => c.AccountId == accountId) is { } card)
        {
            var bought = AccountText.List([.. card.PaidFor.Select(m => $"{(m.From.Kind == FlowEndKind.Account ? End(m.To, false) : End(m.From, true))} {MoneyText.Format(m.AmountCents)}")]);
            if (card.Exact)
            {
                yield return $"The {MoneyText.Format(card.MatchedCents)} paid to it was for {bought}. Only that is shown on the way, on whatever day it was bought. Open the card for everything on it.";
                if (card.PaidCents > card.MatchedCents) yield return $"Nobody has said what the other {MoneyText.Format(card.PaidCents - card.MatchedCents)} was for.";
            }
            else
            {
                yield return $"This is everything the card bought in {Named(flow)}, whoever paid for it. A payment is often for what was bought before it, so this needn't be what the {MoneyText.Format(card.PaidCents)} paid for.";
                if (card.MatchedCents > 0) yield return $"{MoneyText.Format(card.MatchedCents)} of that is known to have been for {bought}.";
            }

            if (card.BoughtBeforeCents > 0) yield return $"{MoneyText.Format(card.BoughtBeforeCents)} of it was bought before {DayText.Short(flow.From)}.";
        }

        if (followed.Movements.FirstOrDefault(m => m.From.Kind == FlowEndKind.OtherMoney && m.From.AccountId == accountId) is { } other)
            yield return $"{MoneyText.Format(other.AmountCents)} came into it from elsewhere too, so not all that left it was from {followedName}.";
        else if (flow.Accounts.FirstOrDefault(a => a.AccountId == accountId) is { Kind: not AccountKind.CreditCard } own && own.OutCents > own.InCents)
            yield return $"{MoneyText.Format(own.OutCents - own.InCents)} more left it than came in, so not all that left it was from {followedName}.";

        static string Named(GetFlowResponse flow) => flow.Period == FlowPeriod.Month ? Period(flow) : "this time";
    }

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
