using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.Server.Web;

/// <summary>What the panels of /recurring read of one item.</summary>
internal static class RecurringRead
{
    /// <summary>The longest period the API gives.</summary>
    private const int LongestDays = 731;

    /// <summary>The item, ended ones too. One that isn't there is <see cref="ApiNotFoundException"/>.</summary>
    public static async Task<RecurringItem> ItemAsync(ProsperaApiClient api, string id, CancellationToken ct) =>
        (await api.ListRecurringItemsAsync(includeEnded: true, ct)).FirstOrDefault(i => i.Id == id) ?? throw new ApiNotFoundException();

    /// <summary>Every date something is or was due, from as far back as the API goes to so many days from now (<see cref="ProsperaSettings.RecurringAhead"/>).</summary>
    public static Task<IReadOnlyList<Occurrence>> DatesAsync(ProsperaApiClient api, DateOnly today, int ahead, CancellationToken ct) =>
        api.ListOccurrencesAsync(new() { From = today.AddDays(ahead - LongestDays).ToProto(), To = today.AddDays(ahead).ToProto() }, ct);

    /// <summary>What a saved item is recognised by: its own payments don't make its text doubtful.</summary>
    public static async Task<Recognition?> RecogniseAsync(ProsperaApiClient api, RecurringItem item, DateOnly today, int ahead, CancellationToken ct) =>
        await Recognition.LoadAsync(api, item.AccountId, item.MatchText, item.Varies, item.AmountCents < 0, await PaidByAsync(api, item, today, ahead, ct), ct);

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

    public static async Task<IReadOnlyCollection<string>> PaidByAsync(ProsperaApiClient api, RecurringItem item, DateOnly today, int ahead, CancellationToken ct) =>
        [.. (await DatesAsync(api, today, ahead, ct)).Where(o => o.ItemId == item.Id && o.TransactionId.Length > 0).Select(o => o.TransactionId)];

    /// <summary>The next date from today on, leaving out what is paid already.</summary>
    public static DateOnly? NextOf(RecurringItem item) => item.NextUnpaid?.ToDay() > item.NextDue?.ToDay() ? item.NextUnpaid.ToDay() : item.NextDue?.ToDay();

    /// <summary>"$1,240.00 last time, on 12 Jan 2026"; null when nothing is known to have paid it, and for a transfer.</summary>
    public static string? LastTime(RecurringItem? item) => item?.LastPaidOn is { } on ? $"{MoneyText.Format(Math.Abs(item.LastPaidCents))} last time, on {DayText.Short(on)}" : null;

    /// <summary>The same in a list, where it is only said of what comes seldom: everyone knows what came last month.</summary>
    public static string? LastTimeInList(RecurringItem? item) => item is not null && Frequencies.FromProto(item.Frequency)?.IsSeldom() == true ? LastTime(item) : null;

    /// <summary>Why nothing more is due: its last date has passed, or an account it uses is closed.</summary>
    public static string Ended(RecurringItem item, HouseholdNames names)
    {
        var closed = new[] { item.AccountId, item.OtherAccountId }.Select(id => names.Account(id)?.ClosedOn?.ToDay()).Min();
        return closed is { } day && (item.LastDue is null || item.LastDue.ToDay() > day) ? $"Its account is closed, since {DayText.Short(day)}" : $"Last due {DayText.Short(item.LastDue)}";
    }

    /// <summary>"Sam isn't reminded until they sign in.", of those the bill is for; empty when everyone can be, or nobody is to be. Notices go to a sign-in, so nothing else would say it.</summary>
    /// <param name="owners">Whose the account is that pays it.</param>
    public static string NotReminded(RecurringItem item, IEnumerable<AccountOwner> owners, IReadOnlyList<Person> people)
    {
        if (item.Kind != RecurringKind.Bill || item is { HasRemindDays: true, RemindDays: < 0 }) return "";
        var ids = owners.Select(o => o.PersonId).ToHashSet();
        var unseen = people.Where(p => ids.Contains(p.Id) && !p.HasSignIn).Select(p => p.DisplayName).ToList();
        return unseen.Count == 0 ? "" : $"{AccountText.List(unseen)} {(unseen.Count == 1 ? "isn't" : "aren't")} reminded until they sign in.";
    }

    /// <summary>"Everyday to Savings", the way the money goes.</summary>
    public static string Route(RecurringItem item, HouseholdNames names)
    {
        var (from, to) = item.AmountCents < 0 ? (item.AccountId, item.OtherAccountId) : (item.OtherAccountId, item.AccountId);
        return $"{names.AccountName(from)} to {names.AccountName(to)}";
    }
}
