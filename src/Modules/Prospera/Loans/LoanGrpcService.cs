using Google.Rpc;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Forecasts;
using Prospera.Server.Infrastructure;
using Prospera.Server.Recurring;
using StatusCode = Grpc.Core.StatusCode;

namespace Prospera.Server.Loans;

/// <summary>
/// Adds a loan whole: its account, terms and repayment in one transaction. Each is checked and saved by the service that
/// owns it, so there is one set of rules. Every wrong field is gathered before anything is refused.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed class LoanGrpcService(
    ProsperaDbContext db, CurrentPerson current, HouseholdClock clock, AccountGrpcService accounts, ForecastGrpcService forecast, RecurringGrpcService recurring)
    : LoanService.LoanServiceBase
{
    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateLoanResponse> CreateLoan(CreateLoanRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var person = await current.RequireAsync(ct);
        var errors = new Dictionary<string, string>();
        var isLoan = request.Kind is AccountKind.Mortgage or AccountKind.CarLoan or AccountKind.OtherLoan;
        if (!isLoan) errors["kind"] = "Choose what the loan is for.";
        if (request.OwedCents < 0) errors["owed_cents"] = "This can't be less than zero.";

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var asked = new CreateAccountRequest
        {
            Name = request.Name, Institution = request.Institution, Kind = isLoan ? request.Kind : AccountKind.Mortgage,
            Source = BalanceSource.Transactions, OpeningDate = request.OwedOn, OpeningBalanceCents = request.OwedCents > 0 ? -request.OwedCents : 0,
            Owners = { request.Owners },
        };
        var account = await TryAsync(() => accounts.AddAsync(asked, ct), errors, Named);
        // The rest is still checked against a stand-in, so that everything wrong is said at once. It is never kept.
        account ??= await accounts.AddAsync(new()
        {
            Name = "Loan", Kind = asked.Kind, Source = BalanceSource.Transactions, OpeningDate = clock.Today().ToProto(),
            Owners = { new AccountOwner { PersonId = person.Id.ToString(), BasisPoints = OwnershipShares.Whole } },
        }, ct);

        if (request.Terms is { } terms)
        {
            await TryAsync<object>(async () => await forecast.SaveTermsAsync(account.Id, new() { AccountId = account.Id.ToString(), Loan = terms }, ct), errors, Named);
            if (terms.SetRepaymentCents > 0 && terms.SetRepaymentCents <= Fields.MaxCents)
            {
                var name = request.Name.Trim();
                await TryAsync(() => recurring.AddAsync(new()
                {
                    Name = name.Length + Suffix.Length > RecurringItemEntity.NameMax ? name : name + Suffix, Kind = RecurringKind.Transfer,
                    AccountId = terms.PaidFromAccountId, OtherAccountId = account.Id.ToString(), AmountCents = -terms.SetRepaymentCents,
                    Frequency = terms.RepaymentFrequency, FirstDue = terms.FirstRepayment,
                    MatchText = request.MatchText.Trim().Length > 0 ? request.MatchText : name,
                }, ct), errors, InRecurring);
            }
        }

        // Disposing the transaction undoes everything.
        if (errors.Count > 0) throw RpcErrors.Invalid(errors);
        await transaction.CommitAsync(ct);
        return new() { Account = await accounts.ToMessageAsync(account, ct) };
    }

    private const string Suffix = " repayment";

    private static string Named(string field) => field switch { "opening_date" => "owed_on", "opening_balance_cents" => "owed_cents", _ => field };

    /// <summary>A recurring item's fields, by what they are in the loan's.</summary>
    private static string InRecurring(string field) => field switch
    {
        "account_id" => "paid_from_account_id",
        "frequency" => "repayment_frequency",
        "first_due" => "first_repayment",
        "amount_cents" => "set_repayment_cents",
        _ => field,
    };

    /// <summary>Runs one part, keeping what it says is wrong; null then. The first thing said about a field stands.</summary>
    private static async Task<T?> TryAsync<T>(Func<Task<T>> part, Dictionary<string, string> errors, Func<string, string> named) where T : class
    {
        try
        {
            return await part();
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument && ex.GetRpcStatus()?.GetDetail<BadRequest>() is { } wrong)
        {
            foreach (var violation in wrong.FieldViolations) errors.TryAdd(named(violation.Field), violation.Description);
            return null;
        }
    }
}
