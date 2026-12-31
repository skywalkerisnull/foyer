using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>Pay, rental and tax details.</summary>
public sealed partial class ForecastGrpcService
{
    public override async Task<GetPayDetailResponse> GetPayDetail(GetPayDetailRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("item_id", request.ItemId);
        var pay = await db.PayDetails.AsNoTracking().SingleOrDefaultAsync(p => p.RecurringItemId == id, context.CancellationToken);
        return new() { Pay = ToMessage(pay ?? throw RpcErrors.NotFound("Pay details")) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetPayDetailResponse> SetPayDetail(SetPayDetailRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("item_id", request.ItemId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var item = (await LockItemsAsync([id], ct)).SingleOrDefault() ?? throw RpcErrors.NotFound("Recurring item");
        if (item is not { Kind: RecurringKind.Income, PersonId: not null }) throw RpcErrors.Precondition("Only income that belongs to a person can have pay details.");
        if (await db.Set<RentalFlowEntity>().AnyAsync(f => f.RecurringItemId == id, ct)) throw RpcErrors.Precondition("This is a rental's income, so it can't be a pay too.");
        var pay = await db.PayDetails.SingleOrDefaultAsync(p => p.RecurringItemId == id, ct);
        if ((pay?.Version ?? 0) != request.Version) throw RpcErrors.Stale();

        var read = new Fields();
        var gross = read.Cents("gross_yearly_cents", request.GrossYearlyCents);
        if (gross <= 0) read.Wrong("gross_yearly_cents", "Enter the pay before tax for a year.");
        var sacrifice = NotNegative(read, "sacrifice_per_pay_cents", request.SacrificePerPayCents);
        long? net = request.HasNetPerPayCents ? NotNegative(read, "net_per_pay_cents", request.NetPerPayCents) : null;
        if (gross > 0)
        {
            var each = PayMaths.GrossPerPay(gross, item.Schedule.PerYear);
            if (sacrifice > each) read.Wrong("sacrifice_per_pay_cents", "This is more than each pay before tax.");
            else if (net > each - sacrifice) read.Wrong("net_per_pay_cents", "This is more than each pay before tax, less what goes into super.");
        }

        var super = read.OptionalId("super_account_id", request.SuperAccountId);
        // One it already has may have been closed since.
        if (super is not null && !await db.Accounts.AnyAsync(a => a.Id == super && a.Kind == AccountKind.Super && (a.ClosedOn == null || a.Id == (pay == null ? null : pay.SuperAccountId)), ct))
            read.Wrong("super_account_id", "Choose an open super account.");
        read.ThrowIfInvalid();

        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var before = pay is null ? [] : Describe(pay, names);
        if (pay is null) db.PayDetails.Add(pay = new() { RecurringItemId = id });
        (pay.GrossYearlyCents, pay.NetPerPayCents, pay.SacrificePerPayCents, pay.SuperAccountId) = (gross, net, sacrifice, super);
        var fields = FieldChange.Between(before, Describe(pay, names));
        if (fields.Count > 0) changes.Record(RecordTypes.Recurring, id, "pay_changed", fields);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Pay = ToMessage(pay) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ClearPayDetailResponse> ClearPayDetail(ClearPayDetailRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("item_id", request.ItemId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockItemsAsync([id], ct);
        var pay = await db.PayDetails.SingleOrDefaultAsync(p => p.RecurringItemId == id, ct) ?? throw RpcErrors.NotFound("Pay details");
        if (pay.Version != request.Version) throw RpcErrors.Stale();
        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        changes.Record(RecordTypes.Recurring, id, "pay_removed", FieldChange.Between(Describe(pay, names), []));
        db.PayDetails.Remove(pay);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    /// <summary>Locks recurring items and loads those that exist, with their accounts. Lock an account that is changing before them.</summary>
    private async Task<List<RecurringItemEntity>> LockItemsAsync(Guid[] ids, CancellationToken ct)
    {
        await db.RecurringItems.Where(x => ids.Contains(x.Id)).OrderBy(x => x.Id).ForUpdate().Select(x => x.Id).ToListAsync(ct);
        return await db.RecurringItems.Include(i => i.Account).Include(i => i.OtherAccount).Where(i => ids.Contains(i.Id)).ToListAsync(ct);
    }

    private static RecordedField[] Describe(PayDetailEntity pay, Dictionary<Guid, string> names) =>
    [
        RecordedField.Cents("gross_yearly_cents", pay.GrossYearlyCents),
        RecordedField.Cents("net_per_pay_cents", pay.NetPerPayCents),
        RecordedField.Cents("sacrifice_per_pay_cents", pay.SacrificePerPayCents),
        new("super_account", pay.SuperAccountId is { } super ? names.GetValueOrDefault(super) : null),
    ];

    private static PayDetail ToMessage(PayDetailEntity pay)
    {
        var message = new PayDetail
        {
            ItemId = pay.RecurringItemId.ToString(),
            GrossYearlyCents = pay.GrossYearlyCents,
            SacrificePerPayCents = pay.SacrificePerPayCents,
            SuperAccountId = $"{pay.SuperAccountId}",
            Version = pay.Version,
        };
        if (pay.NetPerPayCents is { } net) message.NetPerPayCents = net;
        return message;
    }

    public override async Task<GetRentalDetailResponse> GetRentalDetail(GetRentalDetailRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        var rental = await db.RentalDetails.AsNoTracking().Include(r => r.Flows).SingleOrDefaultAsync(r => r.PropertyAccountId == id, context.CancellationToken);
        return new() { Rental = ToMessage(rental ?? throw RpcErrors.NotFound("Rental details")) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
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
        var items = await ReadItemsAsync(read, request.ItemIds, id, ct);
        read.ThrowIfInvalid();

        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        var itemNames = await ItemNamesAsync(ct);
        var before = rental is null ? [] : Describe(rental, names, itemNames);
        if (rental is null) db.RentalDetails.Add(rental = new() { PropertyAccountId = id });
        (rental.LoanAccountId, rental.CapitalWorksYearlyCents) = (loan, works);
        rental.LossesReduceOtherIncome = !request.HasLossesReduceOtherIncome || request.LossesReduceOtherIncome;
        rental.Flows.RemoveAll(f => !items.Contains(f.RecurringItemId));
        rental.Flows.AddRange(items.Except(rental.Flows.Select(f => f.RecurringItemId)).Select(item => new RentalFlowEntity { RecurringItemId = item, PropertyAccountId = id }).ToList());
        var fields = FieldChange.Between(before, Describe(rental, names, itemNames));
        // The items are other rows, so the rental's own is written too: its version must change with them.
        if (fields.Count > 0) db.Entry(rental).Property(r => r.CapitalWorksYearlyCents).IsModified = db.Entry(rental).State != EntityState.Added;
        if (fields.Count > 0) changes.Record(RecordTypes.Account, id, "rental_changed", fields);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
        {
            throw ex.InnerException is PostgresException { TableName: "rental_flows" } ? RpcErrors.Invalid("item_ids", ItemTaken) : RpcErrors.Invalid("loan_account_id", LoanTaken);
        }

        await transaction.CommitAsync(ct);
        return new() { Rental = ToMessage(rental) };
    }

    private const string LoanTaken = "This loan already belongs to another rental.";
    private const string ItemTaken = "One of these items already belongs to another rental.";

    /// <summary>The items that are to be a rental's, locked and checked.</summary>
    private async Task<List<Guid>> ReadItemsAsync(Fields read, IReadOnlyCollection<string> asked, Guid property, CancellationToken ct)
    {
        var ids = asked.Select(text => Guid.TryParse(text, out var id) ? id : Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0) return [];
        var items = await LockItemsAsync(ids, ct);
        if (items.Count < ids.Length) read.Wrong("item_ids", "One of these items doesn't exist.");
        else if (items.Any(i => i.Kind == RecurringKind.Transfer)) read.Wrong("item_ids", "Choose income and bills. A transfer isn't rent or a cost.");
        else if (await db.PayDetails.AnyAsync(p => ids.Contains(p.RecurringItemId), ct)) read.Wrong("item_ids", "One of these items is a pay.");
        else if (await db.Set<RentalFlowEntity>().AnyAsync(f => ids.Contains(f.RecurringItemId) && f.PropertyAccountId != property, ct)) read.Wrong("item_ids", ItemTaken);
        return [.. ids];
    }

    private Task<Dictionary<Guid, string>> ItemNamesAsync(CancellationToken ct) => db.RecurringItems.ToDictionaryAsync(i => i.Id, i => i.Name, ct);

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ClearRentalDetailResponse> ClearRentalDetail(ClearRentalDetailRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("account_id", request.AccountId);
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        (await db.LockAccountAsync(id, ct)).RequireOpen();
        var rental = await db.RentalDetails.Include(r => r.Flows).SingleOrDefaultAsync(r => r.PropertyAccountId == id, ct) ?? throw RpcErrors.NotFound("Rental details");
        if (rental.Version != request.Version) throw RpcErrors.Stale();
        var names = await db.Accounts.ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        changes.Record(RecordTypes.Account, id, "rental_removed", FieldChange.Between(Describe(rental, names, await ItemNamesAsync(ct)), []));
        db.RentalDetails.Remove(rental);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private static RecordedField[] Describe(RentalDetailEntity rental, Dictionary<Guid, string> names, Dictionary<Guid, string> itemNames) =>
    [
        new("loan", rental.LoanAccountId is { } loan ? names.GetValueOrDefault(loan) : null),
        RecordedField.Cents("capital_works_yearly_cents", rental.CapitalWorksYearlyCents),
        new("losses_reduce_other_income", rental.LossesReduceOtherIncome ? "Yes" : "No"),
        new("rent_and_costs", rental.Flows.Count == 0 ? null : string.Join(", ", rental.Flows.Select(f => itemNames.GetValueOrDefault(f.RecurringItemId)).Order(StringComparer.OrdinalIgnoreCase))),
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

    [Authorize(Policy = ProsperaPolicies.Change)]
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
