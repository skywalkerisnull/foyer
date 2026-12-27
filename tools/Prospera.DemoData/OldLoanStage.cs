using System.Net;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// A loan that was repaid in the household's first year, for the interest check to look at. No other account of theirs is touched: it was
/// repaid from an account elsewhere that Prospera never had, so only the loan's side is there.
/// </summary>
/// <param name="Mistakes">What the bank got wrong.</param>
/// <param name="Offset">An account that became its offset part-way, with the same in it until the loan was repaid.</param>
internal sealed record OldLoan(string Name, string Bank, AccountKind Kind, string FileName, long Borrowed, LoanTerms Terms, DateOnly Start,
    IReadOnlyList<(DateOnly Date, long Cents, string Description)> Rows, IReadOnlyList<(DateOnly Date, long Cents)> Mistakes, OldOffset? Offset)
{
    public const string CarName = "Old car loan";
    public const string RenovationName = "Old renovation loan";
    public const string Interest = "INTEREST CHARGED";
    private const string Repayment = "DIRECT DEBIT FROM ACCOUNT ELSEWHERE";

    public DateOnly ClosedOn => Start.AddMonths(12);

    /// <summary>
    /// Two mistakes: the fourth charge is still at the rate that had been cut, and the ninth is out for no reason. $1,000 is repaid on
    /// each 15th.
    /// </summary>
    public static OldLoan Car(DateOnly start) =>
        From(CarName, AccountKind.CarLoan, "old-car-loan.csv", 12_000_00, 1_000_00, new([new(start, 899), new(start.AddMonths(3), 799)], start.AddYears(4)), start, null, lateRate: 4, odd: (9, 4_35));

    /// <summary>Every charge is right, but only if its offset counts from the 14th of the sixth month and not before.</summary>
    public static OldLoan Renovation(DateOnly start) =>
        From(RenovationName, AccountKind.OtherLoan, "old-renovation-loan.csv", 24_000_00, 1_500_00, new([new(start, 699)], start.AddYears(5)), start, new("Old savings", 6_000_00, start.AddMonths(5).AddDays(13)));

    /// <summary>Charged on each 1st by the forecast's rule. What is left is repaid with the last interest.</summary>
    private static OldLoan From(string name, AccountKind kind, string file, long borrowed, long monthly, LoanTerms terms, DateOnly start, OldOffset? offset, int lateRate = 0, (int Month, long Cents) odd = default)
    {
        var owed = borrowed;
        var (rows, mistakes) = (new List<(DateOnly, long, string)>(), new List<(DateOnly, long)>());
        for (var month = 1; month <= 12; month++)
        {
            var (from, on) = (start.AddMonths(month - 1), start.AddMonths(month));
            var (right, charged) = (new InterestMeter(), new InterestMeter());
            for (var day = from; day < on; day = day.AddDays(1))
            {
                if (day.Day == 15)
                {
                    rows.Add((day, monthly, Repayment));
                    owed -= monthly;
                }

                var bears = owed - (day >= offset?.From ? offset.Cents : 0);
                right.AccrueDay(bears, terms.RateOn(day));
                charged.AccrueDay(bears, month == lateRate ? terms.Rates[0].BasisPoints : terms.RateOn(day));
            }

            var (due, cents) = (right.Charge(), charged.Charge() + (month == odd.Month ? odd.Cents : 0));
            rows.Add((on, -cents, Interest));
            owed += cents;
            if (cents != due) mistakes.Add((on, cents - due));
        }

        rows.Add((start.AddMonths(12), owed, Repayment));
        return new(name, "Tidewater Finance", kind, file, borrowed, terms, start, rows, mistakes, offset);
    }
}

/// <param name="From">The first day it was the loan's offset.</param>
internal sealed record OldOffset(string Name, long Cents, DateOnly From);

/// <summary>Stage 6: an <see cref="OldLoan"/>, closed, with its offset. An account that has its name is left alone, whatever is in it.</summary>
internal sealed class OldLoanStage(Ready ready, TextWriter output, string name, Func<DateOnly, OldLoan> from)
{
    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    /// <summary>The steps that were finished. Empty when it was there already.</summary>
    public IReadOnlyList<string> Done => done;

    public string Name => name;

    /// <summary>Whether this server checks interest yet, by the days of each offset.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, [HomeLoan], ct);
        try
        {
            await api.GetAsync<CheckLoanInterestResponse>(CheckOf(accounts[HomeLoan]), ct);
            return (await api.GetAsync<AccountTerms>($"/prospera/v1/accounts/{accounts[HomeLoan].Id}/terms", ct)).Loan is not { OffsetPeriods: null };
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    private static string CheckOf(Account loan) => $"/prospera/v1/accounts/{loan.Id}/interestCheck";

    /// <returns>What the check doesn't find as it was meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var all = (await api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true", ct)).Accounts;
        if (all.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))) return [];
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, [HomeLoan], ct);
        // From the household's first day, so its history begins no earlier for it.
        var loan = from(HistoryStage.FromDate(accounts[HomeLoan].OpeningDate));
        if (loan.Start.Day != 1 || loan.ClosedOn > ready.Today) throw new RefusedException("The home loan's opening date isn't the one it was loaded with, so there is no first year to put it in.");

        Current = "adding its account";
        var account = await AccountAsync(loan.Name, loan.Kind, -loan.Borrowed);
        done.Add("its account");
        Account? offset = null;
        if (loan.Offset is { } once)
        {
            Current = "adding its offset account";
            offset = await AccountAsync(once.Name, AccountKind.Offset, once.Cents);
            await api.PostAsync<Transaction>("/prospera/v1/transactions", new CreateTransactionRequest
            {
                AccountId = offset.Id, Date = HistoryStage.ToDate(loan.ClosedOn), AmountCents = -once.Cents, Description = "WITHDRAWAL TO CLOSE", CategoryId = CategoryOf(Catalogue.OtherSpending) ?? "",
            }, ct);
            done.Add("its offset account");
        }

        Current = "importing its bank file";
        var started = await api.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = loan.FileName, Content = ByteString.CopyFrom(CsvFile.Write(loan.Bank, loan.Rows, -loan.Borrowed)) }, ct);
        var preview = await api.GetAsync<ImportPreview>($"/prospera/v1/imports/{started.Id}/preview", ct);
        if (preview.Counts.NewRows != loan.Rows.Count) throw new ApiException($"The preview of {loan.FileName} doesn't match the file.");
        await api.PostAsync<Import>($"/prospera/v1/imports/{started.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version }, ct);
        done.Add($"{loan.Rows.Count} transactions");

        // So that none waits to be sorted. A loan isn't in a budget, so no category is spent there.
        Current = "sorting its transactions";
        var rows = (await api.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={account.Id}", ct)).Transactions;
        await SortAsync(Catalogue.LoanInterest, rows.Where(t => t.AmountCents < 0));
        await SortAsync(Catalogue.OtherSpending, rows.Where(t => t.AmountCents > 0));

        Current = "entering its rates";
        var terms = loan.Terms;
        await api.PutAsync<AccountTerms>($"/prospera/v1/accounts/{account.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { terms.Rates.Select(r => new Contracts.V1.RateStep { From = HistoryStage.ToDate(r.From), RateBp = r.BasisPoints }) }, RepaymentType = RepaymentType.PrincipalAndInterest,
                TermEnds = HistoryStage.ToDate(terms.TermEnds), RepaymentFrequency = Frequency.Monthly, FirstRepayment = HistoryStage.ToDate(loan.Start.AddDays(14)), PaidFromAccountId = accounts[First].Id,
                OffsetPeriods = new() { Periods = { offset is null ? [] : [new OffsetPeriod { AccountId = offset.Id, From = HistoryStage.ToDate(loan.Offset!.From) }] } },
            },
        }, ct);
        done.Add("its rates");

        Current = "closing it";
        await CloseAsync(account);
        if (offset is not null) await CloseAsync(offset);
        done.Add("closed");

        Current = "checking its interest";
        var check = await api.GetAsync<CheckLoanInterestResponse>(CheckOf(account), ct);
        var found = check.Charges.Where(c => c.State == InterestChargeState.Out).Select(c => (Date: HistoryStage.FromDate(c.ChargedOn), Cents: c.DifferenceCents)).ToList();
        output.WriteLine($"  {name}, closed {loan.ClosedOn:yyyy-MM-dd}: {check.Charges.Count} interest charges, overcharged {Report.Money(check.OverchargedCents)} in all");
        foreach (var (date, cents) in found) output.WriteLine($"  Charged {date:yyyy-MM-dd}: {Report.Money(cents)} too much");
        return found.SequenceEqual(loan.Mistakes) && check.Charges.Count(c => c.State == InterestChargeState.Right) == 12 - loan.Mistakes.Count ? [] : [$"The interest check of \"{name}\" doesn't find what was put in it."];

        async Task SortAsync(DemoCategory wanted, IEnumerable<Transaction> transactions)
        {
            var category = CategoryOf(wanted);
            var ids = transactions.Where(t => category is not null && t.CategoryId != category).Select(t => t.Id).ToList();
            if (ids.Count > 0) await api.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { CategoryId = category, Ids = { ids } }, ct);
        }

        // Wherever it has been moved to. Without it, they are left for the person to sort.
        string? CategoryOf(DemoCategory wanted) => ready.Categories.FirstOrDefault(c => !c.Archived && c.Name == wanted.Name && c.Kind == wanted.Kind)?.Id;

        Task<Account> AccountAsync(string called, AccountKind kind, long opening) => api.PostAsync<Account>("/prospera/v1/accounts", new CreateAccountRequest
        {
            Name = called, Institution = loan.Bank, Kind = kind, Source = BalanceSource.Transactions, OpeningDate = HistoryStage.ToDate(loan.Start), OpeningBalanceCents = opening,
            Owners = { new AccountOwner { PersonId = accounts[First].Owners[0].PersonId, BasisPoints = 10000 } },
        }, ct);

        async Task CloseAsync(Account open)
        {
            open = await api.GetAsync<Account>($"/prospera/v1/accounts/{open.Id}", ct);
            await api.PostAsync<Account>($"/prospera/v1/accounts/{open.Id}:close", new CloseAccountRequest { Version = open.Version, ClosedOn = HistoryStage.ToDate(loan.ClosedOn) }, ct);
        }
    }
}
