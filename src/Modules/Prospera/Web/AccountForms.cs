using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The form posts of the account pages.</summary>
internal static class AccountForms
{
    private const string ListPage = "/prospera/accounts";
    private const string AccountPage = "/prospera/accounts/{id:guid}";

    public static void MapAccountForms(this IEndpointRouteBuilder app)
    {
        // The one place that remembers a grouping. The address says it too, so back and links keep it.
        app.MapForm("/prospera/accounts/group", ListPage, (HttpContext context, [FromForm] string? by, ISettings settings) =>
        {
            var chosen = AccountsAddress.Parse(by) ?? AccountGrouping.Kind;
            AccountsAddress.Save(context, settings, chosen);
            return Results.Redirect(LocalUrl.Safe((AccountsAddress.Of(context, settings) with { By = chosen, SaysBy = true }).Link(closed: context.Request.Query["closed"] == "true")));
        }, changes: false);

        app.MapForm("/prospera/accounts/add", ListPage, async (IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var (request, value) = typed.New();
            typed.ThrowIfInvalid();
            var account = await api.CreateAccountAsync(request, ct);
            if (value is { } cents) await api.RecordValueAsync(new() { AccountId = account.Id, Date = request.OpeningDate, AmountCents = cents }, ct);
            return Results.Redirect($"/prospera/accounts/{account.Id}");
        });

        app.MapForm("/prospera/accounts/{id:guid}/edit", AccountPage, async (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, IFormCollection form, ProsperaApiClient api, HouseholdClock clock, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var before = await api.GetAccountAsync(id.ToString(), ct);
            var request = typed.Edit(before, version);
            typed.ThrowIfInvalid();
            await api.UpdateAccountAsync(request, ct);
            // An everyday account can be linked already.
            var asks = request.Kind == AccountKind.Offset && before.Kind != AccountKind.Offset && !(await OffsetTimes.LoadAsync(api, $"{id}", await api.ListAccountsAsync(includeClosed: true, ct), ct)).IsLinked(clock.Today());
            return Results.Redirect(asks ? $"/prospera/accounts/{id}/offset/add?became=offset" : $"/prospera/accounts/{id}");
        });

        app.MapForm("/prospera/accounts/{id:guid}/value", AccountPage, async (Guid id, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var account = await api.GetAccountAsync(id.ToString(), ct);
            var request = new RecordValueRequest
            {
                AccountId = account.Id,
                Date = typed.Day("date"),
                AmountCents = typed.Balance("amount_cents", account.IsDebt, required: true) ?? 0,
            };
            typed.ThrowIfInvalid();
            await api.RecordValueAsync(request, ct);
        });

        // The opening moves by as much as its balance is out, and every balance since with it.
        app.MapForm("/prospera/accounts/{id:guid}/balance", AccountPage, async (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var account = await api.GetAccountAsync(id.ToString(), ct);
            var now = typed.Balance("balance_cents", account.IsDebt, required: true) ?? 0;
            typed.ThrowIfInvalid();
            // A transaction added since would be counted twice. Its account's version doesn't change with it.
            if (form["shown_cents"] != account.BalanceCents.ToString(CultureInfo.InvariantCulture)) throw new ApiStaleException("The balance changed.");
            await CorrectAsync(account, version, now - account.BalanceCents, api, ct);
        });

        // Whether it is paid interest. Everything else about it stays, a rate that was entered included.
        app.MapForm("/prospera/accounts/{id:guid}/interest", AccountPage, async (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, [Microsoft.AspNetCore.Mvc.FromForm] bool paid, ProsperaApiClient api, CancellationToken ct) =>
        {
            var account = await api.GetAccountAsync(id.ToString(), ct);
            await api.UpdateAccountAsync(new()
            {
                Id = account.Id, Version = version, Name = account.Name, Institution = account.Institution, Kind = account.Kind, LastFour = account.LastFour, Source = account.Source,
                OpeningDate = account.OpeningDate, OpeningBalanceCents = account.OpeningBalanceCents, Owners = { account.Owners }, NoInterest = !paid,
            }, ct);
        });

        app.MapForm("/prospera/accounts/{id:guid}/values/{date}/delete", AccountPage, async (Guid id, string date, ProsperaApiClient api, CancellationToken ct) =>
        {
            if (!DayText.TryParse(date, out var day)) throw new ApiNotFoundException();
            await api.DeleteValueAsync(new() { AccountId = id.ToString(), Date = day.ToProto() }, ct);
            return Results.Redirect($"/prospera/accounts/{id}/values");
        });

        app.MapForm("/prospera/accounts/{id:guid}/close", AccountPage, async (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new AccountFormReader(form);
            var request = new CloseAccountRequest { Id = id.ToString(), Version = version, ClosedOn = typed.Day("closed_on") };
            typed.ThrowIfInvalid();
            await api.CloseAccountAsync(request, ct);
        });

        // Its recorded values stay either way, so this can be undone while nothing is entered.
        app.MapForm("/prospera/accounts/{id:guid}/holdings", AccountPage, (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            SetSourceAsync(id, version, BalanceSource.Holdings, $"/prospera/shares/add?kind=already-own&account={id}", api, ct));

        app.MapForm("/prospera/accounts/{id:guid}/holdings/undo", AccountPage, (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            SetSourceAsync(id, version, BalanceSource.Values, $"/prospera/accounts/{id}", api, ct));

        app.MapForm("/prospera/accounts/{id:guid}/reopen", AccountPage, (Guid id, [Microsoft.AspNetCore.Mvc.FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.ReopenAccountAsync(new() { Id = id.ToString(), Version = version }, ct));

        app.MapForm("/prospera/accounts/{id:guid}/delete", AccountPage, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DeleteAccountAsync(id.ToString(), ct);
            return Results.Redirect(ListPage);
        });
    }

    /// <summary>Corrects what an account opened with, and so every balance since, by an amount. No transaction changes, and the account's history has both openings.</summary>
    internal static Task CorrectAsync(Account account, uint version, long byCents, ProsperaApiClient api, CancellationToken ct) => api.UpdateAccountAsync(new()
    {
        Id = account.Id, Version = version, Name = account.Name, Institution = account.Institution, Kind = account.Kind, LastFour = account.LastFour, Source = account.Source,
        OpeningDate = account.OpeningDate, OpeningBalanceCents = account.OpeningBalanceCents + byCents, Owners = { account.Owners },
    }, ct);

    private static async Task<IResult> SetSourceAsync(Guid id, uint version, BalanceSource source, string next, ProsperaApiClient api, CancellationToken ct)
    {
        var account = await api.GetAccountAsync(id.ToString(), ct);
        await api.UpdateAccountAsync(new()
        {
            Id = account.Id, Version = version, Name = account.Name, Institution = account.Institution, Kind = account.Kind, LastFour = account.LastFour, Source = source, Owners = { account.Owners },
        }, ct);
        return Results.LocalRedirect(next);
    }
}

/// <summary>
/// Reads the fields of <c>AccountFields</c> and <c>BalanceField</c>. It keeps what can't be read, by input name; the rest is
/// for the API to judge.
/// </summary>
internal sealed class AccountFormReader(IFormCollection form)
{
    /// <summary>The "Who owns it" choices that aren't a person's id.</summary>
    public const string EqualShares = "equal";
    public const string OtherShares = "shares";

    private readonly Dictionary<string, string> errors = [];

    /// <summary>The input for a person's exact share.</summary>
    public static string ShareName(string personId) => $"share_{personId}";

    public void ThrowIfInvalid()
    {
        if (errors.Count > 0) throw new ApiValidationException(string.Join(' ', errors.Values), errors);
    }

    /// <summary>The account to add and, when its balance comes from values, its first value for the same date.</summary>
    public (CreateAccountRequest Request, long? Value) New()
    {
        var (kind, source) = Kind();
        var fromValues = source == BalanceSource.Values;
        var balance = Balance("opening_balance_cents", kind.IsDebt(), required: !fromValues);
        // The account is saved before its value, so what the API would refuse in the value is refused here.
        if (fromValues && balance is < -Fields.MaxCents or > Fields.MaxCents) errors.TryAdd("opening_balance_cents", "This amount is too large.");
        var date = Day("opening_date");
        if (fromValues && balance is not null && date is null) errors.TryAdd("opening_date", "Enter the date of this amount.");
        var request = new CreateAccountRequest
        {
            Name = Name(),
            Institution = Text("institution"),
            Kind = kind,
            LastFour = Text("last_four"),
            Source = source,
            OpeningDate = date,
            OpeningBalanceCents = fromValues ? 0 : balance ?? 0,
            Owners = { Owners() },
        };
        return (request, fromValues ? balance : null);
    }

    /// <summary>
    /// The account to add for a bank file. What matters is what is in it now, so its opening balance is worked back from the balance
    /// after the file's last row, which the form fills in when the file settles it.
    /// </summary>
    public CreateAccountRequest NewFor(ImportFileSummary file)
    {
        var (kind, _) = Kind();
        var latest = Balance(LatestBalance, kind.IsDebt(), required: true) ?? 0;
        // The file's own figure, filled in for one sort of account before the kind was changed to the other: owed loses its minus, and in credit has no tick.
        if (kind.IsDebt() != (Text(FilledAsDebt) == "true") && file.HasClosingBalanceCents && latest == -file.ClosingBalanceCents) latest = file.ClosingBalanceCents;
        return new()
        {
            Name = Name(),
            Institution = Text("institution"),
            Kind = kind,
            LastFour = Text("last_four"),
            Source = BalanceSource.Transactions,
            OpeningDate = file.From,
            OpeningBalanceCents = latest - file.TotalCents,
            Owners = { Owners() },
        };
    }

    /// <summary>
    /// The account to add for one at a bank. It opens on the day its first fetch begins, with nothing until that fetch says what it had: nobody is asked for what the bank will tell.
    /// </summary>
    public CreateAccountRequest NewFrom(string dateField)
    {
        var (kind, _) = Kind();
        if (string.IsNullOrWhiteSpace(Text(dateField))) errors.TryAdd(dateField, "Enter a date.");
        return new()
        {
            Name = Name(), Institution = Text("institution"), Kind = kind, LastFour = Text("last_four"), Source = BalanceSource.Transactions,
            OpeningDate = Day(dateField), Owners = { Owners() },
        };
    }

    /// <summary>The input for the balance after a file's last row.</summary>
    public const string LatestBalance = "latest_balance_cents";

    /// <summary>Whether that was filled in as an amount owed.</summary>
    public const string FilledAsDebt = "filled_as_debt";

    public UpdateAccountRequest Edit(Account account, uint version)
    {
        var (kind, source) = Kind();
        // Not asked when it can't change.
        if (source == BalanceSource.Unspecified && !form.ContainsKey("source")) source = account.Source;
        // Nor here: "Track what this holds" is what changes it.
        if (account.Source == BalanceSource.Holdings && kind.CanHaveHoldings()) source = BalanceSource.Holdings;
        var fromValues = source is BalanceSource.Values or BalanceSource.Holdings;
        return new()
        {
            Id = account.Id,
            Version = version,
            Name = Name(),
            Institution = Text("institution"),
            Kind = kind,
            LastFour = Text("last_four"),
            Source = source,
            OpeningDate = fromValues ? null : Day("opening_date"),
            OpeningBalanceCents = fromValues ? 0 : Balance("opening_balance_cents", kind.IsDebt(), required: true) ?? 0,
            Owners = { Owners() },
        };
    }

    public Google.Type.Date? Day(string name)
    {
        var text = Text(name);
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DayText.TryParse(text, out var day)) return day.ToProto();
        errors.TryAdd(name, "Enter a date such as 25/12/2026.");
        return null;
    }

    /// <summary>
    /// A balance in cents. For a debt what is typed is the amount owed, with or without a minus, unless "in credit" is ticked.
    /// Null when it is empty or can't be read.
    /// </summary>
    public long? Balance(string name, bool debt, bool required)
    {
        var text = Text(name);
        if (string.IsNullOrWhiteSpace(text))
        {
            if (required) errors.TryAdd(name, "Enter an amount. It can be 0.");
            return null;
        }

        if (!MoneyText.TryParse(text, out var cents)) errors.TryAdd(name, "Enter dollars and cents, such as 1,234.50.");
        else if (!debt) return cents;
        else return form.ContainsKey(InCredit) ? Math.Abs(cents) : -Math.Abs(cents);
        return null;
    }

    /// <summary>The tick box beside an amount owed.</summary>
    public const string InCredit = "in_credit";

    private string Text(string name) => form[name].ToString();

    private string Name()
    {
        var name = Text("name");
        // The API says so too, but only once everything here can be read.
        if (string.IsNullOrWhiteSpace(name)) errors.TryAdd("name", "Enter a name.");
        return name;
    }

    private (AccountKind Kind, BalanceSource Source) Kind()
    {
        if (!Enum.TryParse<AccountKind>(Text("kind"), out var kind) || !Enum.IsDefined(kind) || kind == AccountKind.Unspecified)
        {
            errors.TryAdd("kind", "Choose what the account is.");
            return (AccountKind.Unspecified, BalanceSource.Unspecified);
        }

        // The question shows only for loans: an answer left over from one doesn't count for anything else.
        var sources = kind.Sources();
        return (kind, sources.Count == 1 ? sources[0] : Enum.TryParse<BalanceSource>(Text("source"), out var source) ? source : BalanceSource.Unspecified);
    }

    /// <summary>What was wrong with what has been read so far, by input name.</summary>
    public IReadOnlyDictionary<string, string> Errors => errors;

    /// <summary>Who owns it, as OwnersField asks.</summary>
    public IEnumerable<AccountOwner> Owners()
    {
        var choice = Text("owners");
        var people = form.Keys.Where(k => k.StartsWith("share_", StringComparison.Ordinal)).Select(k => k["share_".Length..]).ToList();
        if (choice.Length == 0) return [];
        if (choice == EqualShares) return people.Select(p => new AccountOwner { PersonId = p, BasisPoints = OwnershipShares.Whole / people.Count });
        if (choice != OtherShares) return [new AccountOwner { PersonId = choice, BasisPoints = OwnershipShares.Whole }];

        var owners = new List<AccountOwner>();
        foreach (var person in people)
        {
            var text = Text(ShareName(person)).Trim().TrimEnd('%');
            if (text.Length == 0) continue;
            // Hundredths of a percent are to a percentage as cents are to dollars.
            if (text.Contains('$', StringComparison.Ordinal) || !MoneyText.TryParse(text, out var share) || share is < 0 or > OwnershipShares.Whole)
            {
                errors.TryAdd(ShareName(person), "Enter a percentage from 0 to 100, such as 33.33.");
            }
            else if (share > 0)
            {
                owners.Add(new AccountOwner { PersonId = person, BasisPoints = (int)share });
            }
        }

        var total = owners.Sum(o => o.BasisPoints);
        if (!errors.Keys.Any(k => k.StartsWith("share_", StringComparison.Ordinal)) && total != OwnershipShares.Whole)
        {
            errors.TryAdd("owners", $"The shares add up to {AccountText.Percent(total)}%. They must total 100%.");
        }

        return owners;
    }
}
