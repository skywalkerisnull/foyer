using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Accounts;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Holdings;

/// <summary>
/// What shares accounts hold. A write locks its accounts' rows and then its security's, saves, and works the security's whole book out again: when
/// that can't be right nothing is kept.
/// </summary>
[Authorize(Policy = ProsperaPolicies.Member)]
public sealed partial class ShareGrpcService(ProsperaDbContext db, CurrentPerson current, ChangeRecorder changes, HouseholdClock clock, PersonClock theirs, ISettings settings) : ShareService.ShareServiceBase
{
    public override async Task<ListEntriesResponse> ListEntries(ListEntriesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var (accountId, securityId) = (read.OptionalId("account_id", request.AccountId), read.OptionalId("security_id", request.SecurityId));
        read.ThrowIfInvalid();
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var entries = await db.HoldingEntries.AsNoTracking()
            .Where(e => (accountId == null || e.AccountId == accountId || e.OtherAccountId == accountId) && (securityId == null || e.SecurityId == securityId))
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.Id).ToListAsync(ct);
        var books = await db.SecurityBooksAsync([.. entries.Select(e => e.SecurityId).Distinct()], onlyOn: null, ct);
        return new() { Entries = { entries.Select(e => ToMessage(e, books[e.SecurityId], accountId ?? e.AccountId)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<CreateEntryResponse> CreateEntry(CreateEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var accountId = read.Id("account_id", request.AccountId);
        var otherId = read.OptionalId("other_account_id", request.OtherAccountId);
        if (request.Kind == HoldingEntryKind.Unspecified || !Enum.IsDefined(request.Kind)) read.Wrong("kind", "Choose what happened.");
        if (otherId is not null && request.Kind != HoldingEntryKind.TransferOut) read.Wrong("other_account_id", "Only units that are transferred out go to another account.");
        else if (otherId is not null && otherId == accountId) read.Wrong("other_account_id", "Choose another account than the one the units are in.");
        var details = EntryDetails.Read(read, request.Kind, EntryDetails.AsUpdate(request), await theirs.LatestAsync(ct));
        var (securityId, wanted) = request.NewSecurity is null ? (read.Id("security_id", request.SecurityId), null) : ((Guid?)null, ReadSecurity(read, request.NewSecurity));
        if (request.HasPriceMicros)
        {
            if (request.Kind is not (HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn)) read.Wrong("price_micros", "A buy or a sale gives its own price.");
            ReadPrice(read, request.PriceMicros);
        }

        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var accounts = await db.LockAccountsAsync(new[] { accountId, otherId }.OfType<Guid>(), ct);
        var account = RequireHoldings(accounts.GetValueOrDefault(accountId!.Value) ?? throw RpcErrors.NotFound("Account"));
        var other = otherId is { } to ? RequireHoldings(accounts.GetValueOrDefault(to) ?? throw RpcErrors.NotFound("Account")) : null;
        var security = securityId is { } id ? await LockSecurityAsync(id, ct) : await FindOrAddAsync(wanted!, ct);

        if (request.HasPriceMicros)
        {
            var far = new Fields();
            await CompareAsync(far, security.Id, [new(details.Date, request.PriceMicros, request.FarIsRight, "price_micros")], ct);
            far.ThrowIfInvalid();
            await RecordAsync(security, details.Date, request.PriceMicros, ct);
        }

        var entry = new HoldingEntryEntity { Id = Guid.CreateVersion7(), AccountId = account.Id, SecurityId = security.Id, Kind = request.Kind, OtherAccountId = other?.Id };
        details.Apply(entry);
        db.HoldingEntries.Add(entry);
        changes.Record(RecordTypes.HoldingEntry, entry.Id, "created", FieldChange.Between([], [.. Which(security, account), .. Describe(entry), new("other_account", other?.Name)]));
        await db.SaveChangesAsync(ct);
        var book = await CheckedAsync(security.Id, entry, ct);
        await transaction.CommitAsync(ct);
        return new() { Entry = ToMessage(entry, book, entry.AccountId) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateEntryResponse> UpdateEntry(UpdateEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (entry, account, security) = await LockEntryAsync(id, ct);
        if (entry.Version != request.Version) throw RpcErrors.Stale();
        var read = new Fields();
        var details = EntryDetails.Read(read, entry.Kind, request, await theirs.LatestAsync(ct));
        read.ThrowIfInvalid();
        var before = Describe(entry);
        details.Apply(entry);
        var fields = FieldChange.Between(before, Describe(entry));
        // Changed, it is theirs: taking out the report it came in leaves it.
        if (fields.Count > 0) entry.ShareReportId = null;
        if (fields.Count > 0) changes.Record(RecordTypes.HoldingEntry, id, "changed", [.. Which(security, account).Append(before[0]).Select(f => new FieldChange(f.Field, f.Value, f.Value)), .. fields]);
        await db.SaveChangesAsync(ct);
        var book = await CheckedAsync(security.Id, entry, ct);
        await transaction.CommitAsync(ct);
        return new() { Entry = ToMessage(entry, book, entry.AccountId) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteEntryResponse> DeleteEntry(DeleteEntryRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (entry, account, security) = await LockEntryAsync(id, ct);
        changes.Record(RecordTypes.HoldingEntry, id, "deleted", FieldChange.Between([.. Which(security, account), .. Describe(entry)], []));
        db.HoldingEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
        await CheckedAsync(security.Id, null, ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private static AccountEntity RequireHoldings(AccountEntity account) => account.RequireOpen().Source == BalanceSource.Holdings
        ? account : throw RpcErrors.Precondition("This account's balance doesn't come from what it holds. Turn on tracking what it holds first.");

    /// <summary>The entry with its accounts and its security locked, in the order every write takes them.</summary>
    private async Task<(HoldingEntryEntity Entry, AccountEntity Account, SecurityEntity Security)> LockEntryAsync(Guid id, CancellationToken ct)
    {
        // An entry never changes its accounts or its security.
        var its = await db.HoldingEntries.Where(e => e.Id == id).Select(e => new { e.AccountId, e.OtherAccountId, e.SecurityId }).SingleOrDefaultAsync(ct) ?? throw RpcErrors.NotFound("Entry");
        var accounts = await db.LockAccountsAsync(new[] { its.AccountId, its.OtherAccountId }.OfType<Guid>(), ct);
        foreach (var account in accounts.Values) account.RequireOpen();
        var security = await LockSecurityAsync(its.SecurityId, ct);
        return (await db.HoldingEntries.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw RpcErrors.NotFound("Entry"), accounts[its.AccountId], security);
    }

    /// <summary>The security's book after a write, or a refusal that says what is wrong with it.</summary>
    /// <param name="securityId">The security.</param>
    /// <param name="entry">The entry that was added or changed; null when something else was.</param>
    /// <param name="ct">To stop.</param>
    private async Task<SecurityBook> CheckedAsync(Guid securityId, HoldingEntryEntity? entry, CancellationToken ct)
    {
        (BookProblem, DateOnly)? problem;
        try
        {
            var book = (await db.SecurityBooksAsync([securityId], onlyOn: null, ct))[securityId];
            problem = book.Check();
            if (problem is null) return book;
        }
        catch (OverflowException)
        {
            problem = (BookProblem.TooLarge, default);
        }

        var takes = entry?.Kind is HoldingEntryKind.Sell or HoldingEntryKind.TransferOut;
        throw problem switch
        {
            (BookProblem.TooFewUnits, var on) when takes && on == entry!.Date => RpcErrors.Invalid("units_e8", "There aren't that many units on that day."),
            (BookProblem.TooFewUnits, _) => RpcErrors.Precondition("Then a sale or a transfer would take more units than there are. Check the dates and units of the others first."),
            (BookProblem.NothingToCorrect, var on) when entry?.Kind == HoldingEntryKind.Correction && on == entry.Date =>
                RpcErrors.Invalid("units_e8", "Nothing is held on that day. Enter what you already own, or a buy, instead."),
            (BookProblem.NothingToCorrect, _) => RpcErrors.Precondition("Then a correction would have nothing to correct. Delete the correction first."),
            (BookProblem.NoPrice, var on) when entry is { Kind: HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn } && on == entry.Date =>
                RpcErrors.Invalid("price_micros", "Enter the price on that day, or what the units cost."),
            (BookProblem.NoPrice, _) => RpcErrors.Precondition("Then there would be no price for a day that units are held. Enter one for that day first."),
            _ => RpcErrors.Precondition("That comes to more than can be kept. Check the units and the price."),
        };
    }

    /// <summary>What the change record keeps to tell which holding it was.</summary>
    private static RecordedField[] Which(SecurityEntity security, AccountEntity account) => [new("security", security.Code), new("account", account.Name)];

    private static RecordedField[] Describe(HoldingEntryEntity entry) =>
    [
        new("entry_kind", entry.Kind.ToString()),
        RecordedField.Date("date", entry.Date),
        RecordedField.Date("settles_on", entry.SettlesOn),
        new("units", entry.UnitsE8 == 0 ? null : UnitText.Units(entry.UnitsE8)),
        RecordedField.Cents(entry.Kind is HoldingEntryKind.AlreadyOwn or HoldingEntryKind.TransferIn ? "cost_cents" : "amount_cents", entry.AmountCents == 0 ? null : entry.AmountCents),
        RecordedField.Cents("brokerage_cents", entry.BrokerageCents == 0 ? null : entry.BrokerageCents),
        new("cost_basis", entry.CostBasis switch { CostBasis.Estimate => "An estimate", CostBasis.NotKnown => "Not known", _ => null }),
        RecordedField.Cents("franking_credit_cents", entry.FrankingCreditCents),
        RecordedField.Cents("franked_cents", entry.FrankedCents),
        RecordedField.Cents("unfranked_cents", entry.UnfrankedCents),
        RecordedField.Cents("withheld_cents", entry.WithheldCents),
        RecordedField.Cents("carried_forward_cents", entry.CarriedForwardCents),
        new("reference", entry.Reference),
    ];

    private static HoldingEntry ToMessage(HoldingEntryEntity entry, SecurityBook book, Guid inAccount)
    {
        var message = new HoldingEntry
        {
            Id = entry.Id.ToString(), AccountId = entry.AccountId.ToString(), SecurityId = entry.SecurityId.ToString(), Kind = entry.Kind, Date = entry.Date.ToProto(), SettlesOn = entry.SettlesOn.ToProto(),
            UnitsE8 = entry.UnitsE8, AmountCents = entry.AmountCents, BrokerageCents = entry.BrokerageCents, CostBasis = entry.CostBasis, OtherAccountId = entry.OtherAccountId?.ToString() ?? "",
            Reference = entry.Reference ?? "", HeldE8 = book.Lines[inAccount].UnitsOn(entry.Date), CorrectedByE8 = book.CorrectedBy(entry.Id), Version = entry.Version,
        };
        if (entry.FrankingCreditCents is { } credit) message.FrankingCreditCents = credit;
        if (entry.FrankedCents is { } franked) message.FrankedCents = franked;
        if (entry.UnfrankedCents is { } unfranked) message.UnfrankedCents = unfranked;
        if (entry.WithheldCents is { } withheld) message.WithheldCents = withheld;
        if (entry.CarriedForwardCents is { } carried) message.CarriedForwardCents = carried;
        return message;
    }
}
