using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Excel;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Web;

/// <summary>
/// Excel files of what the pages show. A page's file is at /prospera/export and the rest of its own address, query included, and takes the same
/// sign-in as the page. Files are made in memory for each request, from what the API gives.
/// </summary>
internal static class ExportEndpoints
{
    public static void MapExports(this IEndpointRouteBuilder app)
    {
        app.MapExport("/prospera/export/transactions", "/prospera/transactions", "transactions", async (context, api, today, ct) =>
        {
            var filter = TransactionFilter.Of(context.Request.Query) with { PageToken = "" };
            var (names, all) = (ToldApart.LoadAsync(api, ct), api.ListAllTransactionsAsync(filter.ToRequest(), ct));
            await Task.WhenAll(names, all);
            var book = new Workbook();
            book.AddTransactions(await all, await names, filter, today);
            return book;
        });

        app.MapExport("/prospera/export/week", "/prospera/week", "budget", async (context, api, today, ct) =>
        {
            var budgets = await api.ListBudgetsAsync(ct);
            var at = BudgetAddress.Of(context.Request.Query, budgets, today, BudgetOpens.Of(context, budgets));
            var (names, envelopes, periodRead) = (ToldApart.LoadAsync(api, ct), GoalEnvelopes.LoadAsync(api, today, ct), PeriodAsync(api, at, ct));
            await Task.WhenAll(names, envelopes, periodRead);
            var period = await periodRead;
            at = at with { Budget = ToldApart.Of(at.Budget, await names) };
            var book = new Workbook();
            book.AddEnvelopes([(at, period)], await envelopes);
            if (at.IsMonth) book.AddWeeks([(at, period)]);
            book.AddPlanned([(at, period)]);
            return book;
        });

        app.MapExport("/prospera/export/settle", SharingText.Page, "settling-up", async (context, api, today, ct) =>
        {
            var (names, sharing) = (ToldApart.LoadAsync(api, ct), api.GetSharingAsync(ct));
            await Task.WhenAll(names, sharing);
            var book = new Workbook();
            book.AddSharing(await sharing, await names, today);
            return book;
        });

        app.MapExport("/prospera/export/forecast", "/prospera/forecast", "forecast", async (context, api, today, ct) =>
        {
            var names = await ToldApart.LoadAsync(api, ct);
            var ask = ForecastAsk.Of(context.Request, names, context.RequestServices.GetRequiredService<ISettings>(), context.RequestServices.GetRequiredService<HomeChoices>());
            var run = await api.RunForecastAsync(ask.ToRequest(names), ct);
            var book = new Workbook();
            book.AddForecast(run, names, ask.PersonId, await api.ListTaxTablesAsync(ct), OldAfter(context));
            return book;
        });

        app.MapExport("/prospera/export/goals", "/prospera/goals", "goals", async (context, api, today, ct) =>
        {
            var (names, goals) = (ToldApart.LoadAsync(api, ct), api.ListGoalProgressAsync(ct: ct));
            var envelopes = GoalEnvelopes.LoadAsync(api, today, ct);
            await Task.WhenAll(names, goals, envelopes);
            var book = new Workbook();
            book.AddGoals((await goals).Goals, await names, await envelopes, today);
            return book;
        });

        app.MapExport("/prospera/export/loans", "/prospera/loans", "loans", async (context, api, today, ct) =>
        {
            var names = await HouseholdNames.LoadAsync(api, ct);
            var loans = await LoanFigures.LoadAsync(api, [.. LoanFigures.InOrder(names.Accounts).Where(a => a.ClosedOn is null)], names.Accounts, ct);
            var book = new Workbook();
            book.AddLoans(loans, names, today);
            return book;
        });

        app.MapExport("/prospera/export/net-worth", "/prospera/net-worth", "net-worth", async (context, api, today, ct) =>
        {
            var range = context.Request.Query["range"].FirstOrDefault() switch { "5-years" => HistoryRange.FiveYears, "all" => HistoryRange.All, _ => HistoryRange.OneYear };
            var (names, points) = (ToldApart.LoadAsync(api, ct), api.GetNetWorthHistoryAsync(range, ct));
            await Task.WhenAll(names, points);
            var book = new Workbook();
            book.AddNetWorth(await points, await names, today);
            return book;
        });

        app.MapExport("/prospera/export/accounts", "/prospera/accounts", "accounts", async (context, api, today, ct) =>
        {
            var book = new Workbook();
            var at = AccountsAddress.Of(context, context.RequestServices.GetRequiredService<ISettings>());
            var (names, progress) = (ToldApart.LoadAsync(api, ct), at.By == AccountGrouping.Goals ? api.ListGoalProgressAsync(ct: ct) : Task.FromResult(new ListGoalProgressResponse()));
            await Task.WhenAll(names, progress);
            book.AddAccounts(await names, today, at, (await progress).Goals);
            return book;
        });

        app.MapExport("/prospera/export/accounts/{id:guid}/interest", "/prospera/accounts/{id:guid}/interest", "loan-interest", async (context, api, today, ct) =>
        {
            var id = $"{context.Request.RouteValues["id"]}";
            var check = await api.CheckLoanInterestAsync(id, ct);
            if (check.Block != InterestCheckBlock.Unspecified) throw new ApiPreconditionException(InterestText.Blocked(check.Block));
            var book = new Workbook();
            book.AddInterest(check, (await HouseholdNames.LoadAsync(api, ct)).AccountName, id, today);
            return book;
        });

        app.MapExport("/prospera/export/shares", "/prospera/shares", "shares", async (context, api, today, ct) =>
        {
            var (names, records) = (ToldApart.LoadAsync(api, ct), ShareRecords.LoadAsync(api, ShareText.PeriodOf(context.Request.Query["period"]), ct));
            await Task.WhenAll(names, records);
            var book = new Workbook();
            book.AddShares(await records, await names);
            return book;
        });

        app.MapExport("/prospera/export/everything", "/prospera/export", "everything", (context, api, today, ct) => EverythingAsync(api, today, OldAfter(context), ct));
    }

    private static int OldAfter(HttpContext context) => context.RequestServices.GetRequiredService<ISettings>().Get(ProsperaSettings.OldValuation);

    /// <param name="page">The page it is of, which shows what is wrong when the API refuses, such as a date in the filters.</param>
    private static void MapExport(this IEndpointRouteBuilder app, string address, string page, string name, Func<HttpContext, ProsperaApiClient, DateOnly, CancellationToken, Task<Workbook>> make) =>
        app.MapGet(ProsperaAddress.Within(address), async (HttpContext context, ProsperaApiClient api, HouseholdClock clock, ExportTurn turns, CancellationToken ct) =>
        {
            using var turn = await turns.TakeAsync(ct);
            if (turn is null)
            {
                // Foyer's error page says that it's busy, and leads back to this same address.
                context.Response.Headers.RetryAfter = "30";
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }

            try
            {
                var today = clock.Today();
                var book = await make(context, api, today, ct);
                return Results.File(book.ToStream(), Workbook.ContentType, $"prospera-{name}-{DayText.ForInput(today)}.xlsx");
            }
            catch (Exception ex) when (ex is ApiValidationException or ApiPreconditionException)
            {
                return Results.Redirect(FormPage.Of(context));
            }
        }).WithMetadata(new FormPageMetadata(page), new FreshAttribute(FreshFor.Copy)).AddEndpointFilter(LinkedPerson.RequireAsync);

    private static Task<BudgetPeriod> PeriodAsync(ProsperaApiClient api, BudgetAddress at, CancellationToken ct) =>
        api.GetBudgetPeriodAsync(new() { BudgetId = at.Budget.Id, View = at.View, Date = at.Date.ToProto() }, ct);

    private static async Task<Workbook> EverythingAsync(ProsperaApiClient api, DateOnly today, int oldAfter, CancellationToken ct)
    {
        var (namesRead, transactionsRead, itemsRead, pointsRead, goalsRead, budgetsRead) = (
            ToldApart.LoadAsync(api, ct), api.ListAllTransactionsAsync(new(), ct), api.ListRecurringItemsAsync(includeEnded: true, ct),
            api.GetNetWorthHistoryAsync(HistoryRange.All, ct), api.ListGoalProgressAsync(ct: ct), api.ListBudgetsAsync(ct));
        await Task.WhenAll(namesRead, transactionsRead, itemsRead, pointsRead, goalsRead, budgetsRead);
        var names = await namesRead;

        var values = new List<(Account, IReadOnlyList<RecordedValue>)>();
        foreach (var account in names.Accounts) values.Add((account, await api.ListValuesAsync(account.Id, ct)));
        var (weeks, months) = (new List<(BudgetAddress, BudgetPeriod)>(), new List<(BudgetAddress, BudgetPeriod)>());
        foreach (var budget in (await budgetsRead).Where(b => b.AccountIds.Count > 0))
        {
            var week = new BudgetAddress(ToldApart.Of(budget, names), BudgetView.Week, today, today, new(ProsperaSettings.Joint, BudgetView.Week));
            var month = week with { View = BudgetView.Month };
            weeks.Add((week, await PeriodAsync(api, week, ct)));
            months.Add((month, await PeriodAsync(api, month, ct)));
        }

        var loans = new List<(Account, CheckLoanInterestResponse)>();
        foreach (var loan in names.Accounts.Where(a => a.Kind.Terms() == TermsKind.Loan)) loans.Add((loan, await api.CheckLoanInterestAsync(loan.Id, ct)));

        RunForecastResponse? run = null;
        var refused = "There are no open accounts to look ahead from.";
        if (names.Accounts.Any(a => a.ClosedOn is null))
        {
            try
            {
                run = await api.RunForecastAsync(new(), ct);
            }
            catch (ApiPreconditionException ex)
            {
                refused = ex.Message;
            }
        }

        var envelopes = await GoalEnvelopes.LoadAsync(api, today, ct);
        var shares = await ShareRecords.LoadAsync(api, HoldingPeriod.All, ct);
        var book = new Workbook();
        var about = book.AddSheet("About", "Prospera, everything", [
            $"Exported on {DayText.Short(today)}.",
            "This file isn't protected. It holds all of the household's finances, and anyone who has it can read it.",
            "Keep it somewhere safe, and delete it when you're done.",
            .. (await transactionsRead).Complete ? Array.Empty<string>() : [ExportSheets.MayBeMissing],
            .. run is null ? [$"There is no forecast. {refused}"] : Array.Empty<string>(),
        ], new("Sheet"), new("Rows"));
        book.AddAccounts(names, today);
        book.AddValues(values);
        if (shares.All.Holdings.Count > 0) book.AddShares(shares, names);
        book.AddTransactions(await transactionsRead, names, new(), today);
        if (weeks.Count > 0)
        {
            book.AddEnvelopes(weeks, envelopes);
            book.AddEnvelopes(months, envelopes);
            book.AddWeeks(months);
            book.AddPlanned(months);
        }

        book.AddRecurring(await itemsRead, names);
        if (loans.Count > 0) book.AddInterestSummary(loans, names.AccountName);
        if (run is not null) book.AddForecast(run, names, "", await api.ListTaxTablesAsync(ct), oldAfter);
        book.AddGoals((await goalsRead).Goals, names, envelopes, today);
        book.AddNetWorth(await pointsRead, names, today);
        book.AddCategories(names.Categories);
        foreach (var sheet in book.Sheets.Skip(1)) about.AddRow(Cell.Text(sheet.Name), Cell.Number(sheet.RowCount));
        return book;
    }
}
