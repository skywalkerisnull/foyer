using System.Globalization;
using System.Text;
using Google.Protobuf;
using Prospera.Contracts.V1;
using Date = Google.Type.Date;

namespace Prospera.DemoData;

/// <summary>
/// Stage 1: accounts, bank files, values, transfers and categories, through the API as a person would do it. The budget and the
/// forecast are stages of their own, to run after this one with <see cref="AccountIds"/>.
/// </summary>
internal sealed class HistoryStage(Ready ready, Household household, IReadOnlyList<string> ownerIds, TextWriter output)
{
    private readonly ProsperaApi api = ready.Api;
    private readonly Dictionary<AccountKey, string> accountIds = [];
    private readonly Dictionary<DemoCategory, string> categoryIds = [];
    private readonly Dictionary<Entry, Transaction> stored = [];
    private readonly List<string> done = [];

    public static IReadOnlyList<DemoCategory> CategoriesUsed { get; } =
    [
        .. Catalogue.Rules.Select(r => r.Category).Concat([Catalogue.Clothing, Catalogue.Hobbies, Catalogue.Gifts, Catalogue.Holidays, Catalogue.Fees, Catalogue.OtherSpending, Catalogue.UnitRepairs]).Distinct(),
    ];

    public IReadOnlyDictionary<AccountKey, string> AccountIds => accountIds;

    /// <summary>What was finished, for the person to be told when the rest fails.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>What was being done when it stopped.</summary>
    public string Current { get; private set; } = "starting";

    public async Task LoadAsync(CancellationToken ct)
    {
        await StepAsync("adding accounts", "accounts", () => AddAccountsAsync(ct));
        await StepAsync("adding categories and rules", "rules", () => AddRulesAsync(ct));
        await StepAsync("importing bank files", "bank files", () => ImportAsync(ct));
        await StepAsync("recording values and statements", "values and statement balances", () => RecordValuesAsync(ct));
        await StepAsync("adding entries by hand", "entry by hand", () => AddManualAsync(ct));
        await StepAsync("sorting what the rules don't know", "transactions categorised by hand", () => CategoriseAsync(ct));
        await StepAsync("linking transfers", "transfers linked", () => LinkAsync(ct));
        await StepAsync("closing the old account", "account closed", () => CloseAsync(ct));
        await StepAsync("uploading the draft", "bank file left as a draft", () => UploadDraftAsync(ct));
    }

    private async Task StepAsync(string doing, string what, Func<Task<int>> work)
    {
        Current = doing;
        var count = await work();
        done.Add($"{count} {what}");
        output.WriteLine($"  {count} {what}");
    }

    private async Task<int> AddAccountsAsync(CancellationToken ct)
    {
        foreach (var account in household.Accounts)
        {
            var request = new CreateAccountRequest
            {
                Name = account.Name,
                Institution = account.Institution,
                Kind = account.Kind,
                LastFour = account.LastFour,
                Source = account.HasTransactions ? BalanceSource.Transactions : BalanceSource.Values,
            };
            if (account.HasTransactions) (request.OpeningDate, request.OpeningBalanceCents) = (ToDate(household.Start), account.OpeningCents);
            if (account.FirstShare > 0) request.Owners.Add(new AccountOwner { PersonId = ownerIds[0], BasisPoints = account.FirstShare });
            if (account.FirstShare < 10000) request.Owners.Add(new AccountOwner { PersonId = ownerIds[1], BasisPoints = 10000 - account.FirstShare });
            accountIds[account.Key] = (await api.PostAsync<Account>("/prospera/v1/accounts", request, ct)).Id;
        }

        return accountIds.Count;
    }

    private async Task<int> AddRulesAsync(CancellationToken ct)
    {
        foreach (var wanted in CategoriesUsed)
        {
            var category = ready.Categories.FirstOrDefault(c => Preflight.Matches(c, wanted))
                ?? await api.PostAsync<Category>("/prospera/v1/categories", new CreateCategoryRequest { Name = wanted.Name, Group = wanted.Group, Kind = wanted.Kind }, ct);
            categoryIds[wanted] = category.Id;
        }

        foreach (var rule in Catalogue.Rules)
        {
            await api.PostAsync<CategoryRule>("/prospera/v1/rules", new CreateRuleRequest
            {
                Text = rule.Text,
                AccountId = rule.Account is { } account ? accountIds[account] : "",
                CategoryId = categoryIds[rule.Category],
            }, ct);
        }

        return Catalogue.Rules.Count;
    }

    /// <summary>One file for each account and quarter, checking what the preview says before each is confirmed.</summary>
    private async Task<int> ImportAsync(CancellationToken ct)
    {
        var files = household.Accounts.Where(a => a.HasTransactions).SelectMany(a => a.Entries.Where(e => e.Route == Route.Imported)
            .GroupBy(e => (e.Date.Year, Quarter: (e.Date.Month + 2) / 3)).Select(g => (Account: a, g.Key, Rows: g.ToList()))).ToList();
        var balances = household.Accounts.ToDictionary(a => a.Key, a => a.OpeningCents);
        var count = 0;
        foreach (var (account, quarter, rows) in files)
        {
            Current = $"importing bank files, with {count} of {files.Count} in";
            var name = $"{account.Name.ToLowerInvariant().Replace(' ', '-')}-{quarter.Year}-q{quarter.Quarter}.csv";
            var import = await StartAsync(account, name, CsvFile.Write(account.Institution, rows.Select(CsvFile.Row), balances[account.Key]), ct);
            balances[account.Key] += rows.Sum(r => r.Cents);

            var preview = await api.GetAsync<ImportPreview>($"/prospera/v1/imports/{import.Id}/preview", ct);
            // The same price within three days of the last file's end is a coincidence here, not a repeat.
            var alike = preview.Rows.Where(r => r.State == ImportRowState.PossibleDuplicate).ToList();
            var check = preview.BalanceCheck;
            // A file that ends where it began doesn't say where that was, nor does one with its rows all of one amount within two weeks of each other, and then Prospera gives no balance for it.
            var fileAgrees = check is { HasFileBalanceCents: true } ? check.FileBalanceCents == balances[account.Key] : rows.Sum(r => r.Cents) == 0 || rows[^1].Date.DayNumber - rows[0].Date.DayNumber <= 14;
            if (preview.Rows.Count != rows.Count || preview.Counts.NewRows + alike.Count != rows.Count
                || check is null || check.BalanceAfterCents + alike.Sum(r => r.AmountCents) != balances[account.Key] || !fileAgrees)
            {
                throw new ApiException($"The preview of {name} doesn't match the file.");
            }

            var confirmed = await api.PostAsync<Import>($"/prospera/v1/imports/{import.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, IncludeLines = { alike.Select(r => r.Line) } }, ct);
            if (confirmed.Result?.Saved != rows.Count) throw new ApiException($"{name} was not saved in full.");
            count++;
        }

        return count;
    }

    private Task<Import> StartAsync(DemoAccount account, string name, byte[] content, CancellationToken ct) =>
        api.PostAsync<Import>("/prospera/v1/imports", new StartImportRequest { AccountId = accountIds[account.Key], FileName = name, Content = ByteString.CopyFrom(content) }, ct);

    private async Task<int> AddManualAsync(CancellationToken ct)
    {
        var entries = household.Entries.Where(e => e.Route == Route.Manual).ToList();
        foreach (var entry in entries)
        {
            await api.PostAsync<Transaction>("/prospera/v1/transactions", new CreateTransactionRequest
            {
                AccountId = accountIds[entry.Account],
                Date = ToDate(entry.Date),
                AmountCents = entry.Cents,
                Description = entry.Description,
                CategoryId = entry.Category is { } category ? categoryIds[category] : "",
            }, ct);
        }

        return entries.Count;
    }

    private async Task<int> RecordValuesAsync(CancellationToken ct)
    {
        var count = 0;
        foreach (var account in household.Accounts)
        {
            foreach (var (date, cents) in account.Values.Concat(account.Statements))
            {
                await api.PutAsync<RecordedValue>($"/prospera/v1/accounts/{accountIds[account.Key]}/values", new RecordValueRequest { Date = ToDate(date), AmountCents = cents }, ct);
                count++;
            }
        }

        return count;
    }

    /// <summary>Puts every transaction that didn't get its category from a rule in the right one, as someone going through the list would.</summary>
    private async Task<int> CategoriseAsync(CancellationToken ct)
    {
        await ReadStoredAsync(ct);
        var wrong = stored.Where(s => !s.Key.IsTransfer && s.Value.CategoryId != CategoryId(s.Key)).GroupBy(s => CategoryId(s.Key), s => s.Value.Id).ToList();
        foreach (var ids in wrong.SelectMany(g => g.Chunk(1000).Select(c => (CategoryId: g.Key, Ids: c))))
        {
            await api.PostAsync<CategoriseTransactionsResponse>("/prospera/v1/transactions:categorise", new CategoriseTransactionsRequest { CategoryId = ids.CategoryId, Ids = { ids.Ids } }, ct);
        }

        return wrong.Sum(g => g.Count());
    }

    private string CategoryId(Entry entry) => entry.Category is { } category ? categoryIds[category] : "";

    /// <summary>Reads every transaction back and pairs it with the one it came from, which also shows none is missing or extra.</summary>
    private async Task ReadStoredAsync(CancellationToken ct)
    {
        stored.Clear();
        foreach (var account in household.Accounts.Where(a => a.HasTransactions))
        {
            var waiting = account.Entries.Where(e => e.Route != Route.Draft).GroupBy(e => (e.Date, e.Cents, e.Description)).ToDictionary(g => g.Key, g => new Queue<Entry>(g));
            var page = "";
            do
            {
                var answer = await api.GetAsync<ListTransactionsResponse>($"/prospera/v1/transactions?account_id={accountIds[account.Key]}&page_token={Uri.EscapeDataString(page)}", ct);
                foreach (var transaction in answer.Transactions)
                {
                    if (!waiting.TryGetValue((FromDate(transaction.Date), transaction.AmountCents, transaction.Description), out var entries) || !entries.TryDequeue(out var entry))
                    {
                        throw new ApiException($"{account.Name} has a transaction on {FromDate(transaction.Date):yyyy-MM-dd} that wasn't loaded.");
                    }

                    stored[entry] = transaction;
                }

                page = answer.NextPageToken;
            }
            while (page.Length > 0);
            if (waiting.Values.Sum(q => q.Count) is > 0 and var missing) throw new ApiException($"{account.Name} is missing {missing} transactions.");
        }
    }

    private async Task<int> LinkAsync(CancellationToken ct)
    {
        var count = 0;
        foreach (var (entry, transaction) in stored.Where(s => s.Key.IsTransfer && !s.Key.LeaveUnlinked))
        {
            if (transaction.TransferTransactionId.Length > 0)
            {
                // Its file's import linked it already; count the pair once.
                if (entry.Cents > 0) continue;
            }
            else if (entry.TransferTo is { } account && transaction.TransferAccountId.Length == 0)
            {
                await api.PostAsync<Transaction>($"/prospera/v1/transactions/{transaction.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = accountIds[account] }, ct);
            }
            else if (entry.TransferTo is null && entry.Cents < 0)
            {
                await api.PostAsync<LinkTransferResponse>("/prospera/v1/transfers", new LinkTransferRequest { OutId = transaction.Id, InId = stored[entry.OtherHalf!].Id, OnlyThese = true }, ct);
            }
            else
            {
                continue;
            }

            count++;
        }

        return count;
    }

    private async Task<int> CloseAsync(CancellationToken ct)
    {
        var closing = household.Accounts.Where(a => a.ClosedOn is not null).ToList();
        foreach (var account in closing)
        {
            var now = await api.GetAsync<Account>($"/prospera/v1/accounts/{accountIds[account.Key]}", ct);
            await api.PostAsync<Account>($"/prospera/v1/accounts/{now.Id}:close", new CloseAccountRequest { Version = now.Version, ClosedOn = ToDate(account.ClosedOn!.Value) }, ct);
        }

        return closing.Count;
    }

    private async Task<int> UploadDraftAsync(CancellationToken ct)
    {
        await StartAsync(household[AccountKey.Joint], household.Draft.FileName, DraftContent(household), ct);
        return 1;
    }

    public static byte[] DraftContent(Household household) => CsvFile.Write(household[AccountKey.Joint].Institution, household.Draft.Rows.Select(CsvFile.Row), household.Draft.BalanceBefore);

    /// <summary>Reads everything back and says what differs from what was meant.</summary>
    public async Task<IReadOnlyList<string>> CheckAsync(CancellationToken ct)
    {
        Current = "checking what was loaded";
        var problems = new List<string>();
        var accounts = (await api.GetAsync<ListAccountsResponse>("/prospera/v1/accounts?include_closed=true", ct)).Accounts.ToDictionary(a => a.Id);
        foreach (var account in household.Accounts)
        {
            var now = accounts[accountIds[account.Key]];
            if (account.ClosedOn is not null)
            {
                if (now.ClosedOn is null) problems.Add($"{account.Name} isn't closed.");
                continue;
            }

            var expected = account.BalanceOn(household.Today);
            if (!now.HasBalanceCents || now.BalanceCents != expected) problems.Add($"{account.Name} shows {Report.Money(now.BalanceCents)}, not {Report.Money(expected)}.");
            var values = (await api.GetAsync<ListValuesResponse>($"/prospera/v1/accounts/{now.Id}/values", ct)).Values.ToDictionary(v => FromDate(v.Date));
            foreach (var (date, cents) in account.Values.Concat(account.Statements))
            {
                var difference = household.WrongStatement == (account.Key, date) ? 20_00 : 0;
                if (!values.TryGetValue(date, out var value) || value.AmountCents != cents || (account.HasTransactions && value.AmountCents - value.CalculatedCents != difference))
                {
                    problems.Add($"{account.Name}'s balance recorded on {date:yyyy-MM-dd} doesn't agree.");
                }
            }
        }

        await ReadStoredAsync(ct);
        var wrongCategories = stored.Count(s => s.Value.CategoryId != CategoryId(s.Key));
        if (wrongCategories > 0) problems.Add($"{wrongCategories} transactions are in another category than meant.");
        var wrongTransfers = stored.Count(s => (s.Value.TransferAccountId.Length > 0) != (s.Key.IsTransfer && !s.Key.LeaveUnlinked));
        if (wrongTransfers > 0) problems.Add($"{wrongTransfers} transactions aren't linked as meant.");

        var net = (await api.GetAsync<GetNetWorthResponse>("/prospera/v1/net-worth", ct)).Household.NetCents;
        if (net != household.NetWorthCents) problems.Add($"Net worth shows {Report.Money(net)}, not {Report.Money(household.NetWorthCents)}.");

        problems.AddRange(await CheckDraftAsync(ct));
        return problems;
    }

    private async Task<IEnumerable<string>> CheckDraftAsync(CancellationToken ct)
    {
        var imports = (await api.GetAsync<ListImportsResponse>($"/prospera/v1/imports?account_id={accountIds[AccountKey.Joint]}", ct)).Imports.Where(i => i.State == ImportState.Draft).ToList();
        if (imports.Count != 1) return ["The draft isn't there."];
        var preview = await api.GetAsync<ImportPreview>($"/prospera/v1/imports/{imports[0].Id}/preview", ct);
        return preview is { Counts: { NewRows: HouseholdBuilder.DraftNewRows, AlreadyImported: 3, PossibleDuplicates: 1, Problems: 0 }, BalanceCheck: { HasDifferenceCents: true, DifferenceCents: 0 } }
            ? []
            : ["The draft's preview isn't as meant."];
    }

    internal static Date ToDate(DateOnly date) => new() { Year = date.Year, Month = date.Month, Day = date.Day };

    internal static DateOnly FromDate(Date date) => new(date.Year, date.Month, date.Day);
}

/// <summary>Writes a bank's export: oldest first, with the balance after each row.</summary>
internal static class CsvFile
{
    public static (DateOnly Date, long Cents, string Description) Row(Entry entry) => (entry.Date, entry.Cents, entry.Description);

    public static byte[] Write(string bank, IEnumerable<(DateOnly Date, long Cents, string Description)> rows, long balanceBefore)
    {
        // Banks differ, and so do these two.
        var twoColumns = bank == "Wattle Mutual";
        var text = new StringBuilder(twoColumns ? "Date,Narrative,Debit,Credit,Balance\r\n" : "Date,Description,Amount,Balance\r\n");
        foreach (var row in rows)
        {
            balanceBefore += row.Cents;
            var amount = !twoColumns ? Decimal(row.Cents) : row.Cents < 0 ? $"{Decimal(-row.Cents)}," : $",{Decimal(row.Cents)}";
            text.Append(CultureInfo.InvariantCulture, $"{row.Date:dd/MM/yyyy},{Quoted(row.Description)},{amount},{Decimal(balanceBefore)}\r\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>Someone's own words can have a comma or a quote in them.</summary>
    private static string Quoted(string text) => text.AsSpan().IndexOfAny(",\"\r\n") < 0 ? text : $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static string Decimal(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
}
