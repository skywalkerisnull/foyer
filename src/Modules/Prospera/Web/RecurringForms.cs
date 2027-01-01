using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using Prospera.Server.Web.Components.Shared;

namespace Prospera.Server.Web;

/// <summary>The forms of /recurring. Each goes back to the page for whoever was shown, told once what happened.</summary>
internal static class RecurringForms
{
    public const string Page = "/prospera/recurring";
    /// <summary>Which bills a person's calendar shows. Foyer's "What shows on your calendar" leads here.</summary>
    public const string CalendarPage = "/prospera/recurring/calendar";
    public const string ItemPage = "/prospera/recurring/{id:guid}";

    public static void MapRecurringForms(this IEndpointRouteBuilder app)
    {
        app.MapForm(CalendarPage + "/choose", CalendarPage, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            // Only what the page had: a category that came since is as it was.
            var shown = form["category"].OfType<string>().ToHashSet(StringComparer.Ordinal);
            await api.SetCalendarCategoriesAsync(new() { ShowCategoryIds = { shown }, HideCategoryIds = { form["listed"].OfType<string>().Distinct().Where(id => !shown.Contains(id)) } }, ct);
            return Results.Redirect(CalendarPage + "?saved=true");
        }, changes: false);

        app.MapForm("/prospera/recurring/add", Page, async (HttpContext context, ProsperaApiClient api, HouseholdClock clock, HomeChoices home, CancellationToken ct) =>
        {
            var typed = await new RecurringInput(context.Request.Form).ReadAsync(null, api, ct);
            var added = "";
            await typed.SaveAsync(async () => added = (await api.CreateRecurringItemAsync(typed.Reminding(new CreateRecurringItemRequest()
            {
                Name = typed.Name, Kind = typed.Kind, AccountId = typed.AccountId, OtherAccountId = typed.OtherAccountId, CategoryId = typed.CategoryId, PersonId = typed.PersonId,
                AmountCents = typed.AmountCents, Varies = typed.Varies, Frequency = typed.Frequency, FirstDue = typed.FirstDue, LastDue = typed.LastDue, MatchText = typed.MatchText, TimeZone = typed.TimeZone,
            }), ct)).Id);
            if (context.Request.IsFromPanel() && await api.ListRecurringItemsAsync(ct: ct) is var all && all.FirstOrDefault(i => i.Id == added) is { } item
                && await RecurringRead.RecogniseAsync(api, item, clock.Today(), home.Get(ProsperaSettings.RecurringAhead), ct) is { IsDoubtful: true })
            {
                // Its own panel says what is doubtful about its text.
                context.Say("Added");
                return Results.Redirect(Item(added) + context.Request.QueryString);
            }

            return Back(context, "added", ("new", added));
        });

        app.MapForm("/prospera/recurring/{id}/edit", Page, async (HttpContext context, string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var item = (await api.ListRecurringItemsAsync(includeEnded: true, ct)).FirstOrDefault(i => i.Id == id) ?? throw new ApiNotFoundException();
            var typed = await new RecurringInput(context.Request.Form).ReadAsync(item, api, ct);
            await typed.SaveAsync(() => api.UpdateRecurringItemAsync(typed.Reminding(new UpdateRecurringItemRequest()
            {
                Id = id, Version = version,
                Name = typed.Name, Kind = typed.Kind, AccountId = typed.AccountId, OtherAccountId = typed.OtherAccountId, CategoryId = typed.CategoryId, PersonId = typed.PersonId,
                AmountCents = typed.AmountCents, Varies = typed.Varies, Frequency = typed.Frequency, FirstDue = typed.FirstDue, LastDue = typed.LastDue, MatchText = typed.MatchText, TimeZone = typed.TimeZone,
                AmountFrom = typed.AmountFrom,
            }), ct));
            return Back(context, "saved");
        });

        // From that date on, the amount is what it was before it.
        app.MapForm("/prospera/recurring/{id}/amounts/{from}/cancel", Page, async (HttpContext context, string id, string from, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var item = (await api.ListRecurringItemsAsync(includeEnded: true, ct)).FirstOrDefault(i => i.Id == id) ?? throw new ApiNotFoundException();
            var change = item.Coming().FirstOrDefault(a => DayText.ForInput(a.From.ToDay()) == from) ?? throw new ApiNotFoundException();
            var before = item.Amounts[item.Amounts.IndexOf(change) - 1];
            var request = new UpdateRecurringItemRequest
            {
                Id = id, Version = version,
                Name = item.Name, Kind = item.Kind, AccountId = item.AccountId, OtherAccountId = item.OtherAccountId, CategoryId = item.CategoryId, PersonId = item.PersonId,
                AmountCents = before.AmountCents, Varies = before.Varies, Frequency = item.Frequency, FirstDue = item.FirstDue, LastDue = item.LastDue, MatchText = item.MatchText, TimeZone = item.TimeZone,
                AmountFrom = change.From,
            };
            await api.UpdateRecurringItemAsync(request, ct);
            return Stay(context, "kept", Item(id));
        });

        app.MapForm("/prospera/recurring/{id}/end", Page, async (HttpContext context, string id, [FromForm] uint version, [FromForm(Name = "last_due")] string? lastDue, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var day = typed.Day("last_due", lastDue);
            typed.ThrowIfWrong();
            await api.EndRecurringItemAsync(new() { Id = id, Version = version, LastDue = day }, ct);
            return Back(context, "ended");
        });

        app.MapForm("/prospera/recurring/{id}/delete", Page, async (HttpContext context, string id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DeleteRecurringItemAsync(id, ct);
            return Back(context, "deleted");
        });

        app.MapForm("/prospera/recurring/suggestions/{transactionId}/dismiss", Page, async (HttpContext context, string transactionId, ProsperaApiClient api, CancellationToken ct) =>
        {
            var suggestion = (await api.ListRecurringSuggestionsAsync(ct)).FirstOrDefault(s => SuggestionItem.IdOf(s) == transactionId) ?? throw new ApiNotFoundException();
            await api.DismissRecurringSuggestionAsync(new() { AccountId = suggestion.AccountId, Key = suggestion.Key }, ct);
            return Stay(context, "dismissed", "/prospera/recurring/found");
        });

        app.MapForm("/prospera/recurring/{id}/{due}/skip", Page, async (HttpContext context, string id, string due, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SkipOccurrenceAsync(new() { Id = id, Due = DueOf(due) }, ct);
            return Back(context, "skipped");
        });

        app.MapForm("/prospera/recurring/{id}/{due}/clear", Page, async (HttpContext context, string id, string due, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.ClearOccurrenceAsync(new() { Id = id, Due = DueOf(due) }, ct);
            return Back(context, "cleared");
        });

        app.MapForm("/prospera/recurring/{id}/{due}/paid/{transactionId}", Page, async (HttpContext context, string id, string due, string transactionId, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.MatchOccurrenceAsync(new() { Id = id, Due = DueOf(due), TransactionId = transactionId }, ct);
            return Back(context, "matched");
        });
    }

    /// <summary>The page's address for one person's items, or <c>joint</c>, with anything else it is told.</summary>
    public static string Url(string? who, params (string Name, string Value)[] told)
    {
        var query = told.Prepend(("who", who ?? "")).Where(p => p.Item2.Length > 0).Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}").ToList();
        return query.Count == 0 ? Page : $"{Page}?{string.Join('&', query)}";
    }

    /// <summary>The panel of one item.</summary>
    public static string Item(string id) => $"{Page}/{id}";

    /// <summary>The panel of one date it is due, to say what paid it or to skip it.</summary>
    /// <param name="was">A transaction to ask about first.</param>
    public static string OccurrencePage(string id, DateOnly due, Guid? was = null) => $"{Page}/{id}/{DayText.ForInput(due)}{(was is { } asked ? $"?was={asked}" : "")}";

    /// <summary>What was just done, in words; null for anything else.</summary>
    public static string? Told(string? done) => done switch
    {
        "added" => "Added.",
        "saved" => "Saved.",
        "kept" => "Cancelled. The amount won't change then.",
        "ended" => "Ended. Earlier dates stay as they were.",
        "deleted" => "Deleted.",
        "skipped" => "Skipped. It isn't counted as due any more.",
        "matched" => "Marked as paid.",
        "dismissed" => "It won't be suggested again. You can still add it yourself.",
        "cleared" => "Undone. Prospera looks for its transaction again.",
        _ => null,
    };

    /// <summary>"Every four weeks".</summary>
    public static string Words(this Frequency frequency) => Frequencies.FromProto(frequency)?.Words() ?? "";

    /// <summary>The amounts that take over after the first date it is waited for, earliest first.</summary>
    public static IReadOnlyList<RecurringAmount> Coming(this RecurringItem item) => item.NextUnpaid is not { } next ? []
        : [.. item.Amounts.Skip(1).Where(a => a.From.ToDay() > next.ToDay() && (item.LastDue is null || a.From.ToDay() <= item.LastDue.ToDay()))];

    /// <summary>"$95.00 from 12 Jan 2027".</summary>
    public static string Words(this RecurringAmount amount) =>
        $"{MoneyText.Format(Math.Abs(amount.AmountCents))}{(amount.Varies ? ", varies," : "")} from {DayText.Short(amount.From)}";

    private static Google.Type.Date? DueOf(string due)
    {
        var typed = new TypedFields();
        var day = typed.Day("due", due);
        typed.ThrowIfWrong();
        return day;
    }

    /// <summary>What can be chosen of when to remind people of a bill, by how many days; empty for by its size.</summary>
    public static IReadOnlyList<(string Days, string Words)> RemindChoices(RecurringItem? item) =>
    [
        ("", "By its size"), ("-1", "Never"),
        .. new[] { 0, 1, 3, 7, 14, 21, 28 }.Concat(item is { HasRemindDays: true, RemindDays: > 0 } ? [item.RemindDays] : []).Distinct().Order().Select(d => (d.ToString(CultureInfo.InvariantCulture), RemindWords(d))),
    ];

    /// <summary>"3 days before".</summary>
    public static string RemindWords(int days) => days switch { < 0 => "Never", 0 => "On the day", 1 => "1 day before", 7 => "A week before", _ => $"{days} days before" };

    /// <summary>To the page under the panel, which says what was done in words over it; without scripts the page says so itself.</summary>
    private static IResult Back(HttpContext context, string done, params (string Name, string Value)[] more)
    {
        if (!context.Request.IsFromPanel()) return Results.Redirect(LocalUrl.Safe(Url(context.Request.Query["who"], [("show", context.Request.Query["show"].ToString()), ("done", done), .. more])));
        context.Say(Told(done)!);
        return Results.Empty;
    }

    /// <summary>The same, but a panel stays open, brought up to date.</summary>
    private static IResult Stay(HttpContext context, string done, string panel)
    {
        if (!context.Request.IsFromPanel()) return Back(context, done);
        context.Say(Told(done)!);
        return Results.Redirect(panel + context.Request.QueryString);
    }
}

/// <summary>What was typed about a recurring item. A transfer's <c>account_id</c> is where the money leaves from. The amount has no sign: the kind, or which account is which, gives it.</summary>
internal sealed class RecurringInput(IFormCollection form)
{
    /// <summary>Reads it as the API takes it. What the form showed without an input, because payments fix it, stays as saved.</summary>
    /// <param name="saved">The item being changed; null for a new one.</param>
    public async Task<Read> ReadAsync(RecurringItem? saved, ProsperaApiClient api, CancellationToken ct)
    {
        var typed = new TypedFields();
        var kind = saved?.Kind ?? KindOf(Typed("kind"));
        var cents = typed.PositiveCents("amount_cents", Typed("amount_cents"));
        var first = saved is not null && !form.ContainsKey("first_due") ? saved.FirstDue : typed.Day("first_due", Typed("first_due"));
        var last = string.IsNullOrWhiteSpace(Typed("last_due")) ? null : typed.Day("last_due", Typed("last_due"));
        var since = string.IsNullOrWhiteSpace(Typed("amount_from")) ? null : typed.Day("amount_from", Typed("amount_from"));
        typed.ThrowIfWrong();
        // The date the form came with is left to the API: it is another one when the dates change too.
        if (since is not null && since.Equals(saved?.NextUnpaid)) since = null;

        var wasReceived = saved is { AmountCents: > 0 };
        var (from, to) = saved is null || form.ContainsKey("account_id") ? (Typed("account_id"), Typed("other_account_id"))
            : saved.Kind == RecurringKind.Transfer && wasReceived ? (saved.OtherAccountId, saved.AccountId) : (saved.AccountId, saved.OtherAccountId);
        // The item is kept from the side whose transactions show it: the money's source, unless only the other has transactions,
        // or it was already kept from there.
        var received = kind == RecurringKind.Transfer && (wasReceived
            ? saved!.AccountId == to || !await HasTransactionsAsync(from)
            : !await HasTransactionsAsync(from) && await HasTransactionsAsync(to));
        return new Read(
            Typed("name"), kind, received ? to : from, received ? from : to, Typed("category_id"), Typed("person_id"),
            kind == RecurringKind.Income || received ? cents : -cents, Typed("varies") == "true",
            saved is not null && !form.ContainsKey("frequency") ? saved.Frequency : Enum.TryParse<Frequency>(Typed("frequency"), out var frequency) ? frequency : default,
            first, last, Typed("match_text"), saved is not null && !form.ContainsKey("time_zone") ? saved.TimeZone : Typed("time_zone"), since, received,
            !form.ContainsKey("remind_days") ? saved is { HasRemindDays: true } ? saved.RemindDays : null : int.TryParse(Typed("remind_days"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var days) ? days : null);

        async Task<bool> HasTransactionsAsync(string id) => (await api.ListAccountsAsync(includeClosed: true, ct)).Any(a => a.Id == id && a.Source == BalanceSource.Transactions);
    }

    private string Typed(string field) => form[field].ToString();

    public static RecurringKind KindOf(string? text) => text switch
    {
        "income" => RecurringKind.Income,
        "transfer" => RecurringKind.Transfer,
        "bill" => RecurringKind.Bill,
        _ => RecurringKind.Unspecified,
    };

    /// <param name="Received">The accounts were swapped, so errors about them are too.</param>
    internal sealed record Read(
        string Name, RecurringKind Kind, string AccountId, string OtherAccountId, string CategoryId, string PersonId, long AmountCents, bool Varies,
        Frequency Frequency, Google.Type.Date? FirstDue, Google.Type.Date? LastDue, string MatchText, string TimeZone, Google.Type.Date? AmountFrom, bool Received,
        int? RemindDays)
    {
        /// <summary>With what was said about reminders, which is left unset to go by the bill's size.</summary>
        public CreateRecurringItemRequest Reminding(CreateRecurringItemRequest request)
        {
            if (RemindDays is { } days) request.RemindDays = days;
            return request;
        }

        public UpdateRecurringItemRequest Reminding(UpdateRecurringItemRequest request)
        {
            // Left unset it would stay as it was.
            request.RemindDays = RemindDays ?? RecurringItemEntity.RemindBySize;
            return request;
        }

        public async Task SaveAsync(Func<Task> save)
        {
            try
            {
                await save();
            }
            catch (ApiValidationException ex) when (Received)
            {
                throw new ApiValidationException(ex.Message, ex.Fields.ToDictionary(
                    f => f.Key switch { "account_id" => "other_account_id", "other_account_id" => "account_id", _ => f.Key }, f => f.Value));
            }
        }
    }
}
