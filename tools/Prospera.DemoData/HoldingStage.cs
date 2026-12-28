using System.Net;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>One of the van's accounts.</summary>
internal sealed record VanAccount(string Name, string File, AccountKind Kind, long OpeningCents = 0);

/// <summary>A transaction on one of them. The two sides of a transfer share a number.</summary>
internal sealed record VanRow(VanAccount Account, DateOnly Date, long Cents, string Description, DemoCategory? Category = null, int Transfer = 0);

/// <summary>
/// Six months of weekend work with a van, for the money flow page: the pay lands in one account, goes to two holding accounts, and
/// from there to the van's loan and its bills. The van was then sold, so every account is empty and closed. Nothing here touches an
/// account that was there before: a household that is already loaded has its own transfers, budgets and forecast, and a holding
/// account put in the middle of those would change them.
/// </summary>
internal sealed record VanMoney(DateOnly Start, IReadOnlyList<VanRow> Rows)
{
    public const string Bank = "Tidewater Finance";
    public const int Months = 6;
    private const int BasisPoints = 899;
    public static readonly VanAccount Work = new("Van work", "van-work.csv", AccountKind.Savings);
    public static readonly VanAccount LoanHolding = new("Van loan holding", "van-loan-holding.csv", AccountKind.Savings);
    public static readonly VanAccount BillsHolding = new("Van bills holding", "van-bills-holding.csv", AccountKind.Savings);
    public static readonly VanAccount Loan = new("Van loan", "van-loan.csv", AccountKind.CarLoan, -7_200_00);
    public static readonly VanAccount[] All = [Work, LoanHolding, BillsHolding, Loan];

    public DateOnly ClosedOn => Start.AddMonths(Months).AddDays(-1);

    /// <summary>A month with everything in it: money that went round and came back, and a top-up that is still on its way at its end.</summary>
    public DateOnly BusiestMonth => Start.AddMonths(3);

    public static VanMoney From(DateOnly start)
    {
        var rows = new List<VanRow>();
        var transfers = 0;
        var interest = new InterestMeter();
        long Balance(VanAccount account) => account.OpeningCents + rows.Where(r => r.Account == account).Sum(r => r.Cents);
        void Post(VanAccount account, DateOnly on, long cents, string text, DemoCategory category)
        {
            if (cents != 0) rows.Add(new(account, on, cents, text, category));
        }

        void Move(VanAccount from, VanAccount to, DateOnly on, long cents, int daysToArrive = 0)
        {
            if (cents == 0) return;
            transfers++;
            rows.Add(new(from, on, -cents, $"TRANSFER TO {to.Name.ToUpperInvariant()}", Transfer: transfers));
            rows.Add(new(to, on.AddDays(daysToArrive), cents, $"TRANSFER FROM {from.Name.ToUpperInvariant()}", Transfer: transfers));
        }

        for (var month = 0; month < Months; month++)
        {
            DateOnly On(int day) => start.AddMonths(month).AddDays(day - 1);
            var last = month == Months - 1;
            var end = start.AddMonths(month + 1).AddDays(-1);
            Post(Work, On(6), 1_400_00, "HEAVE AND HO REMOVALS PAY", Catalogue.OtherIncome);
            Post(Work, On(20), 700_00, "HEAVE AND HO REMOVALS PAY", Catalogue.OtherIncome);
            Move(Work, LoanHolding, On(7), 1_250_00);
            // Its fourth month's leaves on the last day and arrives in the next.
            if (month == 3) Move(Work, BillsHolding, end, 420_00, daysToArrive: 2);
            else Move(Work, BillsHolding, On(21), 420_00);
            Post(Work, On(12), -120_00, "REDGUM FUEL", Catalogue.Fuel);
            Post(BillsHolding, On(22), -164_00, "UMBRELLA TREE VAN INSURANCE", Catalogue.Insurance);
            if (month == 3)
            {
                Post(BillsHolding, On(18), -560_00, "VEHICLE REGISTRATION", Catalogue.CarCosts);
                Move(Work, LoanHolding, On(9), 200_00);
                Move(LoanHolding, Work, On(16), 200_00);
            }

            // From one charge to the next, the repayment on the 15th in it.
            for (var day = On(1); day <= end; day = day.AddDays(1))
            {
                if (day.Day == 15) Move(LoanHolding, Loan, day, last ? 0 : 1_200_00);
                interest.AccrueDay(-Balance(Loan), BasisPoints);
            }

            Post(Loan, end, -interest.Charge(), "INTEREST CHARGED", Catalogue.LoanInterest);
            if (!last) continue;
            // The van is sold: the loan is paid out and what is left goes where it came from, and is spent.
            Move(Work, LoanHolding, end, Math.Max(0, -Balance(Loan) - Balance(LoanHolding)));
            Move(LoanHolding, Loan, end, -Balance(Loan));
            Move(LoanHolding, Work, end, Balance(LoanHolding));
            Move(BillsHolding, Work, end, Balance(BillsHolding));
            Post(Work, end, -Balance(Work), "TORQUE AND SONS SERVICE", Catalogue.CarCosts);
        }

        return new(start, [.. rows.OrderBy(r => r.Date)]);
    }

    /// <summary>What an account held at the end of a day.</summary>
    public long BalanceOn(VanAccount account, DateOnly day) => account.OpeningCents + Rows.Where(r => r.Account == account && r.Date <= day).Sum(r => r.Cents);
}

/// <summary>Stage 7: <see cref="VanMoney"/>. Any account that has one of its names means it was added already, whatever is in it.</summary>
internal sealed class HoldingStage(Ready ready, TextWriter output)
{
    private readonly ProsperaApi api = ready.Api;
    private readonly List<string> done = [];

    public string Current { get; private set; } = "starting";

    /// <summary>The steps that were finished. Empty when it was there already.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>Whether this server shows money flow yet.</summary>
    public async Task<bool> IsOfferedAsync(CancellationToken ct)
    {
        try
        {
            await api.GetAsync<GetFlowResponse>("/prospera/v1/flow", ct);
            return true;
        }
        catch (ApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.NotImplemented)
        {
            return false;
        }
    }

    /// <returns>What the money flow doesn't show as it was meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var all = (await api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true", ct)).Accounts;
        if (all.Any(a => VanMoney.All.Any(v => string.Equals(a.Name, v.Name, StringComparison.OrdinalIgnoreCase)))) return [];
        var (accounts, _, _) = await HouseholdAccounts.FindAsync(api, [HomeLoan], ct);
        // In the second half of the household's first year, which is over long before anything looks at what is usual now.
        var van = VanMoney.From(HistoryStage.FromDate(accounts[HomeLoan].OpeningDate).AddMonths(6));
        if (van.Start.Day != 1 || van.ClosedOn >= ready.Today) throw new RefusedException("The home loan's opening date isn't the one it was loaded with, so there are no months to put it in.");

        Current = "adding its accounts";
        var ids = new Dictionary<VanAccount, string>();
        foreach (var account in VanMoney.All)
        {
            ids[account] = (await api.PostAsync<Account>("/prospera/v1/accounts", new CreateAccountRequest
            {
                Name = account.Name, Institution = VanMoney.Bank, Kind = account.Kind, Source = BalanceSource.Transactions, OpeningDate = HistoryStage.ToDate(van.Start), OpeningBalanceCents = account.OpeningCents,
                Owners = { new AccountOwner { PersonId = accounts[First].Owners[0].PersonId, BasisPoints = 10000 } },
            }, ct)).Id;
        }

        done.Add("its accounts");

        Current = "importing its bank files";
        var stored = new Dictionary<VanRow, string>();
        foreach (var account in VanMoney.All)
        {
            var rows = van.Rows.Where(r => r.Account == account).ToList();
            var started = await api.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest
            {
                AccountId = ids[account], FileName = account.File, Content = ByteString.CopyFrom(CsvFile.Write(VanMoney.Bank, rows.Select(r => (r.Date, r.Cents, r.Description)), account.OpeningCents)),
            }, ct);
            var preview = await api.GetAsync<ImportPreview>($"/prospera/v1/imports/{started.Id}/preview", ct);
            if (preview.Counts.NewRows != rows.Count) throw new ApiException($"The preview of {account.File} doesn't match the file.");
            await api.PostAsync<Import>($"/prospera/v1/imports/{started.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version }, ct);
            var there = (await BudgetStage.TransactionsAsync(api, [ids[account]], van.Start, ct)).ToList();
            foreach (var row in rows)
            {
                var match = there.First(t => HistoryStage.FromDate(t.Date) == row.Date && t.AmountCents == row.Cents && string.Equals(t.Description, row.Description, StringComparison.OrdinalIgnoreCase));
                there.Remove(match);
                stored[row] = match.Id;
            }
        }

        done.Add($"{van.Rows.Count} transactions");

        Current = "linking its transfers";
        foreach (var pair in van.Rows.Where(r => r.Transfer > 0).GroupBy(r => r.Transfer))
            await api.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = stored[pair.Single(r => r.Cents < 0)], InId = stored[pair.Single(r => r.Cents > 0)], OnlyThese = true }, ct);
        done.Add("its transfers");

        Current = "sorting its transactions";
        foreach (var sorted in van.Rows.Where(r => r.Category is not null).GroupBy(r => r.Category!))
        {
            // Wherever it has been moved to. Without it, they are left for the person to sort.
            if (ready.Categories.FirstOrDefault(c => !c.Archived && c.Name == sorted.Key.Name && c.Kind == sorted.Key.Kind) is not { } category) continue;
            await api.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { CategoryId = category.Id, Ids = { sorted.Select(r => stored[r]) } }, ct);
        }

        Current = "closing its accounts";
        foreach (var id in ids.Values)
        {
            var account = await api.GetAsync<Account>($"/prospera/v1/accounts/{id}", ct);
            await api.PostAsync<Account>($"/prospera/v1/accounts/{id}:close", new CloseAccountRequest { Version = account.Version, ClosedOn = HistoryStage.ToDate(van.ClosedOn) }, ct);
        }

        done.Add("closed");

        Current = "checking its money flow";
        var month = van.BusiestMonth;
        var flow = await api.GetAsync<GetFlowResponse>($"/prospera/v1/flow?date.year={month.Year}&date.month={month.Month}&date.day=1", ct);
        output.WriteLine($"  Money flow of {month:yyyy-MM}, with money that went round and a top-up on its way at the end: /prospera/flow?date={month:yyyy-MM-dd}");
        return [.. VanMoney.All.Where(a => flow.Accounts.SingleOrDefault(f => f.AccountId == ids[a]) is not { } shown
                || (shown.StartedCents, shown.EndedCents) != (van.BalanceOn(a, month.AddDays(-1)), van.BalanceOn(a, month.AddMonths(1).AddDays(-1))))
            .Select(a => $"\"{a.Name}\" doesn't start and end {month:yyyy-MM} with what was meant.")];
    }
}
