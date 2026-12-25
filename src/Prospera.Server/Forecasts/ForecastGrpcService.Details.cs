using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>Pay, rental and tax details.</summary>
public sealed partial class ForecastGrpcService
{
    // There are no recurring items yet, so no item can be found.
    public override Task<GetPayDetailResponse> GetPayDetail(GetPayDetailRequest request, ServerCallContext context) => throw NoItem(request.ItemId);

    public override Task<SetPayDetailResponse> SetPayDetail(SetPayDetailRequest request, ServerCallContext context) => throw NoItem(request.ItemId);

    public override Task<ClearPayDetailResponse> ClearPayDetail(ClearPayDetailRequest request, ServerCallContext context) => throw NoItem(request.ItemId);

    private static RpcException NoItem(string id)
    {
        RpcErrors.ParseId("item_id", id);
        return RpcErrors.NotFound("Recurring item");
    }

    public override async Task<GetRentalDetailResponse> GetRentalDetail(GetRentalDetailRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        var rental = await db.RentalDetails.AsNoTracking().Include(r => r.Flows).SingleOrDefaultAsync(r => r.PropertyAccountId == id, context.CancellationToken);
        return new() { Rental = ToMessage(rental ?? throw RpcErrors.NotFound("Rental details")) };
    }

    public override async Task<SetRentalDetailResponse> SetRentalDetail(SetRentalDetailRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var account = (await db.LockAccountAsync(id, ct)).RequireOpen();
        if (account.Kind != AccountKind.Property) throw RpcErrors.Precondition("Only a property can be rented out.");
        var rental = await db.RentalDetails.Include(r => r.Flows).SingleOrDefaultAsync(r => r.PropertyAccountId == id, ct);
        if ((rental?.Version ?? 0) != request.Version) throw RpcErrors.Stale();

        var read = new Fields();
        var works = NotNegative(read, "capital_works_yearly_cents", request.CapitalWorksYearlyCents);
        var loan = read.OptionalId("loan_account_id", request.LoanAccountId);
        if (loan is not null && !await db.Accounts.AnyAsync(a => a.Id == loan && a.ClosedOn == null
            && (a.Kind == AccountKind.Mortgage || a.Kind == AccountKind.CarLoan || a.Kind == AccountKind.OtherLoan), ct))
        {
            read.Wrong("loan_account_id", "Choose an open loan.");
        }

        if (loan is not null && await db.RentalDetails.AnyAsync(r => r.LoanAccountId == loan && r.PropertyAccountId != id, ct)) read.Wrong("loan_account_id", LoanTaken);
        // There are no recurring items yet, so none of them can be this rental's.
        if (request.ItemIds.Count > 0) read.Wrong("item_ids", "One of these items doesn't exist.");
        read.ThrowIfInvalid();

        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var before = rental is null ? [] : Describe(rental, names);
        if (rental is null) db.RentalDetails.Add(rental = new() { PropertyAccountId = id });
        (rental.LoanAccountId, rental.CapitalWorksYearlyCents) = (loan, works);
        rental.LossesReduceOtherIncome = !request.HasLossesReduceOtherIncome || request.LossesReduceOtherIncome;
        var fields = FieldChange.Between(before, Describe(rental, names));
        if (fields.Count > 0) changes.Record(RecordTypes.Account, id, "rental_changed", fields);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
        {
            throw RpcErrors.Invalid("loan_account_id", LoanTaken);
        }

        await transaction.CommitAsync(ct);
        return new() { Rental = ToMessage(rental) };
    }

    private const string LoanTaken = "This loan already belongs to another rental.";

    public override async Task<ClearRentalDetailResponse> ClearRentalDetail(ClearRentalDetailRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        (await db.LockAccountAsync(id, ct)).RequireOpen();
        var rental = await db.RentalDetails.Include(r => r.Flows).SingleOrDefaultAsync(r => r.PropertyAccountId == id, ct) ?? throw RpcErrors.NotFound("Rental details");
        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        changes.Record(RecordTypes.Account, id, "rental_removed", FieldChange.Between(Describe(rental, names), []));
        db.RentalDetails.Remove(rental);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private static RecordedField[] Describe(RentalDetailEntity rental, Dictionary<Guid, string> names) =>
    [
        new("loan", rental.LoanAccountId is { } loan ? names.GetValueOrDefault(loan) : null),
        RecordedField.Cents("capital_works_yearly_cents", rental.CapitalWorksYearlyCents),
        new("losses_reduce_other_income", rental.LossesReduceOtherIncome ? "Yes" : "No"),
    ];

    private static RentalDetail ToMessage(RentalDetailEntity rental) => new()
    {
        AccountId = rental.PropertyAccountId.ToString(),
        LoanAccountId = $"{rental.LoanAccountId}",
        CapitalWorksYearlyCents = rental.CapitalWorksYearlyCents,
        LossesReduceOtherIncome = rental.LossesReduceOtherIncome,
        ItemIds = { rental.Flows.Select(f => f.RecurringItemId).Order().Select(id => id.ToString()) },
        Version = rental.Version,
    };

    public override async Task<GetPersonTaxResponse> GetPersonTax(GetPersonTaxRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("person_id", request.PersonId);
        if (!await db.People.AnyAsync(p => p.Id == id, ct)) throw RpcErrors.NotFound("Person");
        return new() { Tax = ToMessage(await db.PersonTax.AsNoTracking().SingleOrDefaultAsync(p => p.PersonId == id, ct) ?? new() { PersonId = id }) };
    }

    public override async Task<SetPersonTaxResponse> SetPersonTax(SetPersonTaxRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("person_id", request.PersonId);
        var read = new Fields();
        var deductions = NotNegative(read, "other_deductions_yearly_cents", request.OtherDeductionsYearlyCents);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        if (!await db.People.AnyAsync(p => p.Id == id, ct)) throw RpcErrors.NotFound("Person");
        var tax = await db.PersonTax.SingleOrDefaultAsync(p => p.PersonId == id, ct);
        if ((tax?.Version ?? 0) != request.Version) throw RpcErrors.Stale();
        if (tax is null) db.PersonTax.Add(tax = new() { PersonId = id });
        if (tax.OtherDeductionsYearlyCents != deductions)
        {
            const string field = "other_deductions_yearly_cents";
            changes.Record(RecordTypes.Person, id, "changed",
                FieldChange.Between([RecordedField.Cents(field, tax.OtherDeductionsYearlyCents)], [RecordedField.Cents(field, deductions)]));
            tax.OtherDeductionsYearlyCents = deductions;
        }

        await SaveOnlyRowAsync(ct);
        return new() { Tax = ToMessage(tax) };
    }

    private static PersonTax ToMessage(PersonTaxEntity tax) =>
        new() { PersonId = tax.PersonId.ToString(), OtherDeductionsYearlyCents = tax.OtherDeductionsYearlyCents, Version = tax.Version };

    /// <summary>Saves a row there can be one of. When someone else added, changed or removed it meanwhile, the save is stale.</summary>
    private async Task SaveOnlyRowAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || RpcErrors.IsDuplicate(ex))
        {
            throw RpcErrors.Stale();
        }
    }
}
