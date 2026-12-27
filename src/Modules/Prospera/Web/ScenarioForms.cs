using Microsoft.AspNetCore.Mvc;
using Prospera.Contracts.V1;

namespace Prospera.Server.Web;

/// <summary>The forms of the What if pages. A change's kind is in its form, and its fields are named after the API's.</summary>
internal static class ScenarioForms
{
    public const string Page = "/prospera/whatif";
    public const string StartPage = "/prospera/whatif/new";
    public const string ScenarioPage = "/prospera/whatif/{id:guid}";
    /// <summary>The name of a scenario being started, whose first change may have a name too.</summary>
    public const string NameField = "scenario_name";

    public static void MapScenarioForms(this IEndpointRouteBuilder app)
    {
        app.MapForm("/prospera/whatif/add", Page, async ([FromForm] string? name, [FromForm] string? note, ProsperaApiClient api, CancellationToken ct) =>
            Results.Redirect(Url((await api.CreateScenarioAsync(new() { Name = name ?? "", Note = note ?? "" }, ct)).Id)));

        app.MapForm("/prospera/whatif/new/add", StartPage, async (HttpContext context, [FromForm] string kind, [FromForm(Name = NameField)] string? name, ProsperaApiClient api, CancellationToken ct) =>
        {
            var change = new ScenarioInput(context.Request.Form).Read(kind);
            Scenario scenario;
            try
            {
                scenario = await api.CreateScenarioAsync(new() { Name = name ?? "" }, ct);
            }
            catch (ApiValidationException ex) when (ex.Fields.TryGetValue("name", out var error))
            {
                throw new ApiValidationException(ex.Message, new Dictionary<string, string> { [NameField] = error });
            }

            try
            {
                await api.AddChangeAsync(new() { ScenarioId = scenario.Id, Change = change }, ct);
            }
            catch
            {
                // Nothing was saved, as the page then says. The request may be over, but this still has to be done.
                await api.DeleteScenarioAsync(scenario.Id, CancellationToken.None);
                throw;
            }

            return Results.Redirect(Url(scenario.Id));
        });

        app.MapForm("/prospera/whatif/{id:guid}/rename", ScenarioPage, (Guid id, [FromForm] uint version, [FromForm] string? name, [FromForm] string? note, ProsperaApiClient api, CancellationToken ct) =>
            (Task)api.UpdateScenarioAsync(new() { Id = id.ToString(), Version = version, Name = name ?? "", Note = note ?? "" }, ct));

        app.MapForm("/prospera/whatif/{id:guid}/copy", ScenarioPage, async (HttpContext context, Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            var copy = Url((await api.CopyScenarioAsync(new() { Id = id.ToString() }, ct)).Id);
            if (!context.Request.IsHtmx()) return Results.Redirect(copy);
            // htmx follows a redirect without changing the address, which would stay the original's.
            context.Response.GoTo(copy);
            return Results.Ok();
        });

        app.MapForm("/prospera/whatif/{id:guid}/delete", ScenarioPage, async (Guid id, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.DeleteScenarioAsync(id.ToString(), ct);
            return Results.Redirect(Page);
        });

        app.MapForm("/prospera/whatif/{id:guid}/changes/add", ScenarioPage, async (HttpContext context, Guid id, [FromForm] string kind, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.AddChangeAsync(new() { ScenarioId = id.ToString(), Change = new ScenarioInput(context.Request.Form).Read(kind) }, ct);
            return Done(context, id);
        });

        app.MapForm("/prospera/whatif/{id:guid}/changes/{change:guid}/save", ScenarioPage, async (HttpContext context, Guid id, Guid change, [FromForm] string kind, [FromForm] uint version, ProsperaApiClient api, CancellationToken ct) =>
        {
            var asked = new ScenarioInput(context.Request.Form).Read(kind);
            asked.Version = version;
            await api.UpdateChangeAsync(new() { ScenarioId = id.ToString(), Id = change.ToString(), Change = asked }, ct);
            return Done(context, id);
        });

        app.MapForm("/prospera/whatif/{id:guid}/changes/{change:guid}/remove", ScenarioPage, async (HttpContext context, Guid id, Guid change, ProsperaApiClient api, CancellationToken ct) =>
        {
            await api.RemoveChangeAsync(id.ToString(), change.ToString(), ct);
            return Done(context, id);
        });

        foreach (var (way, by) in new[] { ("up", -1), ("down", 1) })
        {
            app.MapForm($"/prospera/whatif/{{id:guid}}/changes/{{change:guid}}/{way}", ScenarioPage, async (HttpContext context, Guid id, Guid change, ProsperaApiClient api, CancellationToken ct) =>
            {
                var changes = (await api.GetScenarioAsync(id.ToString(), ct)).Changes;
                var at = changes.ToList().FindIndex(c => c.Id == change.ToString());
                if (at < 0) throw new ApiNotFoundException();
                if (at + by >= 0 && at + by < changes.Count) await api.MoveChangeAsync(new() { ScenarioId = id.ToString(), Id = change.ToString(), Position = at + by + 1 }, ct);
                return Done(context, id);
            });
        }
    }

    /// <summary>A scenario's page, with anything else it is told. Empty values are left out.</summary>
    public static string Url(string id, int years = 0, params (string Name, string Value)[] told) =>
        Page + "/" + id + Query([("years", years == 0 ? "" : $"{years}"), .. told]);

    public static string Query(params IEnumerable<(string Name, string Value)> told)
    {
        var given = told.Where(t => t.Value.Length > 0).Select(t => $"{t.Name}={Uri.EscapeDataString(t.Value)}").ToList();
        return given.Count == 0 ? "" : "?" + string.Join('&', given);
    }

    /// <summary>The years in an address; 0 for as many as the assumptions say.</summary>
    public static int PeriodOf(string? years) => int.TryParse(years, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && ForecastAsk.Periods.Contains(number) ? number : 0;

    /// <summary>The page over the period and with the graph it had, without what its panel's address says besides.</summary>
    private static IResult Done(HttpContext context, Guid id) =>
        Results.Redirect(LocalUrl.Safe(Url(id.ToString(), PeriodOf(context.Request.Query["years"]), ("show", context.Request.Query["show"].ToString()))));
}

/// <summary>Reads a change, as ScenarioFields asks for it.</summary>
internal sealed class ScenarioInput(IFormCollection form)
{
    private const int Whole = 10_000;
    private readonly RateFields typed = new(form);

    public ScenarioChange Read(string kind)
    {
        var change = kind switch
        {
            "rates" => new ScenarioChange { ShiftRates = new() { Scope = Choice<RateScope>("scope"), From = Day("from"), DeltaBp = Way("direction", "down") * Size("delta_bp", "Enter how far rates move, such as 0.5.") } },
            "rate" => new() { SetRate = new() { AccountId = Text("account_id"), From = Day("from"), RateBp = typed.Rate("rate_bp") } },
            "repayment" => new() { SetRepayment = new() { LoanId = Text("loan_id"), From = Day("from"), RepaymentCents = typed.Fields.PositiveCents("repayment_cents", Text("repayment_cents")), Frequency = Choice<Frequency>("frequency") } },
            "interest-only" => new() { SetRepaymentType = new() { LoanId = Text("loan_id"), From = Day("from"), RepaymentType = Choice<RepaymentType>("repayment_type"), InterestOnlyUntil = Choice<RepaymentType>("repayment_type") == RepaymentType.InterestOnly ? typed.OptionalDay("interest_only_until") : null } },
            "refinance" => new()
            {
                Refinance = new() { LoanId = Text("loan_id"), On = Day("on"), RateBp = typed.Rate("rate_bp"), TermEnds = Day("term_ends"), CostsCents = typed.OptionalCents("costs_cents"), CostsFromAccountId = Text("costs_from_account_id") },
            },
            "one-off" => new() { OneOff = new() { On = Day("on"), Name = Text("name"), AmountCents = Amount("amount_cents"), FromAccountId = Text("from_account_id"), ToAccountId = Text("to_account_id") } },
            "pay" or "leave" => new() { ChangePay = Pay() },
            "new-pay" => new() { AddPay = NewPay() },
            "spending" => new() { ChangeSpending = Spending() },
            "new-item" => new()
            {
                AddFlow = new()
                {
                    Name = Text("name"), Kind = Choice<RecurringKind>("flow_kind"), AccountId = Text("account_id"), ToAccountId = Choice<RecurringKind>("flow_kind") == RecurringKind.Transfer ? Text("to_account_id") : "",
                    AmountCents = Amount("amount_cents"), Frequency = Choice<Frequency>("frequency"), First = Day("first"), Last = typed.OptionalDay("last"), Indexation = Choice<Indexation>("indexation"),
                    OwnRateBp = Choice<Indexation>("indexation") == Indexation.Own ? typed.Rate("own_rate_bp") : 0, Taxable = Text("taxable") == "true",
                },
            },
            "item" => new() { ChangeFlow = Item() },
            "end-item" => new() { EndFlow = new() { FlowId = Text("flow_id"), On = Day("on") } },
            "car" => new()
            {
                BuyCar = new()
                {
                    On = Day("on"), Name = Text("name"), PriceCents = Amount("price_cents"), DepositCents = typed.OptionalCents("deposit_cents"), DepositFromAccountId = Text("deposit_from_account_id"), RateBp = typed.Rate("rate_bp"),
                    Months = typed.Number("months"), Frequency = Choice<Frequency>("frequency"), PaidFromAccountId = Text("paid_from_account_id"), DepreciationBp = typed.Rate("depreciation_bp"), Owners = { Owners() },
                },
            },
            "property" => new() { BuyProperty = Property() },
            "assumption" => new() { SetAssumption = new() { Assumption = Choice<AssumptionKey>("assumption"), ValueBp = typed.Rate("value_bp") } },
            _ => throw new ApiNotFoundException(),
        };
        typed.Fields.ThrowIfWrong();
        return change;
    }

    private ChangePayChange Pay()
    {
        var pay = new ChangePayChange { PayId = Text("pay_id"), From = Day("from"), To = typed.OptionalDay("to") };
        if (Text("gross_yearly_cents").Length > 0) pay.GrossYearlyCents = Amount("gross_yearly_cents");
        if (Text("percent_bp").Length > 0) pay.PercentBp = typed.Rate("percent_bp");
        return pay;
    }

    private AddPayChange NewPay()
    {
        var pay = new AddPayChange
        {
            Name = Text("name"), PersonId = Text("person_id"), AccountId = Text("account_id"), GrossYearlyCents = Amount("gross_yearly_cents"), Frequency = Choice<Frequency>("frequency"), First = Day("first"),
            Last = typed.OptionalDay("last"), SacrificePerPayCents = typed.OptionalCents("sacrifice_per_pay_cents"), SuperAccountId = Text("super_account_id"),
        };
        if (Text("net_per_pay_cents").Length > 0) pay.NetPerPayCents = Amount("net_per_pay_cents");
        return pay;
    }

    private ChangeSpendingChange Spending()
    {
        var spending = new ChangeSpendingChange { SpendingId = Text("spending_id"), From = Day("from"), To = typed.OptionalDay("to") };
        var (cents, percent) = NewAmount("weekly_cents");
        if (cents is { } weekly) spending.WeeklyCents = weekly;
        if (percent is { } of) spending.PercentBp = of;
        return spending;
    }

    private ChangeFlowChange Item()
    {
        var item = new ChangeFlowChange { FlowId = Text("flow_id"), From = Day("from") };
        var (cents, percent) = NewAmount("amount_cents");
        if (cents is { } amount) item.AmountCents = amount;
        if (percent is { } of) item.PercentBp = of;
        return item;
    }

    private BuyPropertyChange Property()
    {
        var let = Text("investment") == "true";
        return new()
        {
            On = Day("on"), Name = Text("name"), PriceCents = Amount("price_cents"), DepositCents = typed.OptionalCents("deposit_cents"), DepositFromAccountId = Text("deposit_from_account_id"), CostsCents = typed.OptionalCents("costs_cents"),
            RateBp = typed.Rate("rate_bp"), Years = typed.Number("years"), RepaymentType = Choice<RepaymentType>("repayment_type"), InterestOnlyYears = Choice<RepaymentType>("repayment_type") == RepaymentType.InterestOnly ? typed.Number("interest_only_years") : 0,
            PaidFromAccountId = Text("paid_from_account_id"), GrowthBp = typed.Rate("growth_bp"), YearlyCostsCents = typed.OptionalCents("yearly_costs_cents"), Investment = let,
            WeeklyRentCents = let ? typed.OptionalCents("weekly_rent_cents") : 0, CapitalWorksYearlyCents = let ? typed.OptionalCents("capital_works_yearly_cents") : 0, NewBuild = let && Text("new_build") == "true", Owners = { Owners() },
        };
    }

    /// <summary>A new amount, or how much more or less than the old one, which the API takes as what is left of it.</summary>
    private (long? Cents, int? PercentBp) NewAmount(string field)
    {
        var (amount, percent) = (Text(field), Text("percent_bp"));
        if (amount.Length > 0 == percent.Length > 0) typed.Fields.Wrong(field, "Enter a percentage or a new amount, not both.");
        if (amount.Length > 0) return (typed.Fields.PositiveCents(field, amount, orZero: true), null);
        var size = percent.Length == 0 ? 0 : Size("percent_bp", "Enter how much, such as 10.");
        var left = Whole + Way("direction", "less") * size;
        if (left < 0) typed.Fields.Wrong("percent_bp", "It can't go down by more than 100%.");
        return (null, left);
    }

    /// <summary>A percentage without a sign: which way it goes is chosen beside it.</summary>
    private int Size(string field, string missing)
    {
        var size = typed.Rate(field, missing);
        if (size < 0) typed.Fields.Wrong(field, "Leave out the minus sign, and choose which way it goes.");
        return size;
    }

    private int Way(string field, string down) => Text(field) == down ? -1 : 1;

    private IEnumerable<AccountOwner> Owners()
    {
        var reader = new AccountFormReader(form);
        var owners = reader.Owners().ToList();
        foreach (var (field, error) in reader.Errors) typed.Fields.Wrong(field, error);
        return owners;
    }

    private string Text(string field) => typed.Text(field);
    private long Amount(string field) => typed.Fields.PositiveCents(field, Text(field));
    private Google.Type.Date? Day(string field) => typed.Fields.Day(field, Text(field));
    private T Choice<T>(string field) where T : struct, Enum => Enum.TryParse<T>(Text(field), out var choice) ? choice : default;
}
