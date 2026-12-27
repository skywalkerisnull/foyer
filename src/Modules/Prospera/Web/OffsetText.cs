using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>When an account is a loan's offset, in words, in forms and in addresses.</summary>
internal static class OffsetText
{
    public static string From(string accountId) => $"offset_from_{accountId}";
    public static string To(string accountId) => $"offset_to_{accountId}";

    public static bool IsOver(this OffsetPeriod period, DateOnly today) => period.To is { } to && to.ToDay() < today;

    /// <summary>The one that a form's tick is about: today's, or else the next. Null when all are over.</summary>
    public static OffsetPeriod? Current(IEnumerable<OffsetPeriod> periods, string accountId, DateOnly today) => periods.FirstOrDefault(p => p.AccountId == accountId && !p.IsOver(today));

    /// <summary><c>since 14 March 2025</c>, <c>from 1 May 2024 to 30 June 2024</c>. Empty when it has no dates.</summary>
    public static string When(OffsetPeriod period, DateOnly today) => (period.From, period.To) switch
    {
        (null, null) => "",
        ({ } from, null) => $"{(from.ToDay() > today ? "from" : "since")} {DayText.Long(from)}",
        (null, { } to) => $"until {DayText.Long(to)}",
        ({ } from, { } to) => $"from {DayText.Long(from)} to {DayText.Long(to)}",
    };

    /// <summary>A name with its days after it: <c>Rainy day since 14 March 2025</c>.</summary>
    public static string Named(string name, OffsetPeriod period, DateOnly today) => $"{name} {When(period, today)}".TrimEnd();

    /// <summary>The ticked accounts with their days, and every time that a form has no inputs for as it was.</summary>
    public static OffsetPeriods Read(RateFields typed, IEnumerable<string?> ticked, IReadOnlyCollection<OffsetPeriod> saved, DateOnly today)
    {
        var chosen = ticked.OfType<string>().Distinct().ToList();
        var asked = new OffsetPeriods { Periods = { chosen.Select(id => new OffsetPeriod { AccountId = id, From = typed.OptionalDay(From(id)), To = typed.OptionalDay(To(id)) }) } };
        asked.Periods.Add(saved.Where(p => Current(saved, p.AccountId, today) != p));
        return asked;
    }

    /// <summary>The input that something the API says is wrong was typed in, for <see cref="Read"/>'s periods.</summary>
    public static string Input(string field, IReadOnlyList<OffsetPeriod>? asked, int ticked)
    {
        if (field == "offset_periods.periods") return "offset_account_ids"; // too many of them
        for (var i = 0; i < asked?.Count; i++)
        {
            var at = $"offset_periods.periods[{i}].";
            if (!field.StartsWith(at, StringComparison.Ordinal)) continue;
            // One that is only kept meets one that was typed.
            if (i >= ticked) return asked.Take(ticked).Any(p => p.AccountId == asked[i].AccountId) ? From(asked[i].AccountId) : "offset_account_ids";
            return field[at.Length..] switch { "from" => From(asked[i].AccountId), "to" => To(asked[i].AccountId), _ => "offset_account_ids" };
        }

        return field;
    }

    /// <summary>The form that changes a loan's offset, with a first day filled in. Opening it saves nothing.</summary>
    public static string Form(string offsetId, string loanId, Google.Type.Date? from = null) => $"/prospera/accounts/{offsetId}/offset/{loanId}/change?offset_loan={loanId}{(from is null ? "" : $"&offset_from={DayText.ForInput(from.ToDay())}")}";
}
