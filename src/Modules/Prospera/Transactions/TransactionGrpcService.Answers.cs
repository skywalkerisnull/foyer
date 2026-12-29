using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Transactions;

public sealed partial class TransactionGrpcService
{
    public override async Task<GetPaymentAnswerResponse> GetPaymentAnswer(GetPaymentAnswerRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("transaction_id", request.TransactionId);
        return new() { Answer = ToMessage(id, await AnswerOfAsync(await SidesOfAsync(id, ct), ct)) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetPaymentAnswerResponse> SetPaymentAnswer(SetPaymentAnswerRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("transaction_id", request.TransactionId) ?? Guid.Empty;
        PaymentSaid? said = null;
        switch (request.Kind)
        {
            case PaymentAnswerKind.None: break;
            case PaymentAnswerKind.OneOff: said = PaymentSaid.OneOff; break;
            case PaymentAnswerKind.Again: said = PaymentSaid.Again; break;
            default: read.Wrong("kind", "Choose one-off, will happen again, or neither."); break;
        }

        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Asked again once they are locked, since it may have been linked meanwhile.
        var before = await SidesOfAsync(id, ct);
        var accounts = await db.LockAccountsAsync([.. before.Select(s => s.AccountId)], ct);
        var sides = await SidesOfAsync(id, ct);
        if (sides.Exists(s => !accounts.ContainsKey(s.AccountId))) throw RpcErrors.Stale();
        if (sides is [var one, var two] && StraightThrough.Is(one.AccountId, two.AccountId)) throw RpcErrors.Precondition("This went straight through its account, so the forecast leaves it out.");
        // It changes no record of an account, so one that is open is enough: the payment still counts there.
        var on = sides.Select(s => s.AccountId).Concat(sides.Select(s => s.TransferAccountId).OfType<Guid>()).ToList();
        if (!await db.Accounts.AnyAsync(a => on.Contains(a.Id) && a.ClosedOn == null, ct)) throw RpcErrors.Precondition("The account is closed. Reopen it to change this.");

        var ids = sides.Select(s => s.Id).ToList();
        var stored = await db.PaymentAnswers.Where(a => ids.Contains(a.TransactionId)).ToListAsync(ct);
        var now = First(sides, stored);
        // Kept for the history, as the row itself is changed below.
        var was = now?.Answer;
        // Someone who asks for what is so already has it, whatever they saw.
        if (was != said && (now?.Version ?? 0) != request.Version) throw RpcErrors.Stale();
        foreach (var side in sides)
        {
            var its = stored.Find(a => a.TransactionId == side.Id);
            if (its?.Answer == said) continue;
            if (said is not { } answer) db.PaymentAnswers.Remove(its!);
            else if (its is null) db.PaymentAnswers.Add(new() { TransactionId = side.Id, Answer = answer });
            else its.Answer = answer;
        }

        if (was != said) changes.Record(RecordTypes.Transaction, id, "answered", FieldChange.Between([new("answer", Words(was))], [new("answer", Words(said))]));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Answer = ToMessage(id, await AnswerOfAsync(sides, ct)) };

        static string? Words(PaymentSaid? answer) => answer switch { PaymentSaid.OneOff => "one-off", PaymentSaid.Again => "will happen again", _ => null };
    }

    /// <summary>A transaction and the one it is linked to, if any, the one that the money left first.</summary>
    private async Task<List<TransactionEntity>> SidesOfAsync(Guid id, CancellationToken ct)
    {
        var one = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id, ct) ?? throw RpcErrors.NotFound("Transaction");
        return one.TransferId is not { } link ? [one] : await db.Transactions.AsNoTracking().Where(t => t.TransferId == link).OrderBy(t => t.AmountCents).ToListAsync(ct);
    }

    private async Task<PaymentAnswerEntity?> AnswerOfAsync(IReadOnlyList<TransactionEntity> sides, CancellationToken ct)
    {
        var ids = sides.Select(s => s.Id).ToList();
        return First(sides, await db.PaymentAnswers.AsNoTracking().Where(a => ids.Contains(a.TransactionId)).ToListAsync(ct));
    }

    /// <summary>Two that were linked after they were answered can differ. Then the side that the money left decides, or the one that says anything.</summary>
    private static PaymentAnswerEntity? First(IReadOnlyList<TransactionEntity> sides, IReadOnlyList<PaymentAnswerEntity> stored) =>
        sides.Select(s => stored.FirstOrDefault(a => a.TransactionId == s.Id)).FirstOrDefault(a => a is not null);

    private static PaymentAnswer ToMessage(Guid id, PaymentAnswerEntity? answer) => new() { TransactionId = id.ToString(), Kind = ToProto(answer?.Answer), Version = answer?.Version ?? 0 };

    internal static PaymentAnswerKind ToProto(PaymentSaid? said) => said switch
    {
        PaymentSaid.OneOff => PaymentAnswerKind.OneOff,
        PaymentSaid.Again => PaymentAnswerKind.Again,
        _ => PaymentAnswerKind.None,
    };
}
