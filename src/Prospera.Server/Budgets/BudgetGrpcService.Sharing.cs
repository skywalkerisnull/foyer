using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Transactions;

namespace Prospera.Server.Budgets;

/// <summary>Shared spending: turning it on, what is usually for whom, and what is owed.</summary>
public sealed partial class BudgetGrpcService
{
    /// <summary>How far back an unpaid card's purchases are looked for, to offer what was owed on the first day.</summary>
    private const int UnpaidDays = 62;

    public override async Task<GetSharingResponse> GetSharing(GetSharingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var message = await SharingMessageAsync(ct);
        await moment.CommitAsync(ct);
        return new() { Sharing = message };
    }

    public override async Task<PreviewSharingResponse> PreviewSharing(PreviewSharingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var (now, today) = (await lines.SharingAsync(ct), clock.Today());
        var then = await ReadChoiceAsync(request.Choice, now, ct);
        var response = new PreviewSharingResponse();
        if (then.From is { } from)
        {
            response.Offers.AddRange(await OffersAsync(then, from, today, ct));
            var opening = await OpeningAsync(then, now, from, ct);
            response.Opening.AddRange(opening);
            then = WithOpening(then, now, request.Choice, opening);
            response.Passing.AddRange(await PassingAsync(then, today, ct));
        }

        var week = BudgetCalendar.WeekStart(today);
        foreach (var budget in (await db.Budgets.AsNoTracking().Include(b => b.Person).ToListAsync(ct)).OrderBy(b => b.PersonId is not null).ThenBy(b => b.Person?.CreatedAt).ThenBy(b => b.Id))
        {
            var scheme = await lines.SchemeAsync(budget, ct);
            var moves = await MovesAsync(scheme, ct);
            var (before, after) = (await lines.TotalsAsync(scheme, [week], today, ct), await lines.TotalsAsync(scheme.With(then), [week], today, ct));
            response.Changes.AddRange(before.Concat(after).Select(t => new Counted(t.Kind, t.EnvelopeId)).Distinct().Select(what =>
            {
                var change = new SharingChange
                {
                    BudgetId = budget.Id.ToString(), Kind = what.Kind, EnvelopeId = what.EnvelopeId?.ToString() ?? "", BeforeCents = Sum(before, what), AfterCents = Sum(after, what),
                };
                if (scheme.Envelopes.FirstOrDefault(e => e.Id == what.EnvelopeId) is { } envelope && Runs(envelope, scheme, week, week.AddDays(6)))
                {
                    change.LeftBeforeCents = EnvelopeLedger.Figures(Input(envelope, scheme, before, moves), week, week.AddDays(6), today).LeftCents;
                    change.LeftAfterCents = EnvelopeLedger.Figures(Input(envelope, scheme, after, moves), week, week.AddDays(6), today).LeftCents;
                }

                return change;
            }).Where(c => c.BeforeCents != c.AfterCents).OrderBy(c => c.Kind).ThenByDescending(c => Math.Abs(c.AfterCents - c.BeforeCents)).ThenBy(c => c.EnvelopeId, StringComparer.Ordinal));
        }

        await moment.CommitAsync(ct);
        return response;

        static long Sum(IEnumerable<BudgetTotal> totals, Counted what) => totals.Where(t => t.Kind == what.Kind && t.EnvelopeId == what.EnvelopeId).Sum(t => t.AmountCents);
    }

    public override async Task<SetSharingResponse> SetSharing(SetSharingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var joint = await LockBudgetAsync(BudgetEntity.JointId, ct);
        if (joint.Version != request.Version) throw RpcErrors.Stale();
        var now = await lines.SharingAsync(ct);
        var then = await ReadChoiceAsync(request.Choice, now, ct);
        if (then.From is { } from) then = WithOpening(then, now, request.Choice, await OpeningAsync(then, now, from, ct));
        var names = await db.BudgetNamesAsync(ct);
        if (now.From != then.From)
        {
            changes.Record(RecordTypes.Budget, joint.Id, "sharing", [new("shared_from", RecordedField.Date("shared_from", now.From).Value, RecordedField.Date("shared_from", then.From).Value)]);
            joint.SharedFrom = then.From;
        }

        if (then.IsOn)
        {
            foreach (var account in request.Choice.Accounts) await SetUsualForAsync(Guid.Parse(account.Id), null, then.ForAccounts.TryGetValue(Guid.Parse(account.Id), out var budget) ? budget : null, names, ct);
            foreach (var category in request.Choice.Categories) await SetUsualForAsync(null, Guid.Parse(category.Id), then.ForCategories.TryGetValue(Guid.Parse(category.Id), out var budget) ? budget : null, names, ct);
            foreach (var budget in await db.Budgets.Where(b => b.PersonId != null).ToListAsync(ct))
            {
                var owed = then.Opening.GetValueOrDefault(budget.Id);
                if (budget.OwedOpeningCents == owed) continue;
                changes.Record(RecordTypes.Budget, budget.Id, "owed", [new("name", names[budget.Id], names[budget.Id]), new("owed_opening_cents", RecordedField.Cents("", budget.OwedOpeningCents).Value, RecordedField.Cents("", owed).Value)]);
                budget.OwedOpeningCents = owed;
            }
        }

        await db.SaveChangesAsync(ct);
        var message = await SharingMessageAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Sharing = message };
    }

    public override async Task<SetUsualForResponse> SetUsualFor(SetUsualForRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        if (request.WhatCase == SetUsualForRequest.WhatOneofCase.None) read.Wrong("account_id", "Choose an account or a category.");
        var (accountId, categoryId) = (read.OptionalId("account_id", request.AccountId), read.OptionalId("category_id", request.CategoryId));
        var budgetId = read.OptionalId("for_budget_id", request.ForBudgetId);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SetUsualForAsync(accountId, categoryId, budgetId, await db.BudgetNamesAsync(ct), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private async Task SetUsualForAsync(Guid? accountId, Guid? categoryId, Guid? budgetId, Dictionary<Guid, string> names, CancellationToken ct)
    {
        if (budgetId is { } chosen && !names.ContainsKey(chosen)) throw NoSuchBudget();
        if (accountId is { } id)
        {
            var account = (await db.LockAccountsAsync([id], ct)).GetValueOrDefault(id) ?? throw RpcErrors.NotFound("Account");
            if (account.ForBudgetId == budgetId) return;
            Record(RecordTypes.Account, id, account.Name, account.ForBudgetId);
            account.ForBudgetId = budgetId;
        }
        else
        {
            var category = await db.Categories.SingleOrDefaultAsync(c => c.Id == categoryId, ct) ?? throw RpcErrors.NotFound("Category");
            if (category.Kind != CategoryKind.Spending) throw RpcErrors.Invalid("category_id", "Income stays with its account, so choose a category of spending.");
            if (category.ForBudgetId == budgetId) return;
            Record(RecordTypes.Budget, category.Id, category.Name, category.ForBudgetId);
            category.ForBudgetId = budgetId;
        }

        void Record(string type, Guid record, string name, Guid? before) => changes.Record(type, record, "usual_for",
            [new("name", name, name), new("for", before is { } old ? names.GetValueOrDefault(old) : null, budgetId is { } now ? names[now] : null)]);
    }

    public override async Task<ListJoinedPaymentsResponse> ListJoinedPayments(ListJoinedPaymentsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var groups = new List<List<Crossing>>();
        foreach (var crossing in (await lines.CrossingsAsync(await lines.SharingAsync(ct), ct)).Where(c => c.Out.Count > 0 && c.In.Count > 0))
        {
            // One that arrived may be parts of two that left.
            var shared = groups.Where(g => g.Exists(c => c.In.Any(i => crossing.In.Any(o => o.Id == i.Id)))).ToList();
            groups.RemoveAll(shared.Contains);
            groups.Add([crossing, .. shared.SelectMany(g => g)]);
        }

        var ids = groups.SelectMany(g => g).SelectMany(c => c.Out.Concat(c.In)).Select(s => s.Id).Distinct().ToArray();
        // Those that are linked to each other need no word.
        var rows = await db.Transactions.AsNoTracking().Where(t => ids.Contains(t.Id) && t.TransferAccountId != null).ToDictionaryAsync(t => t.Id, ct);
        return new()
        {
            Payments =
            {
                groups.Where(g => rows.ContainsKey(g[0].Id)).OrderByDescending(g => g.Max(c => c.Date)).ThenBy(g => g[0].Id).Select(g => new JoinedPayment
                {
                    Left = { Sides(g.SelectMany(c => c.Out)) }, Arrived = { Sides(g.SelectMany(c => c.In)) }, FeeCents = g.Sum(c => c.FeeCents),
                }),
            },
        };

        IEnumerable<JoinedSide> Sides(IEnumerable<CrossingSide> sides) => sides.Select(s => s.Id).Distinct().Select(id => rows[id]).OrderBy(t => t.Date).ThenBy(t => t.Id)
            .Select(t => new JoinedSide { TransactionId = t.Id.ToString(), AccountId = t.AccountId.ToString(), Date = t.Date.ToProto(), AmountCents = t.AmountCents });
    }

    /// <summary>What was owed on the day it starts, worked out for that day when it is another one than now, except what the choice says itself.</summary>
    private static Sharing WithOpening(Sharing then, Sharing now, SharingChoice choice, IEnumerable<OwedAmount> worked)
    {
        if (then.From == now.From) return then;
        var opening = then.Opening.ToDictionary();
        foreach (var owed in worked.Where(w => !choice.Opening.Any(o => o.BudgetId == w.BudgetId))) opening[Guid.Parse(owed.BudgetId)] = owed.Cents;
        return then with { Opening = opening };
    }

    /// <summary>What the household seems to have owed each person at the start of a day: by the figures so far when they go back further, otherwise by the cards.</summary>
    private async Task<IReadOnlyList<OwedAmount>> OpeningAsync(Sharing then, Sharing now, DateOnly from, CancellationToken ct)
    {
        if (now.From is not { } since || since >= from) return [.. await UnpaidAsync(then, from, ct)];
        var before = from.AddDays(-1);
        var owing = await lines.OwingAsync(then with { From = since, Opening = now.Opening }, before, ct);
        return [.. then.Starts.Keys.Where(id => id != BudgetEntity.JointId).Order().Select(id => new OwedAmount { BudgetId = id.ToString(), Cents = owing.Owes(BudgetEntity.JointId, id, before) })];
    }

    /// <summary>Accounts in no budget that get money from one budget's accounts and pay another's.</summary>
    private async Task<IEnumerable<PassingAccount>> PassingAsync(Sharing sharing, DateOnly today, CancellationToken ct)
    {
        var moved = await lines.OutsideAsync(sharing, today.AddDays(1 - (7 * PassThrough.Weeks)), today, ct);
        return moved.GroupBy(m => m.Outside).Select(g =>
        {
            var into = g.Where(m => m.Cents < 0).ToList();
            var on = g.Where(m => m.Cents > 0 && into.Exists(i => i.Budget != m.Budget)).Sum(m => m.Cents);
            return new PassingAccount { AccountId = g.Key.ToString(), InCents = -into.Sum(m => m.Cents), OutCents = on };
        }).Where(p => p.OutCents > 0).OrderByDescending(p => p.OutCents).ThenBy(p => p.AccountId, StringComparer.Ordinal);
    }

    /// <summary>What a choice comes to, with everything it doesn't name as it is.</summary>
    private async Task<Sharing> ReadChoiceAsync(SharingChoice? choice, Sharing now, CancellationToken ct)
    {
        if (choice is not { On: true }) return now with { From = null };
        var read = new Fields();
        var from = ReadWeek(read, "from", choice.From, "Choose the Monday it starts on.");
        var (accounts, categories, opening) = (now.ForAccounts.ToDictionary(), now.ForCategories.ToDictionary(), now.Opening.ToDictionary());
        Read(choice.Accounts, "accounts", accounts);
        Read(choice.Categories, "categories", categories);
        foreach (var owed in choice.Opening)
        {
            var cents = read.Cents("opening", owed.Cents);
            if (read.Id("opening", owed.BudgetId) is not { } id) continue;
            if (id == BudgetEntity.JointId || !now.Starts.ContainsKey(id)) read.Wrong("opening", "Choose a person.");
            else opening[id] = cents;
        }

        read.ThrowIfInvalid();
        if (from < now.Starts[BudgetEntity.JointId]) throw RpcErrors.Invalid("from", "This is before the joint budget starts.");
        if (from > BudgetCalendar.WeekStart(clock.Today())) throw RpcErrors.Invalid("from", "Choose this week or an earlier one.");
        var (accountIds, categoryIds) = (choice.Accounts.Select(a => Guid.Parse(a.Id)).ToArray(), choice.Categories.Select(c => Guid.Parse(c.Id)).ToArray());
        if (await db.Accounts.CountAsync(a => accountIds.Contains(a.Id), ct) != accountIds.Distinct().Count()) throw RpcErrors.NotFound("Account");
        if (await db.Categories.CountAsync(c => categoryIds.Contains(c.Id) && c.Kind == CategoryKind.Spending, ct) != categoryIds.Distinct().Count()) throw RpcErrors.NotFound("Category");
        return now with { From = from, ForAccounts = accounts, ForCategories = categories, Opening = opening };

        void Read(IEnumerable<UsualFor> given, string field, Dictionary<Guid, Guid> into)
        {
            foreach (var usual in given)
            {
                var (id, budget) = (read.Id(field, usual.Id), read.OptionalId(field, usual.ForBudgetId));
                if (budget is { } chosen && !now.Starts.ContainsKey(chosen)) read.Wrong(field, "Choose the household or a person.");
                if (id is not { } key) continue;
                if (budget is { } value) into[key] = value;
                else into.Remove(key);
            }
        }
    }

    /// <summary>The categories of joint envelopes that aren't for anyone in particular yet, by what was spent in them on people's own accounts.</summary>
    private async Task<IEnumerable<SharingOffer>> OffersAsync(Sharing sharing, DateOnly from, DateOnly today, CancellationToken ct)
    {
        var covered = await db.Envelopes.Where(e => e.BudgetId == BudgetEntity.JointId && (e.ArchivedFrom == null || e.ArchivedFrom > today)).SelectMany(e => e.Categories).Select(c => c.CategoryId).Distinct().ToListAsync(ct);
        var own = sharing.BudgetByAccount.Where(a => a.Value != BudgetEntity.JointId).Select(a => a.Key).ToArray();
        var spent = await CategoryLines.Query(db, db.Transactions.Where(t => own.Contains(t.AccountId) && t.Date >= from && t.Date <= today && t.TransferId == null && t.TransferAccountId == null))
            .Where(l => l.CategoryId != null && covered.Contains(l.CategoryId.Value)).GroupBy(l => l.CategoryId!.Value).Select(g => new { g.Key, Cents = -g.Sum(l => l.AmountCents) }).ToListAsync(ct);
        return spent.Where(s => s.Cents > 0).OrderByDescending(s => s.Cents).ThenBy(s => s.Key).Select(s => new SharingOffer { CategoryId = s.Key.ToString(), SpentCents = s.Cents });
    }

    /// <summary>
    /// What the household seems to have owed each person at the start of a day. A payment to a card clears its oldest purchases first, so what is still
    /// owed on it is its newest ones: those of them that were for the household.
    /// </summary>
    private async Task<IEnumerable<OwedAmount>> UnpaidAsync(Sharing sharing, DateOnly from, CancellationToken ct)
    {
        var cards = await db.Accounts.AsNoTracking().Where(a => a.Kind == AccountKind.CreditCard && a.OpeningDate < from).Select(a => a.Id).ToListAsync(ct);
        cards.RemoveAll(id => !sharing.BudgetByAccount.TryGetValue(id, out var budget) || budget == BudgetEntity.JointId);
        var held = await balances.DetailAsync(db.Accounts.AsNoTracking().Where(a => cards.Contains(a.Id)), from.AddDays(-1), ct);
        var since = from.AddDays(-UnpaidDays);
        var income = await db.Categories.Where(c => c.Kind == CategoryKind.Income).Select(c => c.Id).ToListAsync(ct);
        var bought = (await CategoryLines.Query(db, db.Transactions.Where(t => cards.Contains(t.AccountId) && t.Date >= since && t.Date < from && t.TransferId == null && t.TransferAccountId == null))
            .Where(l => l.AmountCents < 0 && (l.CategoryId == null || !income.Contains(l.CategoryId.Value))).ToListAsync(ct)).ToLookup(l => l.AccountId);
        var onTheWay = (await lines.CrossingsAsync(sharing, ct)).Where(c => c.Date < from && c.From == BudgetEntity.JointId).SelectMany(c => c.In).Where(i => i.On >= from).ToLookup(i => i.AccountId, i => i.Cents);
        // As it would have been on the first day, when purchases could already be for another budget.
        return cards.GroupBy(card => sharing.BudgetByAccount[card]).OrderBy(g => g.Key).Select(person => new OwedAmount { BudgetId = person.Key.ToString(), Cents = person.Sum(Unpaid) });

        long Unpaid(Guid card)
        {
            var (left, forHousehold) = (held.TryGetValue(card, out var balance) ? -balance.Cents : 0, 0L);
            left -= onTheWay[card].Sum();
            foreach (var line in bought[card].OrderByDescending(l => l.Date).ThenByDescending(l => l.TransactionId).ThenBy(l => l.Part))
            {
                if (left <= 0) break;
                var part = Math.Min(left, -line.AmountCents);
                left -= part;
                if (sharing.Resolve(card, line.CategoryId, line.ForBudgetId, from).Budget == BudgetEntity.JointId) forHousehold += part;
            }

            return forHousehold;
        }
    }

    private async Task<SharedSpending> SharingMessageAsync(CancellationToken ct)
    {
        var joint = await db.Budgets.AsNoTracking().SingleAsync(b => b.Id == BudgetEntity.JointId, ct);
        var scheme = await lines.SchemeAsync(joint, ct);
        var (sharing, today) = (scheme.Sharing, clock.Today());
        var message = new SharedSpending
        {
            On = sharing.IsOn, From = sharing.From.ToProto(), Earliest = joint.StartWeek.ToProto(), Version = joint.Version,
            Accounts = { sharing.ForAccounts.OrderBy(a => a.Key).Select(a => new UsualFor { Id = a.Key.ToString(), ForBudgetId = a.Value.ToString() }) },
            Categories = { sharing.ForCategories.OrderBy(c => c.Key).Select(c => new UsualFor { Id = c.Key.ToString(), ForBudgetId = c.Value.ToString() }) },
        };
        if (sharing.From is not { } from) return message;
        var owing = await lines.OwingAsync(scheme, today, ct);
        var people = await db.People.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => p.Id).ToListAsync(ct);
        message.Owed.AddRange(people.Select(p => Between(p, BudgetEntity.JointId)));
        message.Owed.AddRange(people.SelectMany((one, i) => people.Skip(i + 1).Select(two => Between(one, two))).Where(o => o.Cents != 0 || o.Months.Count > 0));
        return message;

        Owed Between(Guid budget, Guid other)
        {
            var own = owing.Entries.Where(e => e.Date <= today && ((e.Debtor, e.Creditor) == (budget, other) || (e.Debtor, e.Creditor) == (other, budget))).ToList();
            var owed = new Owed { BudgetId = budget.ToString(), OtherBudgetId = other.ToString(), Cents = owing.Owes(other, budget, today), OpeningCents = own.Where(e => e.Kind == OwedKind.Opening).Sum(Signed) };
            owed.Months.AddRange(own.Where(e => e.Kind != OwedKind.Opening).GroupBy(e => new DateOnly(e.Date.Year, e.Date.Month, 1)).OrderByDescending(g => g.Key).Select(g =>
            {
                var last = g.Key.AddMonths(1).AddDays(-1);
                return new OwedMonth
                {
                    Month = g.Key.ToProto(),
                    BoughtCents = g.Where(e => e.Kind == OwedKind.Bought && e.Creditor == budget).Sum(e => e.Cents),
                    BoughtForCents = g.Where(e => e.Kind == OwedKind.Bought && e.Creditor == other).Sum(e => e.Cents),
                    PaidBackCents = -g.Where(e => e.Kind == OwedKind.PaidBack).Sum(Signed),
                    OwedCents = owing.Owes(other, budget, last < today ? last : today),
                    PaidBackBudgetId = SeenBy(g.Key, last)?.ToString() ?? "",
                };
            }));
            return owed;

            // Whose own transactions in a month are all that was paid back in it, and no more.
            Guid? SeenBy(DateOnly first, DateOnly last)
            {
                var between = owing.Repayments.Where(r => (r.Budget, r.Other) == (budget, other) || (r.Budget, r.Other) == (other, budget)).ToList();
                var paid = between.Where(r => r.Crossing.Date >= first && r.Crossing.Date <= last).Select(r => r.Crossing.Id).ToHashSet();
                if (paid.Count == 0) return null;
                foreach (var one in new[] { budget, other })
                {
                    var own = between.Where(r => r.Budget == one && r.On >= first && r.On <= last).ToList();
                    var whole = own.GroupBy(r => r.Crossing.Id).All(c => Math.Abs(c.Sum(r => r.Cents)) == owing.PaidBackOf(c.Key));
                    if (whole && paid.SetEquals(own.Select(r => r.Crossing.Id))) return one;
                }

                return null;
            }

            // How much more the other owes.
            long Signed(OwedEntry entry) => entry.Creditor == budget ? entry.Cents : -entry.Cents;
        }
    }

    private static RpcException NoSuchBudget() => RpcErrors.Invalid("for_budget_id", "Choose the household or a person.");
}
