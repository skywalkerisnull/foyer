using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.Server.Web;

/// <summary>What the panels of /recurring read of one item.</summary>
internal static class RecurringRead
{
    public const int DaysAhead = 35;
    /// <summary>How far back to look for what was missed: with the days ahead, the longest period the API gives.</summary>
    public const int DaysBack = 731 - DaysAhead;

    /// <summary>The item, ended ones too. One that isn't there is <see cref="ApiNotFoundException"/>.</summary>
    public static async Task<RecurringItem> ItemAsync(ProsperaApiClient api, string id, CancellationToken ct) =>
        (await api.ListRecurringItemsAsync(includeEnded: true, ct)).FirstOrDefault(i => i.Id == id) ?? throw new ApiNotFoundException();

    /// <summary>Every date something is or was due, from as far back as the API goes to five weeks from now.</summary>
    public static Task<IReadOnlyList<Occurrence>> DatesAsync(ProsperaApiClient api, DateOnly today, CancellationToken ct) =>
        api.ListOccurrencesAsync(new() { From = today.AddDays(-DaysBack).ToProto(), To = today.AddDays(DaysAhead).ToProto() }, ct);

    /// <summary>What a saved item is recognised by: its own payments don't make its text doubtful.</summary>
    public static async Task<Recognition?> RecogniseAsync(ProsperaApiClient api, RecurringItem item, DateOnly today, CancellationToken ct) =>
        await Recognition.LoadAsync(api, item.AccountId, item.MatchText, item.Varies, item.AmountCents < 0, await PaidByAsync(api, item, today, ct), ct);

    /// <summary>Looks for what else has the text that was typed, when the form was refused.</summary>
    /// <param name="api">The API.</param>
    /// <param name="refused">What was typed.</param>
    /// <param name="item">What the form started from, if anything.</param>
    /// <param name="moneyOut">Which way it goes, when the account is another one.</param>
    /// <param name="known">The transactions that are its own.</param>
    /// <param name="ct">Cancels it.</param>
    public static Task<Recognition?> RecogniseAsync(ProsperaApiClient api, RefusedForm refused, RecurringItem? item, bool moneyOut, IReadOnlyCollection<string> known, CancellationToken ct)
    {
        var account = refused.Values.TryGetValue("account_id", out var typed) ? typed.ToString() : item?.AccountId ?? "";
        var goesOut = item is null || item.AccountId != account ? moneyOut : item.AmountCents < 0;
        return Recognition.LoadAsync(api, account, refused.Values["match_text"].ToString(), refused.Values.ContainsKey("varies"), goesOut, known, ct);
    }

    public static async Task<IReadOnlyCollection<string>> PaidByAsync(ProsperaApiClient api, RecurringItem item, DateOnly today, CancellationToken ct) =>
        [.. (await DatesAsync(api, today, ct)).Where(o => o.ItemId == item.Id && o.TransactionId.Length > 0).Select(o => o.TransactionId)];

    /// <summary>The next date from today on, leaving out what is paid already.</summary>
    public static DateOnly? NextOf(RecurringItem item) => item.NextUnpaid?.ToDay() > item.NextDue?.ToDay() ? item.NextUnpaid.ToDay() : item.NextDue?.ToDay();

    /// <summary>Why nothing more is due: its last date has passed, or an account it uses is closed.</summary>
    public static string Ended(RecurringItem item, HouseholdNames names)
    {
        var closed = new[] { item.AccountId, item.OtherAccountId }.Select(id => names.Account(id)?.ClosedOn?.ToDay()).Min();
        return closed is { } day && (item.LastDue is null || item.LastDue.ToDay() > day) ? $"Its account is closed, since {DayText.Short(day)}" : $"Last due {DayText.Short(item.LastDue)}";
    }

    /// <summary>"Everyday to Savings", the way the money goes.</summary>
    public static string Route(RecurringItem item, HouseholdNames names)
    {
        var (from, to) = item.AmountCents < 0 ? (item.AccountId, item.OtherAccountId) : (item.OtherAccountId, item.AccountId);
        return $"{names.AccountName(from)} to {names.AccountName(to)}";
    }
}
