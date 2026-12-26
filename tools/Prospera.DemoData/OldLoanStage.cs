using System.Net;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>
/// A car loan that was repaid in the household's first year, by a bank that made two mistakes for the interest check to find. No
/// other account is touched: it was repaid from an account elsewhere that Prospera never had, so only the loan's side is there.
/// </summary>
internal sealed record OldLoan(DateOnly Start, IReadOnlyList<(DateOnly Date, long Cents, string Description)> Rows, IReadOnlyList<(DateOnly Date, long Cents)> Mistakes)
{
    public const string Name = "Old car loan";
    public const string Bank = "Tidewater Finance";
    public const long Borrowed = 12_000_00;
    public const string Interest = "INTEREST CHARGED";
    private const string Repayment = "DIRECT DEBIT FROM ACCOUNT ELSEWHERE";
    private const long Monthly = 1_000_00;
    private const long OddCents = 4_35;

    public DateOnly ClosedOn => Start.AddMonths(12);

    public static LoanTerms Terms(DateOnly start) => new([new(start, 899), new(start.AddMonths(3), 799)], start.AddYears(4));

    /// <summary>
    /// Charged on each 1st by the forecast's rule, but for the fourth, still at the rate that had been cut, and the ninth, which is
    /// out for no reason. $1,000 is repaid on each 15th and the rest with the last interest.
    /// </summary>
    public static OldLoan From(DateOnly start)
    {
        var (terms, owed) = (Terms(start), Borrowed);
        var (rows, mistakes) = (new List<(DateOnly, long, string)>(), new List<(DateOnly, long)>());
        for (var month = 1; month <= 12; month++)
        {
            var (from, on) = (start.AddMonths(month - 1), start.AddMonths(month));
            var (right, charged) = (new InterestMeter(), new InterestMeter());
            for (var day = from; day < on; day = day.AddDays(1))
            {
                if (day.Day == 15)
                {
                    rows.Add((day, Monthly, Repayment));
                    owed -= Monthly;
                }

                right.AccrueDay(owed, terms.RateOn(day));
                charged.AccrueDay(owed, month == 4 ? terms.Rates[0].BasisPoints : terms.RateOn(day));
            }

            var (due, cents) = (right.Charge(), charged.Charge() + (month == 9 ? OddCents : 0));
            rows.Add((on, -cents, Interest));
            owed += cents;
            if (cents != due) mistakes.Add((on, cents - due));
        }

        rows.Add((start.AddMonths(12), owed, Repayment));
        return new(start, rows, mistakes);
    }
}

/// <summary>Stage 6: <see cref="OldLoan"/>, closed. An account that has its name is left alone, whatever is in it.</summary>
internal sealed class OldLoanStage(Ready ready, TextWriter output)
{
    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    /// <summary>The steps that were finished. Empty when it was there already.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server checks interest yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, [HomeLoan], ct);
        try
        {
            await api.GetAsync<CheckLoanInterestResponse>(CheckOf(accounts[HomeLoan]), ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    private static string CheckOf(Account loan) => $"/v1/accounts/{loan.Id}/interestCheck";

    /// <returns>What the check doesn't find as it was meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var all = (await api.GetAsync<ListAccountsResponse>("/v1/accounts?include_closed=true", ct)).Accounts;
        if (all.Any(a => string.Equals(a.Name, OldLoan.Name, StringComparison.OrdinalIgnoreCase))) return [];
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, [HomeLoan], ct);
        // From the household's first day, so its history begins no earlier for it.
        var loan = OldLoan.From(HistoryStage.FromDate(accounts[HomeLoan].OpeningDate));
        if (loan.Start.Day != 1 || loan.ClosedOn > ready.Today) throw new RefusedException("The home loan's opening date isn't the one it was loaded with, so there is no first year to put it in.");

        Current = "adding its account";
        var account = await api.PostAsync<Account>("/v1/accounts", new CreateAccountRequest
        {
            Name = OldLoan.Name, Institution = OldLoan.Bank, Kind = AccountKind.CarLoan, Source = BalanceSource.Transactions, OpeningDate = HistoryStage.ToDate(loan.Start), OpeningBalanceCents = -OldLoan.Borrowed,
            Owners = { new AccountOwner { PersonId = accounts[First].Owners[0].PersonId, BasisPoints = 10000 } },
        }, ct);
        done.Add("its account");

        Current = "importing its bank file";
        var started = await api.PostAsync<Import>("/v1/imports", new StartImportRequest { AccountId = account.Id, FileName = "old-car-loan.csv", Content = ByteString.CopyFrom(CsvFile.Write(OldLoan.Bank, loan.Rows, -OldLoan.Borrowed)) }, ct);
        var preview = await api.GetAsync<ImportPreview>($"/v1/imports/{started.Id}/preview", ct);
        if (preview.Counts.NewRows != loan.Rows.Count) throw new ApiException("The preview of old-car-loan.csv doesn't match the file.");
        await api.PostAsync<Import>($"/v1/imports/{started.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version }, ct);
        done.Add($"{loan.Rows.Count} transactions");

        // So that none waits to be sorted. A loan isn't in a budget, so no category is spent there.
        Current = "sorting its transactions";
        var rows = (await api.GetAsync<ListTransactionsResponse>($"/v1/transactions?account_id={account.Id}", ct)).Transactions;
        await SortAsync(Catalogue.LoanInterest, rows.Where(t => t.AmountCents < 0));
        await SortAsync(Catalogue.OtherSpending, rows.Where(t => t.AmountCents > 0));

        Current = "entering its rates";
        var terms = OldLoan.Terms(loan.Start);
        await api.PutAsync<AccountTerms>($"/v1/accounts/{account.Id}/terms", new SetAccountTermsRequest
        {
            Loan = new()
            {
                Rates = { terms.Rates.Select(r => new Contracts.V1.RateStep { From = HistoryStage.ToDate(r.From), RateBp = r.BasisPoints }) }, RepaymentType = RepaymentType.PrincipalAndInterest,
                TermEnds = HistoryStage.ToDate(terms.TermEnds), RepaymentFrequency = Frequency.Monthly, FirstRepayment = HistoryStage.ToDate(loan.Start.AddDays(14)), PaidFromAccountId = accounts[First].Id,
            },
        }, ct);
        done.Add("its rates");

        Current = "closing it";
        account = await api.GetAsync<Account>($"/v1/accounts/{account.Id}", ct);
        await api.PostAsync<Account>($"/v1/accounts/{account.Id}:close", new CloseAccountRequest { Version = account.Version, ClosedOn = HistoryStage.ToDate(loan.ClosedOn) }, ct);
        done.Add("closed");

        Current = "checking its interest";
        var check = await api.GetAsync<CheckLoanInterestResponse>(CheckOf(account), ct);
        var found = check.Charges.Where(c => c.State == InterestChargeState.Out).Select(c => (Date: HistoryStage.FromDate(c.ChargedOn), Cents: c.DifferenceCents)).ToList();
        output.WriteLine($"  {OldLoan.Name}, closed {loan.ClosedOn:yyyy-MM-dd}: {check.Charges.Count} interest charges, overcharged {Report.Money(check.OverchargedCents)} in all");
        foreach (var (date, cents) in found) output.WriteLine($"  Charged {date:yyyy-MM-dd}: {Report.Money(cents)} too much");
        return found.SequenceEqual(loan.Mistakes) && check.Charges.Count(c => c.State == InterestChargeState.Right) == 10 ? [] : [$"The interest check of \"{OldLoan.Name}\" doesn't find the two mistakes that are in it."];

        async Task SortAsync(DemoCategory wanted, IEnumerable<Transaction> transactions)
        {
            // Wherever it has been moved to. Without it, they are left for the person to sort.
            var category = ready.Categories.FirstOrDefault(c => !c.Archived && c.Name == wanted.Name && c.Kind == wanted.Kind);
            var ids = transactions.Where(t => category is not null && t.CategoryId != category.Id).Select(t => t.Id).ToList();
            if (ids.Count > 0) await api.PostAsync<CategoriseTransactionsResponse>("/v1/transactions:categorise", new CategoriseTransactionsRequest { CategoryId = category!.Id, Ids = { ids } }, ct);
        }
    }
}
