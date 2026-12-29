using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>The forms that tell the forecast what it needs to know. One opened from the forecast goes back there for the next.</summary>
internal static class ForecastForms
{
    public const string AssumptionsPage = "/prospera/forecast/assumptions";
    private const string AccountPage = "/prospera/accounts/{id:guid}";

    public static void MapForecastForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/accounts/{id:guid}/terms", AccountPage, async (HttpContext context, Guid id, [FromForm] uint version, ProsperaApiClient api, HouseholdClock clock, CancellationToken ct) =>
        {
            var (account, saved) = (api.GetAccountAsync(id.ToString(), ct), api.GetAccountTermsAsync(id.ToString(), ct));
            await Task.WhenAll(account, saved);
            var typed = new TermsInput(context.Request.Form, clock.Today());
            var stored = await saved;
            // The form for a loan's first terms starts with the bank's rate and offsets. The rates before it and the offsets that are over are saved with them.
            if ((await account).IsLoan() && stored.TermsCase == AccountTerms.TermsOneofCase.None)
            {
                var noted = (await api.GetNotedTermsAsync(id.ToString(), ct)).Result;
                stored = new() { AccountId = stored.AccountId, Loan = new() { Rates = { noted.Rates }, OffsetPeriods = new() { Periods = { noted.Offsets } } } };
            }

            var asked = typed.Read((await account).Kind, stored, version);
            try
            {
                await api.SetAccountTermsAsync(asked, ct);
            }
            catch (ApiValidationException e)
            {
                throw typed.BesideItsInput(e);
            }

            return Done(context, $"/prospera/accounts/{id}#forecast");
        });

        app.MapForm("/prospera/accounts/{id:guid}/terms/remove", AccountPage, async (HttpContext context, Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.SetAccountTermsAsync(new() { AccountId = id.ToString(), Version = version }, ct);
            return Done(context, $"/prospera/accounts/{id}#forecast");
        });

        app.MapForm("/prospera/recurring/{id}/pay", RecurringForms.ItemPage, async (HttpContext context, string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new RateFields(context.Request.Form);
            var asked = new SetPayDetailRequest
            {
                ItemId = id,
                Version = version,
                GrossYearlyCents = typed.Fields.PositiveCents("gross_yearly_cents", typed.Text("gross_yearly_cents")),
                SacrificePerPayCents = typed.OptionalCents("sacrifice_per_pay_cents"),
                SuperAccountId = typed.Text("super_account_id"),
            };
            if (typed.Text("net_per_pay_cents").Length > 0) asked.NetPerPayCents = typed.Fields.PositiveCents("net_per_pay_cents", typed.Text("net_per_pay_cents"));
            typed.Fields.ThrowIfWrong();
            await api.SetPayDetailAsync(asked, ct);
            return Done(context, $"{RecurringForms.Item(id)}#pay");
        });

        app.MapForm("/prospera/recurring/{id}/pay/remove", RecurringForms.ItemPage, async (HttpContext context, string id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.ClearPayDetailAsync(id, version, ct);
            return Done(context, $"{RecurringForms.Item(id)}#pay");
        });

        app.MapForm("/prospera/accounts/{id:guid}/rental", AccountPage, async (HttpContext context, Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new RateFields(context.Request.Form);
            var asked = new SetRentalDetailRequest
            {
                AccountId = id.ToString(),
                Version = version,
                LoanAccountId = typed.Text("loan_account_id"),
                CapitalWorksYearlyCents = typed.OptionalCents("capital_works_yearly_cents"),
                LossesReduceOtherIncome = typed.Text("losses_reduce_other_income") != "false",
                ItemIds = { context.Request.Form["item_ids"].OfType<string>() },
            };
            typed.Fields.ThrowIfWrong();
            await api.SetRentalDetailAsync(asked, ct);
            return Done(context, $"/prospera/accounts/{id}#rental");
        });

        app.MapForm("/prospera/accounts/{id:guid}/rental/remove", AccountPage, async (HttpContext context, Guid id, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.ClearRentalDetailAsync(id.ToString(), version, ct);
            return Done(context, $"/prospera/accounts/{id}#rental");
        });

        // "Show each person": the choice goes in the address and in a cookie, with the years that were shown.
        app.MapForm("/prospera/forecast/people", "/prospera/forecast", (HttpContext context, [FromForm] string? people, ISettings settings, HomeChoices home) =>
        {
            ForecastSwitch.Save(context, ProsperaSettings.EachPerson, people == "1");
            return Results.Redirect(new ForecastAsk(ForecastAsk.YearsOf(context.Request.Query["years"], home), "")
            {
                EachPerson = people == "1", Show = ForecastAsk.ShowOf(context.Request, settings), OpensOn = settings.Get(ProsperaSettings.FirstGraph, context),
            }.Page);
        }, changes: false);

        // "Show the likely range", under the graph it is on.
        app.MapForm("/prospera/forecast/range", "/prospera/forecast", (HttpContext context, [FromForm] string? likely, ISettings settings, HomeChoices home) =>
        {
            ForecastSwitch.Save(context, ProsperaSettings.LikelyRange, likely == "1");
            return Results.Redirect(new ForecastAsk(ForecastAsk.YearsOf(context.Request.Query["years"], home), "")
            {
                EachPerson = context.Request.Query["people"].ToString() switch { "1" => true, "0" => false, _ => null },
                Show = ForecastAsk.ShowOf(context.Request, settings), OpensOn = settings.Get(ProsperaSettings.FirstGraph, context),
            }.Page + "#at-hand");
        }, changes: false);

        app.MapForm("/prospera/forecast/assumptions/change", AssumptionsPage, async (HttpContext context, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new RateFields(context.Request.Form);
            var asked = new Assumptions
            {
                Version = version,
                Years = typed.Number("years"),
                InflationBp = typed.Rate("inflation_bp"),
                WageGrowthBp = typed.Rate("wage_growth_bp"),
                PropertyGrowthBp = typed.Rate("property_growth_bp"),
                SharesGrowthBp = typed.Rate("shares_growth_bp"),
                SuperGrowthBp = typed.Rate("super_growth_bp"),
                VehicleGrowthBp = typed.Rate("vehicle_growth_bp"),
                SettlementMonth = typed.Number("settlement_month"),
                SettlementDay = typed.Number("settlement_day"),
            };
            typed.Fields.ThrowIfWrong();
            await api.SetAssumptionsAsync(asked, ct);
        });

        app.MapForm("/prospera/forecast/assumptions/reset", AssumptionsPage, ([FromForm] uint version, ProsperaApiClient api, CancellationToken ct) => (Task)api.ResetAssumptionsAsync(version, ct));

        app.MapForm("/prospera/forecast/assumptions/people/{personId}/deductions", AssumptionsPage, async (HttpContext context, string personId, [FromForm] uint version,
            [FromForm(Name = "other_deductions_yearly_cents")] string? deductions, ProsperaApiClient api, CancellationToken ct) =>
        {
            var typed = new TypedFields();
            var cents = string.IsNullOrWhiteSpace(deductions) ? 0 : typed.PositiveCents("other_deductions_yearly_cents", deductions, orZero: true);
            typed.ThrowIfWrong();
            await api.SetPersonTaxAsync(new() { PersonId = personId, Version = version, OtherDeductionsYearlyCents = cents }, ct);
        });
    }

    /// <summary>What a link from the forecast adds to an address, so that its form is open and comes back afterwards.</summary>
    public const string FromForecast = "from=forecast";

    public static bool IsFromForecast(HttpRequest request) => request.Query["from"] == "forecast" && AppPages.Exists("/prospera/forecast");

    /// <summary>Details the API has, or null when it has none.</summary>
    public static async Task<T?> OrNoneAsync<T>(Task<T> details) where T : class
    {
        try
        {
            return await details;
        }
        catch (ApiNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Back to the forecast when that asked for it, with the graph and years that its link brought along.</summary>
    private static IResult Done(HttpContext context, string otherwise) =>
        Results.Redirect(IsFromForecast(context.Request) ? $"/prospera/forecast{QueryString.Create(context.Request.Query.Where(q => q.Key != "from"))}#next" : otherwise);
}

/// <summary>Reads percentages and whole numbers.</summary>
internal sealed class RateFields(IFormCollection form)
{
    public TypedFields Fields { get; } = new();

    public string Text(string field) => form[field].ToString().Trim();

    /// <summary>A yearly rate in basis points. The API says when it is out of range.</summary>
    public int Rate(string field, string missing = "Enter a rate. It can be 0.")
    {
        if (Text(field).Length == 0) Fields.Wrong(field, missing);
        else if (!RateText.TryParse(Text(field), out var rate)) Fields.Wrong(field, "Enter a percentage with up to two decimals, such as 5.84.");
        else return rate;
        return 0;
    }

    /// <summary>A whole number; 0 when it is empty.</summary>
    public int Number(string field)
    {
        if (Text(field).Length == 0) return 0;
        if (int.TryParse(Text(field), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return number;
        Fields.Wrong(field, "Enter a whole number.");
        return 0;
    }

    /// <summary>An amount; 0 when it is empty.</summary>
    public long OptionalCents(string field) => Text(field).Length == 0 ? 0 : Fields.PositiveCents(field, Text(field), orZero: true);

    public Google.Type.Date? OptionalDay(string field) => Text(field).Length == 0 ? null : Fields.Day(field, Text(field));
}

/// <summary>Reads an account's terms, as TermsPanel asks for them.</summary>
internal sealed class TermsInput(IFormCollection form, DateOnly today)
{
    private readonly RateFields typed = new(form);

    /// <summary>The input names of each rate sent, in order.</summary>
    private readonly List<(string Rate, string From)> sent = [];

    /// <summary>The offsets sent, the ticked ones first.</summary>
    private OffsetPeriods? offsets;

    /// <summary>The input names of a rate that starts later; the first is 0.</summary>
    public static (string Rate, string From) Later(int index) => ($"later_rate_{index}", $"later_from_{index}");

    public SetAccountTermsRequest Read(AccountKind kind, AccountTerms saved, uint version)
    {
        var request = new SetAccountTermsRequest { AccountId = saved.AccountId, Version = version };
        switch (kind.Terms())
        {
            case TermsKind.Loan: request.Loan = Loan(saved.Loan ?? new()); break;
            case TermsKind.Savings: request.Savings = Savings(saved.Savings?.Rates ?? []); break;
            case TermsKind.Card: request.Card = Card(); break;
            case TermsKind.Growth: request.Growth = Growth(kind); break;
            default: throw new ApiNotFoundException();
        }

        typed.Fields.ThrowIfWrong();
        return request;
    }

    /// <summary>What the API says is wrong with a rate or an offset, by its place in the list, by the name of the input it was typed in.</summary>
    public ApiValidationException BesideItsInput(ApiValidationException refused)
    {
        var names = sent.Index().SelectMany(s => new[] { ($"rates[{s.Index}].rate_bp", s.Item.Rate), ($"rates[{s.Index}].from", s.Item.From) }).ToDictionary(n => n.Item1, n => n.Item2);
        return new(refused.Message, refused.Fields.GroupBy(f => names.GetValueOrDefault(f.Key) ?? OffsetText.Input(f.Key, offsets?.Periods, form["offset_account_ids"].Distinct().Count()), f => f.Value).ToDictionary(f => f.Key, f => f.First()));
    }

    private LoanTerms Loan(LoanTerms saved) => new()
    {
        Rates = { Rates(saved.Rates) },
        RepaymentType = Choice<RepaymentType>("repayment_type"),
        InterestOnlyUntil = Choice<RepaymentType>("repayment_type") == RepaymentType.InterestOnly ? typed.OptionalDay("interest_only_until") : null,
        TermEnds = typed.OptionalDay("term_ends"),
        RepaymentFrequency = Choice<Frequency>("repayment_frequency"),
        FirstRepayment = typed.OptionalDay("first_repayment"),
        SetRepaymentCents = typed.OptionalCents("set_repayment_cents"),
        PaidFromAccountId = typed.Text("paid_from_account_id"),
        OffsetPeriods = offsets = OffsetText.Read(typed, form["offset_account_ids"], saved.OffsetPeriods?.Periods ?? [], today),
        ChargeDay = typed.Number("charge_day"),
        FixedUntil = typed.OptionalDay("fixed_until"),
    };

    private SavingsTerms Savings(IReadOnlyList<RateStep> saved) => new()
    {
        Rates = { Rates(saved) },
        BonusBp = typed.Text("bonus_bp").Length == 0 ? 0 : typed.Rate("bonus_bp"),
        BonusRule = Choice<BonusRule>("bonus_rule"),
    };

    private CardTerms Card()
    {
        var inFull = typed.Text("paid_in_full") != "false";
        return new()
        {
            // It is only charged when the card isn't paid in full.
            RateBp = inFull && typed.Text("rate_bp").Length == 0 ? 0 : typed.Rate("rate_bp", "Enter the card's rate."),
            StatementDay = typed.Number("statement_day"),
            DueDay = typed.Number("due_day"),
            PaidInFull = inFull,
            SetPaymentCents = inFull ? 0 : typed.Fields.PositiveCents("set_payment_cents", typed.Text("set_payment_cents")),
            PaidFromAccountId = typed.Text("paid_from_account_id"),
        };
    }

    private GrowthTerms Growth(AccountKind kind) => new()
    {
        YearlyRateBp = typed.Rate("yearly_rate_bp", "Enter the change in a year. Use a minus for something that loses value."),
        IncomeYieldBp = kind != AccountKind.Shares || typed.Text("income_yield_bp").Length == 0 ? 0 : typed.Rate("income_yield_bp"),
        IncomePaidToAccountId = kind == AccountKind.Shares ? typed.Text("income_paid_to_account_id") : "",
    };

    /// <summary>The rate now, those from later dates, and those from before now as they were.</summary>
    private IEnumerable<RateStep> Rates(IReadOnlyList<RateStep> saved)
    {
        var now = RateText.On(saved, today);
        var steps = new List<RateStep>(now is null ? [] : saved.Where(r => r.From.ToDay() < now.From.ToDay()));
        steps.Add(new() { From = now?.From ?? today.ToProto(), RateBp = typed.Rate("rates", "Enter the rate.") });
        // Those that are over have no input of their own.
        sent.AddRange(steps.Select(_ => ("rates", "rates")));
        for (var i = 0; form.ContainsKey(Later(i).Rate); i++)
        {
            var (rate, from) = Later(i);
            if (typed.Text(rate).Length + typed.Text(from).Length == 0) continue;
            steps.Add(new() { RateBp = typed.Rate(rate, "Enter the rate it changes to."), From = typed.Fields.Day(from, typed.Text(from)) });
            sent.Add((rate, from));
        }

        return steps;
    }

    /// <summary>Unspecified when nothing is chosen, which the API has words for.</summary>
    private T Choice<T>(string field) where T : struct, Enum => Enum.TryParse<T>(typed.Text(field), out var choice) ? choice : default;
}
