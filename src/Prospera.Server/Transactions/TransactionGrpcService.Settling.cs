using System.Data;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Which purchases the payments to cards were for.</summary>
public sealed partial class TransactionGrpcService
{
    private const int WaitingMost = 20, SettledMost = 50;

    public override async Task<ListCardPaymentsResponse> ListCardPayments(ListCardPaymentsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var budgets = new BudgetLines(db);
        var sharing = await budgets.SharingAsync(ct);
        var response = new ListCardPaymentsResponse();
        if (!sharing.IsOn) return response;
        var all = (await settler.PaymentsAsync(sharing, db.Transactions.AsNoTracking(), ct)).OrderByDescending(p => p.Row.Date).ThenByDescending(p => p.Row.Id).ToList();
        var settled = all.Where(p => p.Row.Settling is Settling.Prospera or Settling.Person or Settling.Left).ToList();
        response.SettledCount = settled.Count;
        if (!request.CountOnly)
        {
            var purchases = await settler.SettledAsync(sharing, [.. settled.Take(SettledMost)], ct);
            response.Settled.AddRange(settled.Take(SettledMost).Select(p => ToMessage(p, purchases[p.Row.Id], null)));
        }

        var owing = await budgets.OwingAsync(sharing, clock.Today(), ct);
        foreach (var payment in all.Where(p => p.Row.Settling is Settling.None or Settling.Undone))
        {
            // All of it paid back what was owed already, so whether anything is still to be said depends on what fits. Only the newest are worth the search.
            var explained = owing.PaidBack(payment.Row.Id) >= payment.Row.AmountCents;
            if (response.Waiting.Count >= WaitingMost || (request.CountOnly && !explained))
            {
                if (!explained) response.WaitingCount++;
                continue;
            }

            var candidates = await settler.CandidatesAsync(sharing, payment, older: false, ct);
            var fits = Fits(payment, candidates);
            if (explained && (fits.Count == 0 || fits.Sets.Any(s => s.All(c => c.AlreadyTheirs)))) continue;
            response.WaitingCount++;
            response.Waiting.Add(ToMessage(payment, candidates, fits));
        }

        await moment.CommitAsync(ct);
        return response;
    }

    public override async Task<GetCardPaymentResponse> GetCardPayment(GetCardPaymentRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var sharing = await new BudgetLines(db).SharingAsync(ct);
        var payment = await PaymentAsync(sharing, id, ct);
        if (payment.Row.Settling is Settling.Prospera or Settling.Person) return new() { Payment = ToMessage(payment, (await settler.SettledAsync(sharing, [payment], ct))[id], null) };
        // What fits is looked for in the days before it only: with more to choose from there is nearly always something that fits by chance.
        var fits = Fits(payment, await settler.CandidatesAsync(sharing, payment, older: false, ct));
        return new() { Payment = ToMessage(payment, await settler.CandidatesAsync(sharing, payment, request.Older, ct), fits) };
    }

    public override async Task<SettlePurchasesResponse> SettlePurchases(SettlePurchasesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("id", request.Id);
        var chosen = request.TransactionIds.Select(t => read.Id("transaction_ids", t) ?? Guid.Empty).ToHashSet();
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Everything that changes is on the card, so two people who choose at once take turns.
        await LockAsync([id!.Value], ct);
        var sharing = await new BudgetLines(db).SharingAsync(ct);
        var payment = await PaymentAsync(sharing, id.Value, ct);
        if (payment.Row.Version != request.Version) throw RpcErrors.Stale();
        if (payment.Row.Settling is Settling.Prospera or Settling.Person) throw RpcErrors.Precondition("What this payment was for is said already. Undo that first.");
        var purchases = (await settler.CandidatesAsync(sharing, payment, older: true, ct)).Where(c => chosen.Contains(c.Row.Id)).ToList();
        if (purchases.Count != chosen.Count) throw RpcErrors.Precondition("One of these can't be settled by this payment any more. It may be settled by another one. Look again.");
        if (purchases.Sum(p => p.Fit.Cents) > payment.Row.AmountCents) throw RpcErrors.Invalid("transaction_ids", "These come to more than the payment. Leave some out.");
        if (purchases.Count > 0 && purchases.Sum(p => p.Fit.Cents) <= 0) throw RpcErrors.Invalid("transaction_ids", "Refunds alone can't be what it paid for.");
        settler.Settle(payment, [.. purchases.Select(p => p.Row)], purchases.Count == 0 ? Settling.Left : Settling.Person);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = purchases.Count };
    }

    public override async Task<UndoSettlingResponse> UndoSettling(UndoSettlingRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = (await LockAsync([id], ct)).Rows[0];
        if (row.Settling is Settling.None or Settling.Undone) throw RpcErrors.Precondition("There is nothing to undo here any more.");
        await PaymentSettler.ReleaseAsync(db, changes, row, undone: true, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private async Task<CardPaymentRow> PaymentAsync(Sharing sharing, Guid id, CancellationToken ct) =>
        (await settler.PaymentsAsync(sharing, db.Transactions.Where(t => t.Id == id), ct)).SingleOrDefault() ?? throw RpcErrors.NotFound("Card payment");

    private static FoundFits Fits(CardPaymentRow payment, IReadOnlyList<SettleCandidate> candidates) => PaymentFits.Find(payment.Row.AmountCents, [.. candidates.Select(c => c.Fit)]);

    private static CardPayment ToMessage(CardPaymentRow payment, IEnumerable<SettleCandidate> purchases, FoundFits? fits) => new()
    {
        Id = payment.Row.Id.ToString(),
        Version = payment.Row.Version,
        Date = payment.Row.Date.ToProto(),
        AmountCents = payment.Row.AmountCents,
        AccountId = payment.Row.AccountId.ToString(),
        FromAccountId = payment.From.ToString(),
        ForBudgetId = payment.Payer.ToString(),
        How = payment.Row.Settling switch
        {
            Settling.Prospera => SettledHow.Prospera, Settling.Person => SettledHow.Person, Settling.Left => SettledHow.None, _ => SettledHow.Unspecified,
        },
        Purchases =
        {
            purchases.Select(p => new SettledPurchase
            {
                TransactionId = p.Row.Id.ToString(), Date = p.Row.Date.ToProto(), Description = p.Row.Description, Cents = p.Fit.Cents, AlreadyTheirs = p.Fit.AlreadyTheirs,
            }),
        },
        Sets = { fits?.Sets.Select(s => new PurchaseSet { TransactionIds = { s.Select(c => c.Id.ToString()) } }) ?? [] },
        SetCount = fits?.Count ?? 0,
        AllSearched = fits?.Finished ?? false,
    };
}
