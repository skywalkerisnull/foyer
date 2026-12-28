using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Budgets;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

/// <summary>Which purchases the payments to cards were for.</summary>
public sealed partial class TransactionGrpcService
{
    private const int SearchesMost = 20, SettledMost = 50, WaitingDays = 90;

    public override async Task<ListCardPaymentsResponse> ListCardPayments(ListCardPaymentsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var budgets = new BudgetLines(db);
        var sharing = await budgets.SharingAsync(ct);
        var response = new ListCardPaymentsResponse();
        if (!sharing.IsOn) return response;
        if (!request.CountOnly)
        {
            var settled = (await settler.PaymentsAsync(sharing, db.Transactions.AsNoTracking().Where(t => t.Settling == Settling.Prospera || t.Settling == Settling.Person || t.Settling == Settling.Left), ct))
                .OrderByDescending(p => p.Row.Date).ThenByDescending(p => p.Row.Id).ToList();
            var purchases = await settler.SettledAsync(sharing, [.. settled.Take(SettledMost)], ct);
            response.SettledCount = settled.Count;
            response.Settled.AddRange(settled.Take(SettledMost).Select(p => ToMessage(p, purchases[p.Row.Id], null, SettleDoubt.None, null)));
        }

        // Nobody remembers what an older one was for, and a household that shares for years has hundreds of them.
        var today = clock.Today();
        var since = today.AddDays(-WaitingDays);
        var open = (await settler.PaymentsAsync(sharing, db.Transactions.AsNoTracking().Where(t => t.Date >= since && t.Date <= today && (t.Settling == Settling.None || t.Settling == Settling.Undone)), ct))
            .OrderByDescending(p => p.Row.Date).ThenByDescending(p => p.Row.Id).ToList();
        var owing = open.Count == 0 ? Owing.Nothing : await budgets.OwingAsync(sharing, today, ct);
        var search = await settler.SearchAsync(sharing, [.. open.Take(SearchesMost)], older: false, ct);
        void Waits(CardPaymentRow payment)
        {
            // They come newest first.
            if (response.WaitingCount++ == 0) response.NewestWaitingId = payment.Row.Id.ToString();
        }

        foreach (var (i, payment) in open.Index())
        {
            // All of it paid back what was owed already, so whether anything is still to be said depends on what fits.
            var explained = owing.PaidBack(payment.Row.Id) >= payment.Row.AmountCents;
            if (i >= SearchesMost || (request.CountOnly && !explained))
            {
                if (!explained) Waits(payment);
                continue;
            }

            var found = search(payment);
            var fits = found.FitsOf(payment);
            if (explained && (fits.Count == 0 || fits.Sets.Any(s => s.All(c => c.AlreadyTheirs)))) continue;
            Waits(payment);
            if (!request.CountOnly) response.Waiting.Add(ToMessage(sharing, payment, found, fits, owing));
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
        if (payment.Row.Settling is Settling.Prospera or Settling.Person) return new() { Payment = ToMessage(payment, (await settler.SettledAsync(sharing, [payment], ct))[id], null, SettleDoubt.None, null) };
        // What fits is looked for in the days before it only: with more to choose from there is nearly always something that fits by chance.
        var near = (await settler.SearchAsync(sharing, [payment], older: false, ct))(payment);
        var message = ToMessage(sharing, payment, near, near.FitsOf(payment), await new BudgetLines(db).OwingAsync(sharing, payment.Row.Date, ct));
        if (!request.Older) return new() { Payment = message };
        var older = (await settler.SearchAsync(sharing, [payment], older: true, ct))(payment);
        message.Purchases.Clear();
        message.Purchases.AddRange(older.Candidates.Select(ToPurchase));
        if (older.Cut) message.NothingBefore = PaymentSettler.StartFor(sharing, payment).ToProto();
        return new() { Payment = message };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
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
        // Entered by someone whose day began earlier: until then its purchases would count for the budget that paid, and the payment wouldn't.
        if (payment.Row.Date > clock.Today()) throw RpcErrors.Precondition("This payment is dated tomorrow at home. You can say what it was for once it counts.");
        var purchases = (await settler.SearchAsync(sharing, [payment], older: true, ct))(payment).Candidates.Where(c => chosen.Contains(c.Row.Id)).ToList();
        if (purchases.Count != chosen.Count) throw RpcErrors.Precondition("One of these can't be settled by this payment any more. It may be settled by another one. Look again.");
        if (purchases.Any(p => p.Row.Date > clock.Today())) throw RpcErrors.Precondition("One of these is dated tomorrow at home. You can say what paid for it once it counts.");
        if (purchases.Sum(p => p.Fit.Cents) > payment.Row.AmountCents) throw RpcErrors.Invalid("transaction_ids", "These come to more than the payment. Leave some out.");
        if (purchases.Count > 0 && purchases.Sum(p => p.Fit.Cents) <= 0) throw RpcErrors.Invalid("transaction_ids", "Refunds alone can't be what it paid for.");
        settler.Settle(payment, [.. purchases.Select(p => p.Row)], purchases.Count == 0 ? Settling.Left : Settling.Person);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Count = purchases.Count };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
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

    private static CardPayment ToMessage(Sharing sharing, CardPaymentRow payment, SettleSearch found, FoundFits fits, Owing owing)
    {
        var doubt = fits.Count == 1 ? PaymentSettler.DoubtOf(payment, found, fits) : SettleDoubt.None;
        if (fits.Count == 1 && doubt == SettleDoubt.None && !fits.Sets[0].All(f => f.AlreadyTheirs) && PaymentSettler.PaidWhatWasOwed(sharing, payment, owing)) doubt = SettleDoubt.WasOwed;
        return ToMessage(payment, found.Candidates, fits, doubt, found.Cut ? PaymentSettler.StartFor(sharing, payment) : null);
    }

    private static SettledPurchase ToPurchase(SettleCandidate p) => new()
    {
        TransactionId = p.Row.Id.ToString(), Date = p.Row.Date.ToProto(), Description = p.Row.Description, Cents = p.Fit.Cents, AlreadyTheirs = p.Fit.AlreadyTheirs, MayBePayment = p.Unsure,
    };

    private static CardPayment ToMessage(CardPaymentRow payment, IEnumerable<SettleCandidate> purchases, FoundFits? fits, SettleDoubt doubt, DateOnly? nothingBefore) => new()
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
        Purchases = { purchases.Select(ToPurchase) },
        Sets = { fits?.Sets.Select(s => new PurchaseSet { TransactionIds = { s.Select(c => c.Id.ToString()) } }) ?? [] },
        SetCount = fits?.Count ?? 0,
        AllSearched = fits?.Finished ?? false,
        NothingBefore = nothingBefore.ToProto(),
        Doubt = doubt switch
        {
            SettleDoubt.BetweenPeople => Contracts.V1.SettleDoubt.BetweenPeople, SettleDoubt.Undone => Contracts.V1.SettleDoubt.Undone, SettleDoubt.NotAllSearched => Contracts.V1.SettleDoubt.NotAllSearched,
            SettleDoubt.UnsureRefund => Contracts.V1.SettleDoubt.UnsureRefund, SettleDoubt.BeforeStart => Contracts.V1.SettleDoubt.BeforeStart, SettleDoubt.RoundAmount => Contracts.V1.SettleDoubt.RoundAmount,
            SettleDoubt.Chance => Contracts.V1.SettleDoubt.Chance, SettleDoubt.WasOwed => Contracts.V1.SettleDoubt.WasOwed, _ => Contracts.V1.SettleDoubt.Unspecified,
        },
    };
}
