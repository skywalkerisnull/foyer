using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Holdings;
using Prospera.Server.Infrastructure;
using SearchHit = Prospera.Contracts.V1.SearchHit;

namespace Prospera.Server.Search;

/// <summary>
/// SearchService. A household has a few dozen of everything but transactions, so the others are read whole and matched here;
/// transactions are matched by the database.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class SearchGrpcService(ProsperaDbContext db, AccountBalances balances, HouseholdClock clock) : SearchService.SearchServiceBase
{
    /// <summary>The most of one kind that are answered.</summary>
    public const int Few = 5;

    private sealed record Found(int Rank, string Sort, SearchHit Hit);

    [OnlyReads("A question, posted so that its words are in no address.")]
    public override async Task<SearchResponse> Search(SearchRequest request, ServerCallContext context)
    {
        if (request.Text.Length > SearchTerms.TextMax) throw RpcErrors.Invalid("text", $"Use at most {SearchTerms.TextMax} characters.");
        var search = SearchTerms.Parse(request.Text);
        var response = new SearchResponse();
        if (search.IsEmpty) return response;

        var ct = context.CancellationToken;
        var today = clock.Today();
        var people = await db.People.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync(ct);
        var names = people.ToDictionary(p => p.Id, p => p.DisplayName);

        var groups = new[]
        {
            await AccountsAsync(search, names, today, ct),
            await HoldingsAsync(search, today, ct),
            await TransactionsAsync(search, ct),
            await BillsAsync(search, names, today, ct),
            await EnvelopesAsync(search, names, today, ct),
            await CategoriesAsync(search, ct),
            await GoalsAsync(search, ct),
            await WhatIfsAsync(search, ct),
            Group(SearchKind.Person, people.Select(p => (Rank: search.Rank(p.DisplayName, [], "person people"), Person: p))
                .Where(x => x.Rank is not null)
                .Select(x => new Found(x.Rank!.Value, x.Person.DisplayName, new() { Id = x.Person.Id.ToString(), Name = x.Person.DisplayName }))),
        };
        // The best first; where two are as good, the order above.
        response.Groups.AddRange(groups.Where(g => g is not null).Select(g => g!).OrderBy(g => g.Rank));
        return response;
    }

    private static SearchGroup? Group(SearchKind kind, IEnumerable<Found> found)
    {
        var all = found.OrderBy(f => f.Hit.Inactive).ThenBy(f => f.Rank).ThenBy(f => f.Sort, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Hit.Id, StringComparer.Ordinal).ToList();
        return all.Count == 0 ? null : new() { Kind = kind, Total = all.Count, Rank = all.Min(f => f.Rank), Hits = { all.Take(Few).Select(f => f.Hit) } };
    }

    private async Task<SearchGroup?> AccountsAsync(SearchTerms search, Dictionary<Guid, string> names, DateOnly today, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).ToListAsync(ct);
        // An everyday account can be one too, which its kind doesn't say. A closed loan has none any more.
        var offsets = await db.AccountOffsets.Where(o => db.Accounts.Any(l => l.Id == o.LoanId && l.ClosedOn == null) && (o.From == null || o.From <= today) && (o.To == null || o.To >= today)).Select(o => o.OffsetId).ToListAsync(ct);
        var found = new List<Found>();
        foreach (var account in accounts)
        {
            var others = account.Shares.Select(s => names.GetValueOrDefault(s.PersonId, "")).Append(account.Institution).Append(account.LastFour ?? "")
                .Append(account.Shares.Count > 1 ? "joint" : "");
            if (search.Rank(account.Name, others, KindWords(account.Kind) + (offsets.Contains(account.Id) ? " offset" : "")) is not { } rank) continue;

            var hit = new SearchHit
            {
                Id = account.Id.ToString(), Name = account.Name, AccountKind = account.Kind, Inactive = account.ClosedOn is not null,
                Context = Where(account), Joint = account.Shares.Count > 1,
            };
            hit.PersonIds.AddRange(account.Shares.Select(s => s.PersonId.ToString()));
            found.Add(new(rank, account.Name, hit));
        }

        var group = Group(SearchKind.Account, found);
        if (group is null) return null;
        var held = await balances.AsOfAsync(today, ct);
        foreach (var hit in group.Hits)
        {
            if (held.TryGetValue(Guid.Parse(hit.Id), out var cents)) hit.AmountCents = cents;
        }

        return group;
    }

    private async Task<SearchGroup?> HoldingsAsync(SearchTerms search, DateOnly today, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Shares).Where(a => a.Source == BalanceSource.Holdings).ToDictionaryAsync(a => a.Id, ct);
        if (accounts.Count == 0) return null;
        var securities = await db.Securities.AsNoTracking().ToDictionaryAsync(s => s.Id, ct);
        var past = (await db.SecurityPastCodes.AsNoTracking().ToListAsync(ct)).ToLookup(c => c.SecurityId, c => c.Code);
        var books = await db.HoldingBooksAsync(accounts.Keys, onlyOn: today, ct);
        var found = new List<Found>();
        foreach (var account in accounts.Values)
        {
            foreach (var (id, book, line) in books.In(account.Id))
            {
                var security = securities[id];
                string[] others = [security.Name, account.Name, account.Institution, .. past[id]];
                if (search.Rank(security.Code, others, "share shares stock stocks ticker etf holding holdings") is not { } rank) continue;
                var units = line.UnitsOn(today);
                var hit = Hit(security, account, units == 0);
                hit.AmountCents = book.WorthOn(line, today);
                // As good by its name as by its code.
                found.Add(new(Math.Min(rank, search.Rank(security.Name, [security.Code, .. others]) ?? rank), security.Code, hit));
            }
        }

        // An entry is found by its money, when what else is typed fits it too. One whose holding is found already isn't told twice.
        if (search.Terms.Any(t => t.Cents is not null))
        {
            var there = found.Select(f => (f.Hit.Id, f.Hit.AccountId)).ToHashSet();
            foreach (var entry in await db.HoldingEntries.AsNoTracking().Where(e => accounts.Keys.Contains(e.AccountId)).ToListAsync(ct))
            {
                var (security, account) = (securities[entry.SecurityId], accounts[entry.AccountId]);
                if (there.Contains((security.Id.ToString(), account.Id.ToString())) || search.Rank(security.Code, [security.Name, account.Name], entry.Kind is HoldingEntryKind.Dividend or HoldingEntryKind.Reinvested ? "dividend dividends" : "", entry.AmountCents) is not { } rank) continue;
                var hit = Hit(security, account, false);
                (hit.AmountCents, hit.Date) = (entry.AmountCents, entry.Date.ToProto());
                found.Add(new(rank, $"{security.Code} {DateOnly.MaxValue.DayNumber - entry.Date.DayNumber:D8}", hit));
            }
        }

        return Group(SearchKind.Holding, found);

        static SearchHit Hit(SecurityEntity security, AccountEntity account, bool sold)
        {
            var hit = new SearchHit { Id = security.Id.ToString(), Name = security.Code, Context = security.Name, AccountName = account.Name, AccountId = account.Id.ToString(), Inactive = sold, Joint = account.Shares.Count > 1 };
            hit.PersonIds.AddRange(account.Shares.Select(s => s.PersonId.ToString()));
            return hit;
        }
    }

    private static string Where(AccountEntity account) =>
        string.Join(", ", new[] { account.Institution, string.IsNullOrEmpty(account.LastFour) ? "" : $"ending {account.LastFour}" }.Where(p => p.Length > 0));

    /// <summary>The words that mean a kind of account.</summary>
    private static string KindWords(AccountKind kind) => "account accounts " + kind switch
    {
        AccountKind.Transaction => "transaction everyday bank",
        AccountKind.Savings => "savings saving",
        AccountKind.Offset => "offset savings",
        AccountKind.CreditCard => "credit card cards debt debts",
        AccountKind.Mortgage => "mortgage mortgages home loan loans debt debts",
        AccountKind.CarLoan => "car loan loans vehicle debt debts",
        AccountKind.OtherLoan => "other loan loans debt debts",
        AccountKind.Super => "super superannuation",
        AccountKind.Shares => "shares share investment investments",
        AccountKind.Property => "property house",
        AccountKind.Vehicle => "vehicle car",
        AccountKind.OtherAsset => "other asset assets",
        AccountKind.OtherDebt => "other debt debts",
        _ => "",
    };

    private async Task<SearchGroup?> TransactionsAsync(SearchTerms search, CancellationToken ct)
    {
        var matching = db.Transactions.AsNoTracking().Matching(search);
        var total = await matching.CountAsync(ct);
        if (total == 0) return null;

        var rows = await (
            from t in matching.OrderByDescending(t => t.Date).ThenBy(t => t.Id).Take(Few)
            join a in db.Accounts on t.AccountId equals a.Id
            join c in db.Categories on t.CategoryId equals c.Id into categories
            from c in categories.DefaultIfEmpty()
            select new { t.Id, t.Date, t.AmountCents, t.Description, Account = a.Name, Category = c == null ? "" : c.Name })
            .ToListAsync(ct);
        return new()
        {
            Kind = SearchKind.Transaction,
            Total = total,
            Rank = SearchTerms.Anywhere,
            Hits =
            {
                rows.OrderByDescending(t => t.Date).ThenBy(t => t.Id).Select(t => new SearchHit
                {
                    Id = t.Id.ToString(), Name = t.Description, AmountCents = t.AmountCents, Date = t.Date.ToProto(), AccountName = t.Account, Context = t.Category,
                }),
            },
        };
    }

    private async Task<SearchGroup?> BillsAsync(SearchTerms search, Dictionary<Guid, string> names, DateOnly today, CancellationToken ct)
    {
        var items = await db.RecurringItems.AsNoTracking().Include(i => i.Account).Include(i => i.OtherAccount).Include(i => i.Category).ToListAsync(ct);
        return Group(SearchKind.Bill, items.Select(item =>
        {
            var cents = item.AmountNext(today).AmountCents;
            var words = item.Kind switch
            {
                RecurringKind.Income => "income pay salary",
                RecurringKind.Transfer => "transfer transfers regular",
                _ => "bill bills",
            };
            var others = new[]
            {
                item.MatchText, item.Account.Name, item.OtherAccount?.Name ?? "", item.Category?.Name ?? "",
                item.PersonId is { } person ? names.GetValueOrDefault(person, "") : "",
            };
            if (search.Rank(item.Name, others, words, cents) is not { } rank) return null;

            var next = item.Schedule.NextAfter(today.AddDays(-1));
            var hit = new SearchHit
            {
                Id = item.Id.ToString(), Name = item.Name, AmountCents = cents, RecurringKind = item.Kind, AccountName = item.Account.Name, Inactive = next is null,
            };
            if (next is { } due) hit.Date = due.ToProto();
            if (item.PersonId is { } whose) hit.PersonIds.Add(whose.ToString());
            return new Found(rank, item.Name, hit);
        }).OfType<Found>());
    }

    private async Task<SearchGroup?> EnvelopesAsync(SearchTerms search, Dictionary<Guid, string> names, DateOnly today, CancellationToken ct)
    {
        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.ArchivedFrom == null || e.ArchivedFrom > today).Include(e => e.Amounts).ToListAsync(ct);
        var budgets = await db.Budgets.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.PersonId, ct);
        return Group(SearchKind.Envelope, envelopes.Select(envelope =>
        {
            var person = budgets.GetValueOrDefault(envelope.BudgetId);
            var whose = person is { } id ? names.GetValueOrDefault(id, "") : "joint";
            if (search.Rank(envelope.Name, [whose], "envelope envelopes budget") is not { } rank) return null;

            var hit = new SearchHit { Id = envelope.Id.ToString(), Name = envelope.Name, Joint = person is null };
            if (person is { } owner) hit.PersonIds.Add(owner.ToString());
            var amount = envelope.Amounts.Where(a => a.FromWeek <= today).MaxBy(a => a.FromWeek) ?? envelope.Amounts.MinBy(a => a.FromWeek);
            if (amount is not null) hit.AmountCents = amount.WeeklyCents;
            return new Found(rank, envelope.Name, hit);
        }).OfType<Found>());
    }

    private async Task<SearchGroup?> CategoriesAsync(SearchTerms search, CancellationToken ct)
    {
        var categories = await db.Categories.AsNoTracking().Where(c => !c.Archived).ToListAsync(ct);
        return Group(SearchKind.Category, categories.Select(category =>
            search.Rank(category.Name, [category.Group], "category categories") is { } rank
                ? new Found(rank, category.Name, new() { Id = category.Id.ToString(), Name = category.Name, Context = category.Group })
                : null).OfType<Found>());
    }

    private async Task<SearchGroup?> GoalsAsync(SearchTerms search, CancellationToken ct)
    {
        var goals = await (
            from g in db.Goals.AsNoTracking()
            join a in db.Accounts on g.AccountId equals (Guid?)a.Id into accounts
            from a in accounts.DefaultIfEmpty()
            join e in db.Envelopes on g.EnvelopeId equals (Guid?)e.Id into envelopes
            from e in envelopes.DefaultIfEmpty()
            select new { g.Id, g.Name, g.TargetCents, On = a != null ? a.Name : e.Name })
            .ToListAsync(ct);
        return Group(SearchKind.Goal, goals.Select(goal =>
            search.Rank(goal.Name, [goal.On], "goal goals") is { } rank
                ? new Found(rank, goal.Name, new() { Id = goal.Id.ToString(), Name = goal.Name, AmountCents = goal.TargetCents, AccountName = goal.On })
                : null).OfType<Found>());
    }

    private async Task<SearchGroup?> WhatIfsAsync(SearchTerms search, CancellationToken ct)
    {
        var scenarios = await db.Scenarios.AsNoTracking().Select(s => new { s.Id, s.Name, s.Note }).ToListAsync(ct);
        return Group(SearchKind.WhatIf, scenarios.Select(scenario =>
            search.Rank(scenario.Name, [scenario.Note], "what-if whatif scenario scenarios") is { } rank
                ? new Found(rank, scenario.Name, new() { Id = scenario.Id.ToString(), Name = scenario.Name, Context = scenario.Note })
                : null).OfType<Found>());
    }
}
