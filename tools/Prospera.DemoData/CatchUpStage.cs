using System.Globalization;
using Google.Protobuf;
using Prospera.Contracts.V1;
using static Prospera.DemoData.AccountKey;

namespace Prospera.DemoData;

/// <summary>A transaction to add, as the bank would have it.</summary>
internal sealed class NewRow(Account account, DateOnly date, long cents, string description)
{
    public Account Account => account;
    public DateOnly Date => date;
    public long Cents => cents;
    /// <summary>As it was sent, then as Prospera keeps it.</summary>
    public string Description { get; set; } = description;
    /// <summary>What the recurring item it pays is for; empty when that isn't known.</summary>
    public string CategoryId { get; init; } = "";
    /// <summary>The other side, when it has transactions too.</summary>
    public NewRow? OtherHalf { get; set; }
    /// <summary>The account at the other end, when its balance comes from values.</summary>
    public Account? TransferTo { get; init; }
    /// <summary>Left for the owner to categorise or link.</summary>
    public bool LeaveAlone { get; init; }
}

/// <summary>
/// Lives the days since each account's latest transaction, up to the server's today. What is due comes from the recurring items as
/// they are now, interest from the rates and balances there are, and everyday spending from the day itself, so that a day comes out
/// the same however often it is asked about. Only adds: a day an account has anything on or after is never touched.
/// </summary>
internal sealed class CatchUpStage(Ready ready, TextWriter output)
{
    public const int LongestDays = 366;
    /// <summary>How late a transfer may be made, for its other account to have no transactions on or after the day.</summary>
    private const int DaysLate = 6;
    private const int Fortnight = 14;
    private const string InterestCharged = "INTEREST CHARGED";
    private const string CreditInterest = "CREDIT INTEREST";
    // A day of every fortnight each, counted from the same day for ever.
    private const int FirstUnknownDay = 3;
    private const int SecondUnknownDay = 11;

    private readonly ProsperaApi api = ready.Api;
    private readonly DateOnly today = ready.Today;
    private readonly List<NewRow> rows = [];
    private readonly List<string> notes = [];
    private readonly List<string> done = [];

    private IReadOnlyDictionary<AccountKey, Account> accounts = new Dictionary<AccountKey, Account>();
    private IReadOnlyList<Account> everyAccount = [];
    private IReadOnlyList<Transaction> history = [];
    private readonly Dictionary<string, DateOnly> covered = [];
    private readonly Dictionary<string, AccountTerms> terms = [];

    public string Current { get; private set; } = "starting";

    /// <summary>What was finished, for the person to be told when the rest fails.</summary>
    public IReadOnlyList<string> Done => done;

    /// <summary>What the names of the files it sends end in.</summary>
    public string FilesEnd => $"-to-{Written(today)}.csv";

    /// <summary>With the month in letters: Prospera takes long runs of digits out of a file's name, as they may be an account's number.</summary>
    private static string Written(DateOnly day) => day.ToString("d-MMM-yyyy", CultureInfo.InvariantCulture).ToLowerInvariant();

    /// <summary>How many transactions were worked out.</summary>
    public int Count => rows.Count;

    /// <summary>Reads what is there and works out what to add. Nothing is changed.</summary>
    public async Task PlanAsync(CancellationToken ct)
    {
        Current = "looking at what is there";
        var household = await HouseholdAccounts.FindAsync(api, HouseholdAccounts.ForForecast, ct, orClosed: true);
        everyAccount = (await api.GetAsync<ListAccountsResponse>("/v1/accounts", ct)).Accounts;
        accounts = household.Accounts.Where(a => a.Value.Source == BalanceSource.Transactions).ToDictionary();
        var items = (await api.GetAsync<ListRecurringItemsResponse>("/v1/recurring?include_ended=true", ct)).Items;
        if (items.Count == 0) throw new RefusedException("This household has no recurring items yet, so nothing says what to pay, and nothing was added. Run extend first.");

        history = await BudgetStage.TransactionsAsync(api, [.. accounts.Values.Select(a => a.Id)], accounts.Values.Min(a => HistoryStage.FromDate(a.OpeningDate)), ct);
        foreach (var account in accounts.Values) await ReadCoveredAsync(account, ct);
        var from = covered.Values.Min().AddDays(1);
        if (covered.Values.Max() < today.AddDays(-LongestDays)) throw new RefusedException("Nothing was added for more than a year, which is too long to make up. Load a fresh, empty Prospera instead.");
        foreach (var account in accounts.Values) terms[account.Id] = await api.GetAsync<AccountTerms>($"/v1/accounts/{account.Id}/terms", ct);

        // Accounts with little going on can be behind by months; the server takes two years at once.
        var dues = (await api.GetAsync<ListOccurrencesResponse>($"/v1/recurring/occurrences?{Day("from", from)}&{Day("to", today)}", ct)).Occurrences
            .Where(o => o.State is not (OccurrenceState.Paid or OccurrenceState.Skipped) && o.PlannedCents != 0).ToLookup(o => HistoryStage.FromDate(o.Due));
        var byId = items.ToDictionary(i => i.Id);
        var suggested = ToSuggest(items);
        for (var day = from; day <= today; day = day.AddDays(1))
        {
            Interest(day);
            CardPayment(day, items);
            foreach (var due in dues[day]) Pay(due, byId[due.ItemId], day, due.ItemId == suggested);
            Subscriptions(day, items);
            CardSpending(day);
            PersonalSpending(day);
        }
    }

    /// <summary>The last day an account has anything on, or that a bank file waiting for the owner has.</summary>
    private async Task ReadCoveredAsync(Account account, CancellationToken ct)
    {
        var own = history.Where(t => t.AccountId == account.Id).ToList();
        DateOnly Latest(IEnumerable<Transaction> of) => of.Select(t => HistoryStage.FromDate(t.Date)).Append(HistoryStage.FromDate(account.OpeningDate)).Max();
        var (last, lastFromBank) = (Latest(own), Latest(own.Where(t => t.Imported)));

        foreach (var import in (await api.GetAsync<ListImportsResponse>($"/v1/imports?account_id={account.Id}", ct)).Imports.Where(i => i.State == ImportState.Draft))
        {
            var waiting = (await api.GetAsync<ImportPreview>($"/v1/imports/{import.Id}/preview", ct)).Rows.Where(r => r.Date is not null).Select(r => HistoryStage.FromDate(r.Date)).DefaultIfEmpty().Max();
            if (waiting <= last) continue;
            (last, lastFromBank) = (waiting, waiting);
            notes.Add($"{account.Name}: a bank file is waiting on the import page, so its days, to {waiting:yyyy-MM-dd}, are left to it.");
        }

        if (last > lastFromBank.AddDays(1) && last > today.AddDays(-LongestDays) && Everyday(account))
        {
            notes.Add($"{account.Name}: the latest transaction, on {last:yyyy-MM-dd}, was entered by hand, so nothing is added for the days before it, back to {lastFromBank.AddDays(1):yyyy-MM-dd}.");
        }

        covered[account.Id] = last;
    }

    /// <summary>Has something on most days.</summary>
    private bool Everyday(Account account) => new[] { Joint, First, Second, Card }.Any(k => accounts.GetValueOrDefault(k)?.Id == account.Id);

    private bool IsOpen(Account account, DateOnly day) => day > covered[account.Id];

    private void Add(Account account, DateOnly day, long cents, string description, string categoryId = "", bool leaveAlone = false)
    {
        if (cents != 0 && IsOpen(account, day)) rows.Add(new(account, day, cents, description) { CategoryId = categoryId, LeaveAlone = leaveAlone });
    }

    /// <summary>What an account held at the end of a day, with what is being added.</summary>
    private long BalanceOn(Account account, DateOnly day) => account.BalanceCents
        - history.Where(t => t.AccountId == account.Id && HistoryStage.FromDate(t.Date) > day).Sum(t => t.AmountCents)
        + rows.Where(r => r.Account.Id == account.Id && r.Date <= day).Sum(r => r.Cents);

    /// <summary>What an account's transactions with a description were, newest first.</summary>
    private IEnumerable<(DateOnly Date, long Cents)> Past(Account account, string text) =>
        history.Where(t => t.AccountId == account.Id && BudgetStage.Text(t.Description).Contains(text, StringComparison.Ordinal)).Select(t => (HistoryStage.FromDate(t.Date), t.AmountCents))
            .Concat(rows.Where(r => r.Account.Id == account.Id && r.Description.Contains(text, StringComparison.Ordinal)).Select(r => (r.Date, r.Cents))).OrderByDescending(t => t.Item1);

    private void Interest(DateOnly day)
    {
        foreach (var key in new[] { HomeLoan, UnitLoan, CarLoan })
        {
            if (!accounts.TryGetValue(key, out var loan)) continue;
            var agreed = terms[loan.Id].Loan;
            if (day.Day != Math.Min(agreed?.ChargeDay is > 0 and var chosen ? chosen : 1, DateTime.DaysInMonth(day.Year, day.Month))) continue;
            var began = HistoryStage.FromDate(loan.OpeningDate);
            var original = key switch { HomeLoan => LoanTerms.Home(began), UnitLoan => LoanTerms.Unit(began), _ => LoanTerms.Car(began) };
            var offsets = agreed is not null ? accounts.Values.Where(a => agreed.OffsetAccountIds.Contains(a.Id)).ToList()
                : key == HomeLoan && accounts.TryGetValue(Offset, out var offset) ? [offset] : [];
            Add(loan, day, -Accrued(loan, day, InterestCharged, d => -BalanceOn(loan, d) - offsets.Sum(o => Math.Max(0, BalanceOn(o, d))), d => agreed is null ? original.RateOn(d) : RateOn(agreed.Rates, d)), InterestCharged);
        }

        if (day.AddDays(1).Day == 1 && accounts.TryGetValue(Rainy, out var rainy))
        {
            var paid = terms[rainy.Id].Savings;
            Add(rainy, day, Accrued(rainy, day, CreditInterest, d => BalanceOn(rainy, d),
                d => paid is null ? LoanTerms.SavingsBasisPoints : RateOn(paid.Rates, d) + (paid.BonusRule is BonusRule.Always or BonusRule.WhenBalanceGrew ? paid.BonusBp : 0)), CreditInterest);
        }
    }

    private static int RateOn(IEnumerable<Contracts.V1.RateStep> rates, DateOnly day)
    {
        var inOrder = rates.OrderBy(r => HistoryStage.FromDate(r.From)).ToList();
        return (inOrder.LastOrDefault(r => HistoryStage.FromDate(r.From) <= day) ?? inOrder[0]).RateBp;
    }

    /// <summary>Interest since it was last charged or paid.</summary>
    private long Accrued(Account account, DateOnly day, string text, Func<DateOnly, long> balanceOn, Func<DateOnly, int> rateOn)
    {
        if (!IsOpen(account, day)) return 0;
        var meter = new InterestMeter();
        for (var d = Past(account, text).Select(p => (DateOnly?)p.Date).FirstOrDefault() ?? day.AddMonths(-1); d < day; d = d.AddDays(1)) meter.AccrueDay(balanceOn(d), rateOn(d));
        return meter.Charge();
    }

    /// <summary>The card is cleared as it stood last night, unless a recurring item says when it is paid.</summary>
    private void CardPayment(DateOnly day, IEnumerable<RecurringItem> items)
    {
        if (!accounts.TryGetValue(Card, out var card)) return;
        var agreed = terms[card.Id].Card;
        if (day.Day != Math.Min(agreed?.DueDay is > 0 and var chosen ? chosen : ForecastDesign.CardDueDay, DateTime.DaysInMonth(day.Year, day.Month))) return;
        if (items.Any(i => i.LastDue is null && i.Kind == RecurringKind.Transfer && (i.AccountId == card.Id || i.OtherAccountId == card.Id))) return;
        var owed = -BalanceOn(card, day.AddDays(-1));
        var cents = agreed is { PaidInFull: false, SetPaymentCents: > 0 } ? Math.Min(agreed.SetPaymentCents, owed) : owed;
        var from = accounts.Values.FirstOrDefault(a => a.Id == agreed?.PaidFromAccountId) ?? accounts[Joint];
        Transfer(from, card, day, cents, "the card payment", "REWARDS CARD PAYMENT 9002", "PAYMENT RECEIVED THANK YOU", leaveAlone: false);
    }

    /// <summary>What is due that day, as the item is now.</summary>
    private void Pay(Occurrence due, RecurringItem item, DateOnly day, bool leaveAlone)
    {
        var account = accounts.Values.FirstOrDefault(a => a.Id == due.AccountId);
        if (item.Kind != RecurringKind.Transfer)
        {
            if (account is null) LeaveOut(item.Name, "it isn't in one of the household's own accounts");
            else Add(account, day, item.Varies ? due.PlannedCents * For(day, item.Id).Between(94, 106) / 100 : due.PlannedCents, Wording(account, item, due.PlannedCents), due.CategoryId);
            return;
        }

        var other = accounts.Values.FirstOrDefault(a => a.Id == due.OtherAccountId);
        if (account is not null && other is null && everyAccount.FirstOrDefault(a => a.Id == due.OtherAccountId) is { Source: BalanceSource.Values or BalanceSource.Holdings } valued)
        {
            if (IsOpen(account, day)) rows.Add(new(account, day, due.PlannedCents, Wording(account, item, due.PlannedCents)) { TransferTo = valued });
            return;
        }

        if (account is null || other is null)
        {
            LeaveOut(item.Name, "one of its accounts isn't among the household's own");
            return;
        }

        var (from, to) = due.PlannedCents < 0 ? (account, other) : (other, account);
        var cents = Math.Abs(due.PlannedCents);
        if (to.IsDebt)
        {
            // Interest only: what was charged. And never more than is owed.
            if (item.Varies && Past(to, InterestCharged).FirstOrDefault() is { Cents: < 0 } charged && charged.Date > day.AddDays(-DaysLate)) cents = -charged.Cents;
            cents = Math.Min(cents, -BalanceOn(to, day));
        }

        var own = Wording(account, item, due.PlannedCents);
        var theirs = OtherWording(account, other, own, due.PlannedCents);
        Transfer(from, to, day, cents, item.Name, from == account ? own : theirs, from == account ? theirs : own, leaveAlone);
    }

    /// <summary>Both sides on one day: the day it is due, or the first after it that the other account has nothing on or after.</summary>
    private void Transfer(Account from, Account to, DateOnly due, long cents, string name, string outText, string inText, bool leaveAlone)
    {
        if (cents <= 0 || !IsOpen(from, due)) return;
        var day = IsOpen(to, due) ? due : covered[to.Id].AddDays(1);
        if (day > today || day > due.AddDays(DaysLate))
        {
            LeaveOut(name, $"{to.Name} already has later transactions than {due:yyyy-MM-dd}");
            return;
        }

        var (paid, received) = (new NewRow(from, day, -cents, outText) { LeaveAlone = leaveAlone }, new NewRow(to, day, cents, inText) { LeaveAlone = leaveAlone });
        (paid.OtherHalf, received.OtherHalf) = (received, paid);
        rows.AddRange([paid, received]);
    }

    private void LeaveOut(string name, string why)
    {
        var note = $"{name}: not added, because {why}.";
        if (!notes.Contains(note)) notes.Add(note);
    }

    /// <summary>How the bank worded an item's last payment nearest to this amount; its own text when there hasn't been one.</summary>
    private string Wording(Account account, RecurringItem item, long cents)
    {
        var text = BudgetStage.Text(item.MatchText);
        return history.Where(t => t.AccountId == account.Id && Math.Sign(t.AmountCents) == Math.Sign(cents) && BudgetStage.Text(t.Description).Contains(text, StringComparison.Ordinal))
            .OrderBy(t => BudgetStage.Text(t.Description) == text ? 0 : 1).ThenBy(t => Math.Abs(t.AmountCents - cents)).ThenByDescending(t => HistoryStage.FromDate(t.Date)).FirstOrDefault()?.Description ?? item.MatchText;
    }

    /// <summary>How the other account's bank worded its side of the same transfer.</summary>
    private string OtherWording(Account account, Account other, string own, long cents)
    {
        var halves = history.Where(t => t.AccountId == account.Id && t.Description == own && t.TransferAccountId == other.Id).Select(t => t.TransferTransactionId).ToHashSet();
        return history.Where(t => halves.Contains(t.Id)).MaxBy(t => HistoryStage.FromDate(t.Date))?.Description ?? $"TRANSFER {(cents < 0 ? "FROM" : "TO")} {BudgetStage.Text(account.Name)}";
    }

    /// <summary>The one transfer that is left for the owner to confirm: a fortnightly one between ordinary accounts, if there is one.</summary>
    private string ToSuggest(IEnumerable<RecurringItem> items)
    {
        bool Ordinary(string id) => accounts.Values.Any(a => a.Id == id && !a.IsDebt);
        return items.Where(i => i.Kind == RecurringKind.Transfer && (i.LastDue is null || HistoryStage.FromDate(i.LastDue) >= today) && Ordinary(i.AccountId) && Ordinary(i.OtherAccountId))
            .OrderBy(i => i.Frequency == Frequency.Fortnightly ? 0 : 1).ThenBy(i => i.Id, StringComparer.Ordinal).FirstOrDefault()?.Id ?? "";
    }

    /// <summary>What recurs without an item, for as long as it does and nobody made one of it.</summary>
    private void Subscriptions(DateOnly day, IReadOnlyCollection<RecurringItem> items)
    {
        foreach (var text in BudgetDesign.LeftToSuggest)
        {
            if (items.Any(i => BudgetStage.Text(i.MatchText) is var match && (text.Contains(match, StringComparison.Ordinal) || match.Contains(text, StringComparison.Ordinal)))) continue;
            var last = Past(accounts[Joint], text).FirstOrDefault();
            if (last.Cents < 0 && last.Date < day && last.Date > day.AddDays(-70) && last.Date.Day == day.Day) Add(accounts[Joint], day, last.Cents, text);
        }
    }

    /// <summary>The variation of one day and one thing, the same whenever it is asked for.</summary>
    private static SplitMix64 For(DateOnly day, string what)
    {
        var seed = 14695981039346656037UL;
        foreach (var c in what) seed = unchecked((seed ^ c) * 1099511628211UL);
        return new SplitMix64(unchecked(seed + ((ulong)day.DayNumber * 0x9E3779B97F4A7C15UL)));
    }

    /// <summary>The household's shopping, at about the weekly amounts of its history.</summary>
    private void CardSpending(DateOnly day)
    {
        if (!accounts.TryGetValue(Card, out var card)) return;
        void Every(int days, int on, int low, int high, string description)
        {
            if (day.DayNumber % days == on) Add(card, day, -For(day, description).Between(low, high), description);
        }

        var random = For(day, "card");
        if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Wednesday) Add(card, day, -random.Between(134_00, 152_00), $"{random.Pick(Catalogue.Supermarkets)} MARLOW");
        Every(10, 3, 60_00, 95_00, Catalogue.FuelStops[day.DayNumber / 10 % 2]);
        Every(10, 7, 40_00, 40_00, "CITYHOP TRAVEL CARD TOP UP");
        Every(13, 5, 11_00, 58_00, "WILLOW PHARMACY MARLOW");
        Every(18, 9, 14_00, 135_00, "HAMMER AND HINGE MARLOW");
        // Two in every fortnight that no rule knows, for the owner to sort.
        var place = day.DayNumber % Fortnight;
        if (place == FirstUnknownDay) Add(card, day, -random.Between(8_50, 17_50), random.Pick(Catalogue.UnknownCafes), leaveAlone: true);
        else if (place == SecondUnknownDay) Add(card, day, -random.Between(24_00, 46_00), random.Pick(Catalogue.UnknownRestaurants), leaveAlone: true);
        else if (random.Chance(30)) Add(card, day, -random.Between(4_80, 17_50), random.Pick(Catalogue.KnownCafes));
        else if (random.Chance(40)) Add(card, day, -random.Between(19_00, 46_00), random.Pick(Catalogue.KnownRestaurants));
    }

    private void PersonalSpending(DateOnly day)
    {
        foreach (var (who, offset, hobbies) in new[] { (First, 0, Catalogue.FirstHobbyShops), (Second, 11, Catalogue.SecondHobbyShops) })
        {
            var (account, random, place) = (accounts[who], For(day, $"{who}"), day.DayNumber + offset);
            if (place % 24 == 6) Add(account, day, -random.Between(32_00, 168_00), random.Pick(Catalogue.ClothesShops));
            if (place % 15 == 4) Add(account, day, -random.Between(18_00, 96_00), random.Pick(hobbies));
            if (place % 52 == 20) Add(account, day, -random.Between(35_00, 120_00), random.Pick(Catalogue.GiftShops));
            if (place % 36 == 13) Add(account, day, -100_00, "CASH OUT MARLOW");
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            if (random.Chance(66)) Add(account, day, -random.Between(4_80, 6_80), random.Pick(Catalogue.KnownCafes));
            if (random.Chance(40)) Add(account, day, -random.Between(9_50, 17_50), random.Pick(Catalogue.KnownRestaurants));
        }
    }

    /// <summary>Sends what was worked out, one bank file for each account. Every file's preview is checked before the first is confirmed.</summary>
    /// <returns>What Prospera shows that isn't as meant.</returns>
    public async Task<IReadOnlyList<string>> AddAsync(CancellationToken ct)
    {
        var files = rows.GroupBy(r => r.Account.Id).Select(g => (Account: g.First().Account, Rows: g.OrderBy(r => r.Date).ToList())).OrderBy(f => f.Account.Name, StringComparer.Ordinal).ToList();
        var previews = new List<(Account Account, List<NewRow> Rows, ImportPreview Preview)>();
        var started = new List<Import>();
        try
        {
            foreach (var (account, own) in files)
            {
                Current = $"checking a bank file for {account.Name}";
                var name = $"{new string([.. account.Name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')])}-{Written(own[0].Date)}{FilesEnd}";
                started.Add(await api.PostAsync<Import>("/v1/imports", new StartImportRequest
                {
                    AccountId = account.Id, FileName = name, Content = ByteString.CopyFrom(CsvFile.Write(account.Institution, own.Select(r => (r.Date, r.Cents, r.Description)), account.BalanceCents)),
                }, ct));
                var preview = await api.GetAsync<ImportPreview>($"/v1/imports/{started[^1].Id}/preview", ct);
                var asSent = preview.Rows.Count == own.Count && preview.Counts.Problems == 0
                    && preview.Rows.Zip(own).All(p => p.First.Date is not null && HistoryStage.FromDate(p.First.Date) == p.Second.Date && p.First.AmountCents == p.Second.Cents && p.First.State != ImportRowState.AlreadyImported);
                if (!asSent) throw new ApiException($"Prospera doesn't read the bank file for {account.Name} as it was meant.");
                foreach (var (kept, row) in preview.Rows.Zip(own)) row.Description = kept.Description;
                previews.Add((account, own, preview));
            }
        }
        catch (Exception ex) when (ex is ApiException or OperationCanceledException)
        {
            // Only the files this run made, none of them confirmed.
            foreach (var import in started) await api.PostAsync<DiscardImportResponse>($"/v1/imports/{import.Id}:discard", new DiscardImportRequest(), CancellationToken.None);
            throw;
        }

        foreach (var (account, own, preview) in previews)
        {
            Current = $"importing the bank file for {account.Name}";
            // The same price within days of another is a coincidence here, not a repeat.
            var alike = preview.Rows.Where(r => r.State == ImportRowState.PossibleDuplicate).Select(r => r.Line);
            var confirmed = await api.PostAsync<Import>($"/v1/imports/{preview.Import.Id}:confirm", new ConfirmImportRequest { Version = preview.Import.Version, IncludeLines = { alike } }, ct);
            if (confirmed.Result?.Saved != own.Count) throw new ApiException($"The bank file for {account.Name} was not saved in full.");
            done.Add($"{own.Count} transactions in {account.Name}");
        }

        Current = "categorising and linking what was added";
        var stored = await StoredAsync(ct);
        await CategoriseAsync(stored, ct);
        await LinkAsync(stored, ct);
        return await CheckAsync(files, ct);
    }

    /// <summary>What was added, as Prospera has it now.</summary>
    private async Task<Dictionary<NewRow, Transaction>> StoredAsync(CancellationToken ct)
    {
        var before = history.Select(t => t.Id).ToHashSet();
        var now = await BudgetStage.TransactionsAsync(api, [.. rows.Select(r => r.Account.Id).Distinct()], rows.Min(r => r.Date), ct);
        var found = now.Where(t => t.Imported && !before.Contains(t.Id)).GroupBy(t => (t.AccountId, HistoryStage.FromDate(t.Date), t.AmountCents, t.Description)).ToDictionary(g => g.Key, g => new Queue<Transaction>(g));
        return rows.ToDictionary(r => r, r => found.GetValueOrDefault((r.Account.Id, r.Date, r.Cents, r.Description)) is { Count: > 0 } same ? same.Dequeue()
            : throw new ApiException($"{r.Account.Name} lacks a transaction on {r.Date:yyyy-MM-dd} that was just imported."));
    }

    /// <summary>Where no rule knew a transaction, the category the last one like it is in, as someone going through the list would choose.</summary>
    private async Task CategoriseAsync(Dictionary<NewRow, Transaction> stored, CancellationToken ct)
    {
        var usable = ready.Categories.Where(c => !c.Archived).ToList();
        string Choose(NewRow row) =>
            new[]
            {
                row.CategoryId,
                history.Where(t => t.Description == row.Description && t.CategoryId.Length > 0).MaxBy(t => HistoryStage.FromDate(t.Date))?.CategoryId ?? "",
                Catalogue.ByShop(row.Description) is { } known ? usable.FirstOrDefault(c => Preflight.Matches(c, known))?.Id ?? "" : "",
            }.FirstOrDefault(id => usable.Any(c => c.Id == id)) ?? "";

        var toDo = stored.Where(s => s.Key is { LeaveAlone: false, OtherHalf: null, TransferTo: null } && s.Value.CategoryId.Length == 0 && s.Value.TransferAccountId.Length == 0)
            .GroupBy(s => Choose(s.Key), s => s.Value.Id).Where(g => g.Key.Length > 0);
        foreach (var group in toDo)
        {
            await api.PostAsync<CategoriseTransactionsResponse>("/v1/transactions:categorise", new CategoriseTransactionsRequest { CategoryId = group.Key, Ids = { group } }, ct);
        }
    }

    private async Task LinkAsync(Dictionary<NewRow, Transaction> stored, CancellationToken ct)
    {
        foreach (var (row, transaction) in stored.Where(s => !s.Key.LeaveAlone && s.Value.TransferAccountId.Length == 0))
        {
            if (row.TransferTo is { } account) await api.PostAsync<Transaction>($"/v1/transactions/{transaction.Id}:markTransfer", new MarkTransferToAccountRequest { AccountId = account.Id }, ct);
            else if (row is { OtherHalf: { } other, Cents: < 0 }) await api.PostAsync<LinkTransferResponse>("/v1/transfers", new LinkTransferRequest { OutId = transaction.Id, InId = stored[other].Id }, ct);
        }
    }

    private async Task<IReadOnlyList<string>> CheckAsync(List<(Account Account, List<NewRow> Rows)> files, CancellationToken ct)
    {
        Current = "checking what was added";
        var problems = new List<string>();
        var now = (await api.GetAsync<ListAccountsResponse>("/v1/accounts", ct)).Accounts.ToDictionary(a => a.Id);
        foreach (var (account, own) in files)
        {
            var expected = account.BalanceCents + own.Sum(r => r.Cents);
            if (now.GetValueOrDefault(account.Id)?.BalanceCents != expected) problems.Add($"{account.Name} doesn't show {Report.Money(expected)}.");
        }

        return problems;
    }

    /// <summary>What was, or would be, added for each account, and what wasn't and why.</summary>
    public void Describe()
    {
        foreach (var account in accounts.Values)
        {
            var own = rows.Where(r => r.Account.Id == account.Id).ToList();
            output.WriteLine(own.Count == 0
                ? $"  {account.Name,-18} nothing"
                : $"  {account.Name,-18} {own.Count,3} from {own.Min(r => r.Date):yyyy-MM-dd} to {own.Max(r => r.Date):yyyy-MM-dd}, in {Report.Money(own.Where(r => r.Cents > 0).Sum(r => r.Cents))}, out {Report.Money(-own.Where(r => r.Cents < 0).Sum(r => r.Cents))}; now {Report.Money(account.BalanceCents + own.Sum(r => r.Cents))}");
        }

        foreach (var note in notes) output.WriteLine($"  {note}");
        var (unsorted, unlinked) = (rows.Count(r => r is { LeaveAlone: true, OtherHalf: null }), rows.Count(r => r is { LeaveAlone: true, OtherHalf: not null, Cents: < 0 }));
        if (unsorted + unlinked > 0) output.WriteLine($"  Left for you: {unsorted} to categorise and {unlinked} transfers to confirm");
    }

    private static string Day(string name, DateOnly day) => $"{name}.year={day.Year}&{name}.month={day.Month}&{name}.day={day.Day}";
}
