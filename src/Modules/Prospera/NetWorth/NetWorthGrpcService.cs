using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.NetWorth;

/// <summary>
/// What everything is worth, now and over time. Each answer reads the database as it was at one moment, so its figures agree
/// with each other while someone is saving.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class NetWorthGrpcService(ProsperaDbContext db, AccountBalances balances, HouseholdClock clock, BudgetLines budgetLines, HomeChoices home) : NetWorthService.NetWorthServiceBase
{
    [AssistantMayRead]
    public override async Task<GetNetWorthResponse> GetNetWorth(GetNetWorthRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var (today, oldAfter) = (clock.Today(), home.Get(ProsperaSettings.OldValuation));
        var people = await PeopleAsync(ct);
        var accounts = await AccountsAsync(ct);
        var worth = await balances.DetailAsync(db.Accounts, today, ct);

        var household = new WorthTotals();
        var totals = people.ToDictionary(p => p.Id, _ => new WorthTotals());
        var response = new GetNetWorthResponse { Date = today.ToProto(), Household = household };
        foreach (var account in accounts)
        {
            if (!worth.TryGetValue(account.Id, out var balance)) continue;
            var message = new AccountWorth
            {
                AccountId = account.Id.ToString(),
                Name = account.Name,
                Kind = account.Kind,
                BalanceCents = balance.Cents,
                ValueDate = balance.ValueDate.ToProto(),
                ValueIsOld = balance.ValueDate < today.AddDays(-oldAfter),
            };
            Add(household, balance.Cents, balance.Cents);
            var parts = OwnershipShares.Split(balance.Cents, Share.Of(account));
            foreach (var person in people)
            {
                if (!parts.TryGetValue(person.Id, out var part)) continue;
                Add(totals[person.Id], balance.Cents, part);
                message.Owners.Add(new PersonAmount { PersonId = person.Id.ToString(), AmountCents = part });
            }

            response.Accounts.Add(message);
        }

        response.People.AddRange(people.Select(p => new PersonWorth { PersonId = p.Id.ToString(), DisplayName = p.DisplayName, Totals = totals[p.Id] }));
        return response;

        // The account's balance says which side it is on, for every owner alike.
        static void Add(WorthTotals totals, long balance, long part)
        {
            if (balance < 0) totals.DebtsCents += part;
            else totals.AssetsCents += part;
            totals.NetCents += part;
        }
    }

    [AssistantMayRead]
    public override async Task<GetNetWorthHistoryResponse> GetNetWorthHistory(GetNetWorthHistoryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var today = clock.Today();
        var people = await PeopleAsync(ct);
        var series = await SeriesAsync(today, ct);

        // From the month end one or five years back, but never from before there was anything.
        var first = series.Count == 0 ? today : series.Min(s => s.From);
        var start = request.Range switch
        {
            HistoryRange.All => first,
            HistoryRange.FiveYears => LastMonthEnds(60),
            HistoryRange.Unspecified or HistoryRange.OneYear => LastMonthEnds(12),
            _ => throw RpcErrors.Invalid("range", "Choose one year, five years or all."),
        };
        var points = NetWorthCalculator.History(series, NetWorthCalculator.Dates(start > first ? start : first, today));

        return new()
        {
            Points =
            {
                points.Select(p => new NetWorthHistoryPoint
                {
                    Date = p.Date.ToProto(),
                    HouseholdCents = p.HouseholdCents,
                    People = { people.Select(x => new PersonAmount { PersonId = x.Id.ToString(), AmountCents = p.ByPerson.GetValueOrDefault(x.Id) }) },
                    AddedAccountIds = { p.AccountsAdded.Select(id => id.ToString()) },
                }),
            },
        };

        // The first of the last so many month ends before today.
        DateOnly LastMonthEnds(int count) => new DateOnly(today.Year, today.Month, 1).AddMonths(-count);
    }

    [AssistantMayRead]
    public override async Task<GetMoneyInOutResponse> GetMoneyInOut(GetMoneyInOutRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var days = request.From is not null || request.To is not null;
        DateOnly? first = null, last = null;
        if (days)
        {
            (first, last) = (read.Day("from", request.From, "Enter a date."), read.Day("to", request.To, "Enter a date."));
            if (last < first) read.Wrong("to", "This is before the first date.");
            if (request.Year != 0 || request.Month != 0) read.Wrong("year", "Choose a month or two dates, not both.");
        }
        else
        {
            if (request.Year is < 1900 or > 9998) read.Wrong("year", "Choose a year.");
            if (request.Month is < 1 or > 12) read.Wrong("month", "Choose a month.");
        }

        var personId = read.OptionalId("person_id", request.PersonId);
        read.ThrowIfInvalid();
        var from = first ?? new DateOnly(request.Year, request.Month, 1);
        var to = last ?? from.AddMonths(1).AddDays(-1);

        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (personId is not null && !await db.SeenPeople.AnyAsync(p => p.Id == personId, ct)) throw RpcErrors.NotFound("Person");

        // While spending is shared, a person's part also comes from accounts they don't own.
        var sharing = personId is null ? null : await budgetLines.SharingAsync(ct);
        var everywhere = sharing is { IsOn: true };
        // By account, because each has shares of its own. Without a category, money in and money out stay apart.
        var counted = db.Transactions.Where(t => t.Date >= from && t.Date <= to && t.TransferId == null && t.TransferAccountId == null
                && (personId == null || everywhere || db.Set<AccountShareEntity>().Any(s => s.AccountId == t.AccountId && s.PersonId == personId)));
        DateOnly[] stretches = [from, .. sharing?.Turns.Where(d => d > from && d <= to).Order() ?? Enumerable.Empty<DateOnly>()];
        var sums = await CategoryLines.Query(db, counted)
            .GroupBy(t => new { t.AccountId, t.CategoryId, Out = t.CategoryId == null && t.AmountCents < 0, Stretch = BudgetLines.WidthBucket(t.Date, stretches), ForBudgetId = everywhere ? t.ForBudgetId : null })
            .Select(g => new { g.Key.AccountId, g.Key.CategoryId, g.Key.Out, g.Key.Stretch, g.Key.ForBudgetId, Cents = g.Sum(t => t.AmountCents) })
            .ToListAsync(ct);
        var shares = personId is null ? [] : (await AccountsAsync(ct)).ToDictionary(a => a.Id, Share.Of);
        var income = personId is null ? [] : (await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct)).ToHashSet();
        var people = personId is null ? [] : await db.People.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
        var parts = sums.Select(s => (s.CategoryId, s.Out, Cents: personId is { } id ? PartOf(id, s.Cents, s.AccountId, s.CategoryId, s.ForBudgetId, stretches[s.Stretch - 1]) : s.Cents)).ToList();

        var byCategory = parts.Where(p => p.CategoryId is not null).GroupBy(p => p.CategoryId!.Value).ToDictionary(g => g.Key, g => g.Sum(p => p.Cents));
        var categories = await db.Categories.AsNoTracking().Where(c => byCategory.Keys.Contains(c.Id)).ToListAsync(ct);
        var amounts = categories.Select(c => new CategoryAmount { CategoryId = c.Id.ToString(), Name = c.Name, Group = c.Group, Kind = c.Kind, AmountCents = byCategory[c.Id] })
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var earned = amounts.Where(c => c.Kind == CategoryKind.Income).OrderByDescending(c => c.AmountCents).ToList();
        var spending = amounts.Where(c => c.Kind == CategoryKind.Spending).OrderBy(c => c.AmountCents).ToList();
        return new()
        {
            Income = { earned },
            Spending = { spending },
            IncomeCents = earned.Sum(c => c.AmountCents),
            SpendingCents = spending.Sum(c => c.AmountCents),
            UncategorisedInCents = parts.Where(p => p.CategoryId is null && !p.Out).Sum(p => p.Cents),
            UncategorisedOutCents = parts.Where(p => p.CategoryId is null && p.Out).Sum(p => p.Cents),
        };

        // What was bought for a person is all theirs. What was bought for the household on one person's account is everyone's alike, and on a joint account
        // it goes by who owns that. The people's parts always total the household's.
        long PartOf(Guid person, long cents, Guid account, Guid? category, Guid? own, DateOnly date)
        {
            var split = shares[account];
            if (sharing!.BudgetByAccount.TryGetValue(account, out var payer) && !(category is { } id && income.Contains(id)))
            {
                var budget = sharing.Resolve(account, category, own, date).Budget;
                if (budget != payer && budget != BudgetEntity.JointId) return budget == person ? cents : 0;
                if (budget != payer) split = OwnershipShares.Equal(people);
            }

            return split.Any(s => s.PersonId == person) ? OwnershipShares.Split(cents, split)[person] : 0;
        }
    }

    private Task<List<PersonEntity>> PeopleAsync(CancellationToken ct) => db.SeenPeople.AsNoTracking().OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).ToListAsync(ct);

    private Task<List<AccountEntity>> AccountsAsync(CancellationToken ct) =>
        db.Accounts.AsNoTracking().Include(a => a.Shares).ThenInclude(s => s.Person).OrderBy(a => a.Name).ThenBy(a => a.Id).ToListAsync(ct);

    /// <summary>
    /// Every account's balance at each month's end up to today. The database adds up each account's months, so the rows read
    /// grow with months, not transactions.
    /// </summary>
    private async Task<IReadOnlyList<AccountSeries>> SeriesAsync(DateOnly today, CancellationToken ct)
    {
        var accounts = await AccountsAsync(ct);
        var months = (await db.Transactions.Where(t => t.Date <= today)
                .GroupBy(t => new { t.AccountId, t.Date.Year, t.Date.Month })
                .Select(g => new { g.Key.AccountId, g.Key.Year, g.Key.Month, Cents = g.Sum(t => t.AmountCents) })
                .ToListAsync(ct))
            .ToLookup(m => m.AccountId);
        // The last value in each month: the others never show at a month's end.
        var last = db.RecordedValues.Where(v => v.Date <= today).GroupBy(v => new { v.AccountId, v.Date.Year, v.Date.Month }).Select(g => new { g.Key.AccountId, Date = g.Max(v => v.Date) });
        var values = (await db.RecordedValues.AsNoTracking().Where(v => db.Accounts.Any(a => a.Id == v.AccountId && a.Source == BalanceSource.Values))
                .Join(last, v => new { v.AccountId, v.Date }, l => new { l.AccountId, l.Date }, (v, _) => v)
                .OrderBy(v => v.Date).ToListAsync(ct))
            .ToLookup(v => v.AccountId);

        // Prices come between month ends, so these have a step for each day with one.
        var holdings = await balances.HistoryAsync(db.Accounts.Where(a => a.Source == BalanceSource.Holdings), today, ct);

        var series = new List<AccountSeries>();
        foreach (var account in accounts)
        {
            List<BalanceStep> steps;
            if (account.Source == BalanceSource.Values)
            {
                steps = [.. values[account.Id].Select(v => new BalanceStep(v.Date, v.AmountCents))];
            }
            else if (holdings.TryGetValue(account.Id, out var history))
            {
                steps = [.. history.Days.Select(d => new BalanceStep(d.Date, d.Cents))];
            }
            else
            {
                if (account.OpeningDate > today) continue;
                var balance = account.OpeningBalanceCents;
                steps = [new(account.OpeningDate, balance)];
                foreach (var month in months[account.Id].OrderBy(m => (m.Year, m.Month)))
                {
                    var end = NetWorthCalculator.MonthEnd(new DateOnly(month.Year, month.Month, 1));
                    steps.Add(new(end < today ? end : today, balance += month.Cents));
                }
            }

            if (steps.Count > 0) series.Add(new(account.Id, steps[0].Date, account.ClosedOn, Share.Of(account), steps));
        }

        return series;
    }
}
