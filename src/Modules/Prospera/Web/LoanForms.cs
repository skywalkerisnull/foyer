using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>Adding a loan, and from its account page a change to its rate or to the account that pays it.</summary>
internal static class LoanForms
{
    private const string AccountPage = "/prospera/accounts/{id:guid}";

    /// <summary>The part of an account's page with its terms, where an offer is once it is dismissed.</summary>
    public const string TermsPart = "forecast";

    /// <summary>The lines of an offer that are ticked.</summary>
    private static IEnumerable<int> Ticked(IFormCollection form) =>
        form["lines"].Select(l => int.TryParse(l, NumberStyles.None, CultureInfo.InvariantCulture, out var line) ? line : 0).Where(l => l > 0);

    public static void MapLoanForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/loans/add", "/prospera/loans/new", async (HttpContext context, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new LoanInput(context.Request.Form);
            var request = typed.Read();
            try
            {
                var account = await api.CreateLoanAsync(request, ct);
                return Results.Redirect($"/prospera/accounts/{account.Id}?added={(typed.Purpose == "investment" ? "investment" : "loan")}");
            }
            catch (ApiValidationException e)
            {
                throw typed.BesideItsInput(e);
            }
        });

        app.MapForm("/prospera/accounts/{id:guid}/rate", AccountPage, async (HttpContext context, Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            var saved = await api.GetAccountTermsAsync(id.ToString(), ct);
            if (saved.TermsCase != AccountTerms.TermsOneofCase.Loan) throw new ApiNotFoundException();
            var typed = new RateFields(context.Request.Form);
            var rate = typed.Rate("rate", "Enter the rate.");
            var from = typed.OptionalDay("rate_from");
            if (typed.Text("rate_from").Length == 0) typed.Fields.Wrong("rate_from", "Enter the date it starts.");
            typed.Fields.ThrowIfWrong();

            var loan = saved.Loan.Clone();
            var rates = loan.Rates.Where(r => !r.From.Equals(from)).Append(new() { From = from, RateBp = rate }).OrderBy(r => r.From.ToDay()).ToList();
            loan.Rates.Clear();
            loan.Rates.Add(rates);
            var at = rates.FindIndex(r => r.From.Equals(from));
            try
            {
                await api.SetAccountTermsAsync(new() { AccountId = id.ToString(), Version = uint.TryParse(typed.Text("version"), out var version) ? version : 0, Loan = loan }, ct);
            }
            catch (ApiValidationException e)
            {
                throw Renamed(e, field => field == $"rates[{at}].rate_bp" || field == "rates" ? "rate" : field == $"rates[{at}].from" ? "rate_from" : field);
            }

            return Results.Redirect($"/prospera/accounts/{id}");
        });

        app.MapForm("/prospera/accounts/{id:guid}/bank-notes/use", AccountPage, async (Guid id, [FromForm] uint version, [FromForm] string? offer, IFormCollection form, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UseNotedTermsAsync(new() { AccountId = id.ToString(), Version = version, Offer = offer ?? "", Lines = { Ticked(form) } }, ct);
            return Results.Redirect($"/prospera/accounts/{id}?notes=used");
        });

        // Only asks: the page says what the ticked lines come to, there where they were ticked. Once dismissed, that is with the terms.
        app.MapForm("/prospera/accounts/{id:guid}/bank-notes/look", AccountPage, (Guid id, [FromForm] string? offer, [FromForm] string? at, IFormCollection form) =>
            Results.Redirect($"/prospera/accounts/{id}?offer={Uri.EscapeDataString(offer ?? "")}&lines={string.Join('.', Ticked(form))}#{(at == TermsPart ? TermsPart : "bank-notes")}"));

        app.MapForm("/prospera/accounts/{id:guid}/bank-notes/undo", AccountPage, async (Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.UndoNotedTermsAsync(new() { AccountId = id.ToString(), Version = version }, ct);
            return Results.Redirect($"/prospera/accounts/{id}?notes=undone");
        });

        app.MapForm("/prospera/accounts/{id:guid}/bank-notes/dismiss", AccountPage, async (Guid id, [FromForm] string? offer, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DismissNotedTermsAsync(new() { AccountId = id.ToString(), Offer = offer ?? "" }, ct);
            return Results.Redirect($"/prospera/accounts/{id}?notes=dismissed");
        });

        app.MapForm("/prospera/accounts/{id:guid}/paid-from", AccountPage, async (Guid id, [FromForm] uint version, [FromForm(Name = "paid_from_account_id")] string? paidFrom, ProsperaApiClient api, CancellationToken ct) =>
        {
            var saved = await api.GetAccountTermsAsync(id.ToString(), ct);
            if (saved.TermsCase != AccountTerms.TermsOneofCase.Loan) throw new ApiNotFoundException();
            var loan = saved.Loan.Clone();
            loan.PaidFromAccountId = paidFrom ?? "";
            await api.SetAccountTermsAsync(new() { AccountId = id.ToString(), Version = version, Loan = loan }, ct);
        });
    }

    internal static ApiValidationException Renamed(ApiValidationException refused, Func<string, string> named) =>
        new(refused.Message, refused.Fields.GroupBy(f => named(f.Key), f => f.Value).ToDictionary(f => f.Key, f => f.First()));
}

/// <summary>Reads the form of /loans/new. Its inputs are named after the API's fields.</summary>
internal sealed class LoanInput(IFormCollection form)
{
    public static readonly IReadOnlyList<(string Value, string Label)> Purposes =
        [("home", "Our home"), ("investment", "An investment property"), ("car", "A car"), ("other", "Something else")];

    public static AccountKind KindOf(string purpose) => purpose switch
    {
        "home" or "investment" => AccountKind.Mortgage,
        "car" => AccountKind.CarLoan,
        "other" => AccountKind.OtherLoan,
        _ => AccountKind.Unspecified,
    };

    private readonly RateFields typed = new(form);
    private readonly AccountFormReader account = new(form);
    private OffsetPeriods? asked;

    public string Purpose => typed.Text("purpose");

    public CreateLoanRequest Read()
    {
        var owedOn = typed.OptionalDay("owed_on");
        var kind = KindOf(Purpose);
        var request = new CreateLoanRequest
        {
            Name = typed.Text("name"),
            Institution = typed.Text("institution"),
            Kind = kind,
            Owners = { account.Owners() },
            OwedOn = owedOn,
            OwedCents = typed.Text("owed_cents").Length == 0 ? 0 : typed.Fields.PositiveCents("owed_cents", typed.Text("owed_cents"), orZero: true),
            MatchText = typed.Text("match_text"),
        };
        if (typed.Text("name").Length == 0) typed.Fields.Wrong("name", "Enter a name.");
        if (typed.Text("owed_cents").Length == 0) typed.Fields.Wrong("owed_cents", "Enter what is owed. It can be 0.");
        if (typed.Text("owed_on").Length == 0) typed.Fields.Wrong("owed_on", "Enter the date of this amount.");
        foreach (var (field, error) in account.Errors) typed.Fields.Wrong(field, error);

        var offsets = kind == AccountKind.Mortgage ? form["offset_account_ids"].OfType<string>().ToList() : [];
        var isFixed = typed.Text("rate_type") == "fixed";
        // With none of these, only the account is added.
        if (isFixed || offsets.Count > 0 || new[] { "rates", "set_repayment_cents", "first_repayment", "paid_from_account_id", "term_ends" }.Any(f => typed.Text(f).Length > 0))
        {
            var type = Enum.TryParse<RepaymentType>(typed.Text("repayment_type"), out var chosen) ? chosen : default;
            request.Terms = new()
            {
                // The one rate is from the day of the balance, and so counts for every day before it too.
                Rates = { new RateStep { From = owedOn, RateBp = typed.Rate("rates", "Enter the rate.") } },
                RepaymentType = type,
                InterestOnlyUntil = type == RepaymentType.InterestOnly ? typed.OptionalDay("interest_only_until") : null,
                TermEnds = typed.OptionalDay("term_ends"),
                RepaymentFrequency = Enum.TryParse<Frequency>(typed.Text("repayment_frequency"), out var often) ? often : default,
                FirstRepayment = typed.OptionalDay("first_repayment"),
                SetRepaymentCents = typed.OptionalCents("set_repayment_cents"),
                PaidFromAccountId = typed.Text("paid_from_account_id"),
                OffsetPeriods = asked = OffsetText.Read(typed, offsets, [], default),
                FixedUntil = isFixed ? typed.OptionalDay("fixed_until") : null,
            };
            if (isFixed && typed.Text("fixed_until").Length == 0) typed.Fields.Wrong("fixed_until", "Enter the date the fixed rate ends.");
        }

        typed.Fields.ThrowIfWrong();
        return request;
    }

    /// <summary>What the API says is wrong, by the name of the input it was typed in.</summary>
    public ApiValidationException BesideItsInput(ApiValidationException refused) => LoanForms.Renamed(refused, field => field switch
    {
        "kind" => "purpose",
        "rates[0].rate_bp" => "rates",
        "rates[0].from" => "owed_on",
        _ => OffsetText.Input(field, asked?.Periods, asked?.Periods.Count ?? 0),
    });
}
