using System.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;
using Prospera.Server.Web;

namespace Prospera.Server.Holdings;

public sealed partial class ShareGrpcService
{
    /// <summary>A price older than this may be far off. It outlasts Easter and Christmas.</summary>
    internal const int FreshDays = 5;
    private const int MostPrices = 1000;
    /// <summary>What is wrong with a price that is far from the last one. The pages know it by this, to ask whether it is right.</summary>
    internal const string FarPrice = "This is more than double the last price, or less than half of it. Check it, and say so if it is right.";

    public override async Task<ListSecuritiesResponse> ListSecurities(ListSecuritiesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await using var moment = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var today = clock.Today();
        var securities = await db.Securities.AsNoTracking().OrderBy(s => s.Code).ThenBy(s => s.Exchange).ToListAsync(ct);
        var past = await PastCodesAsync(ct);
        var books = await db.SecurityBooksAsync([.. securities.Select(s => s.Id)], onlyOn: today, ct);
        return new() { Securities = { securities.Select(s => ToMessage(s, past[s.Id], books[s.Id], today)) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<UpdateSecurityResponse> UpdateSecurity(UpdateSecurityRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        var read = new Fields();
        var asked = ReadSecurity(read, new() { Exchange = request.Exchange, Code = request.Code, Name = request.Name, Kind = request.Kind });
        var gone = read.PastDay("no_longer_trades_from", request.NoLongerTradesFrom, await theirs.LatestAsync(ct));
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var security = await LockSecurityAsync(id, ct);
        if (security.Version != request.Version) throw RpcErrors.Stale();
        var before = Describe(security);
        if (security.Code != asked.Code)
        {
            var old = await db.SecurityPastCodes.SingleOrDefaultAsync(c => c.SecurityId == id && c.Code == security.Code, ct);
            if (old is null) db.SecurityPastCodes.Add(old = new() { SecurityId = id, Code = security.Code });
            old.Until = clock.Today();
            // Back to one it had: that is its code now, not a past one.
            await db.SecurityPastCodes.Where(c => c.SecurityId == id && c.Code == asked.Code).ExecuteDeleteAsync(ct);
        }

        (security.Exchange, security.Code, security.Name, security.Kind, security.NoLongerTradesFrom) = (asked.Exchange, asked.Code, asked.Name, asked.Kind, gone);
        var fields = FieldChange.Between(before, Describe(security));
        if (fields.Count > 0) security.ShareReportId = null;
        if (fields.Count > 0) changes.Record(RecordTypes.Security, id, "changed", [new("security", before[0].Value, before[0].Value), .. fields]);
        await SaveCodeAsync(ct);
        var book = (await db.SecurityBooksAsync([id], onlyOn: clock.Today(), ct))[id];
        var past = await PastCodesAsync(ct);
        await transaction.CommitAsync(ct);
        return new() { Security = ToMessage(security, past[id], book, clock.Today()) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteSecurityResponse> DeleteSecurity(DeleteSecurityRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var id = RpcErrors.ParseId("id", request.Id);
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var security = await LockSecurityAsync(id, ct);
        if (await db.HoldingEntries.AnyAsync(e => e.SecurityId == id, ct)) throw RpcErrors.Precondition("This has entries. Delete them first.");
        changes.Record(RecordTypes.Security, id, "deleted", FieldChange.Between(Describe(security), []));
        db.Securities.Remove(security);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    public override async Task<ListPricesResponse> ListPrices(ListPricesRequest request, ServerCallContext context)
    {
        var id = RpcErrors.ParseId("security_id", request.SecurityId);
        var ct = context.CancellationToken;
        if (!await db.Securities.AnyAsync(s => s.Id == id, ct)) throw RpcErrors.NotFound("Security");
        var prices = await db.SecurityPrices.AsNoTracking().Where(p => p.SecurityId == id && p.Source == PriceSource.Typed).OrderByDescending(p => p.Date).ToListAsync(ct);
        return new() { Prices = { prices.Select(p => new SecurityPrice { Date = p.Date.ToProto(), PriceMicros = p.PriceMicros, Source = p.Source }) } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RecordPriceResponse> RecordPrice(RecordPriceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("security_id", request.SecurityId);
        var date = read.PastDay("date", request.Date, await theirs.LatestAsync(ct), "Enter a date.");
        ReadPrice(read, request.PriceMicros);
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var security = await LockSecurityAsync(id!.Value, ct);
        await CompareAsync(read, security.Id, [new(date!.Value, request.PriceMicros, request.FarIsRight, "price_micros")], ct);
        read.ThrowIfInvalid();
        await RecordAsync(security, date.Value, request.PriceMicros, ct);
        await db.SaveChangesAsync(ct);
        await CheckedAsync(security.Id, null, ct);
        await transaction.CommitAsync(ct);
        return new() { Price = new() { Date = date.Value.ToProto(), PriceMicros = request.PriceMicros, Source = PriceSource.Typed } };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RecordPricesResponse> RecordPrices(RecordPricesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var prices = ReadPrices(read, request.Prices, await theirs.LatestAsync(ct)).GroupBy(p => p.SecurityId, p => p.Price).OrderBy(g => g.Key).ToList();
        await current.RequireAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (changed, securities) = (0, new Dictionary<Guid, SecurityEntity>());
        foreach (var each in prices)
        {
            securities[each.Key] = await LockSecurityAsync(each.Key, ct);
            await CompareAsync(read, each.Key, [.. each], ct);
        }

        read.ThrowIfInvalid();
        foreach (var each in prices)
        {
            var security = securities[each.Key];
            foreach (var price in each) changed += await RecordAsync(security, price.Date, price.Micros, ct) ? 1 : 0;
            await db.SaveChangesAsync(ct);
            await CheckedAsync(security.Id, null, ct);
        }

        await transaction.CommitAsync(ct);
        return new() { Changed = changed };
    }

    public override async Task<CheckPricesResponse> CheckPrices(CheckPricesRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var prices = ReadPrices(new(), request.Prices, await theirs.LatestAsync(ct));
        var books = await db.SecurityBooksAsync([.. prices.Select(p => p.SecurityId).Distinct()], onlyOn: null, ct);
        var compared = prices.GroupBy(p => p.SecurityId, p => (p.Price.Date, p.Price.Micros, p.Price.IsRight)).ToDictionary(g => g.Key, g => books[g.Key].Compare([.. g]));
        return new()
        {
            Checks =
            {
                prices.Select(p =>
                {
                    var (last, isFar) = compared[p.SecurityId][p.Price.Date];
                    return new PriceCheck { Last = last is null ? null : new() { Date = last.Date.ToProto(), PriceMicros = last.Micros, Source = last.Source }, IsFar = isFar };
                }),
            },
        };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeletePriceResponse> DeletePrice(DeletePriceRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("security_id", request.SecurityId);
        var date = read.Day("date", request.Date, "Enter a date.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var security = await LockSecurityAsync(id!.Value, ct);
        var price = await db.SecurityPrices.SingleOrDefaultAsync(p => p.SecurityId == id && p.Date == date && p.Source == PriceSource.Typed, ct) ?? throw RpcErrors.NotFound("Price");
        changes.Record(RecordTypes.Security, security.Id, "price_deleted", FieldChange.Between([new("security", security.Code), RecordedField.Date("date", price.Date), new("price", UnitText.Price(price.PriceMicros))], []));
        db.SecurityPrices.Remove(price);
        await db.SaveChangesAsync(ct);
        await CheckedAsync(security.Id, null, ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<RecordSplitResponse> RecordSplit(RecordSplitRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("security_id", request.SecurityId);
        var date = read.PastDay("date", request.Date, await theirs.LatestAsync(ct), "Enter a date.");
        if (request.NewUnits is < 1 or > SecuritySplitEntity.Most) read.Wrong("new_units", $"Enter a whole number, 1 to {SecuritySplitEntity.Most}.");
        if (request.OldUnits is < 1 or > SecuritySplitEntity.Most) read.Wrong("old_units", $"Enter a whole number, 1 to {SecuritySplitEntity.Most}.");
        else if (request.OldUnits == request.NewUnits) read.Wrong("old_units", "That would change nothing.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var security = await LockSecurityAsync(id!.Value, ct);
        if (await db.SecuritySplits.AnyAsync(s => s.SecurityId == id && s.Date == date, ct)) throw RpcErrors.Invalid("date", "There is a split on that day already. Remove it first.");
        var split = new SecuritySplitEntity { SecurityId = security.Id, Date = date!.Value, NewUnits = request.NewUnits, OldUnits = request.OldUnits };
        db.SecuritySplits.Add(split);
        changes.Record(RecordTypes.Security, security.Id, "split_recorded", FieldChange.Between([], Describe(security, split)));
        await db.SaveChangesAsync(ct);
        await CheckedAsync(security.Id, null, ct);
        await transaction.CommitAsync(ct);
        return new() { Split = ToMessage(split) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<DeleteSplitResponse> DeleteSplit(DeleteSplitRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var read = new Fields();
        var id = read.Id("security_id", request.SecurityId);
        var date = read.Day("date", request.Date, "Enter a date.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var security = await LockSecurityAsync(id!.Value, ct);
        var split = await db.SecuritySplits.SingleOrDefaultAsync(s => s.SecurityId == id && s.Date == date, ct) ?? throw RpcErrors.NotFound("Split");
        changes.Record(RecordTypes.Security, security.Id, "split_deleted", FieldChange.Between(Describe(security, split), []));
        db.SecuritySplits.Remove(split);
        await db.SaveChangesAsync(ct);
        await CheckedAsync(security.Id, null, ct);
        await transaction.CommitAsync(ct);
        return new();
    }

    private static RecordedField[] Describe(SecurityEntity security, SecuritySplitEntity split) =>
        [new("security", security.Code), RecordedField.Date("date", split.Date), new("split", $"{split.NewUnits} for {split.OldUnits}")];

    /// <summary>Records a person's price for a day, in place of the one they had. The caller saves.</summary>
    /// <returns>Whether that changes anything.</returns>
    private async Task<bool> RecordAsync(SecurityEntity security, DateOnly date, long micros, CancellationToken ct)
    {
        var price = await db.SecurityPrices.SingleOrDefaultAsync(p => p.SecurityId == security.Id && p.Date == date && p.Source == PriceSource.Typed, ct);
        if (price?.PriceMicros == micros)
        {
            // Nothing to tell anyone, but it is theirs now: taking out the report it came in leaves it.
            price.ShareReportId = null;
            return false;
        }

        // The security and the date are always kept, though they stay the same: without them nobody could tell which price this was.
        changes.Record(RecordTypes.Security, security.Id, "price_recorded",
        [
            new("security", security.Code, security.Code), new("date", RecordedField.Date("date", date).Value, RecordedField.Date("date", date).Value),
            new("price", price is null ? null : UnitText.Price(price.PriceMicros), UnitText.Price(micros)),
        ]);
        if (price is null) db.SecurityPrices.Add(price = new() { SecurityId = security.Id, Date = date, Source = PriceSource.Typed });
        (price.PriceMicros, price.ShareReportId) = (micros, null);
        return true;
    }

    /// <summary>A price as it was asked for.</summary>
    /// <param name="IsRight">The person says so, however far it is from the last.</param>
    /// <param name="Field">Where it is in the request.</param>
    private sealed record AskedPrice(DateOnly Date, long Micros, bool IsRight, string Field);

    /// <summary>In the order asked. Refuses the request when anything can't be read.</summary>
    private List<(Guid SecurityId, AskedPrice Price)> ReadPrices(Fields read, IReadOnlyCollection<RecordPriceRequest> asked, DateOnly latest)
    {
        var (seen, prices) = (new HashSet<(Guid, DateOnly)>(), new List<(Guid, AskedPrice)>());
        if (asked.Count is 0 or > MostPrices) read.Wrong("prices", asked.Count == 0 ? "Enter at least one price." : $"Enter at most {MostPrices} prices at once.");
        foreach (var (i, price) in asked.Take(MostPrices).Index())
        {
            var (id, date) = (read.Id($"prices[{i}].security_id", price.SecurityId), read.PastDay($"prices[{i}].date", price.Date, latest, "Enter a date."));
            ReadPrice(read, price.PriceMicros, $"prices[{i}].price_micros");
            if (id is not { } security || date is not { } day) continue;
            if (!seen.Add((security, day))) read.Wrong($"prices[{i}].date", "There is another price for that day.");
            prices.Add((security, new(day, price.PriceMicros, price.FarIsRight, $"prices[{i}].price_micros")));
        }

        read.ThrowIfInvalid();
        return prices;
    }

    /// <summary>Notes each price that is far from the last one, unless the person says it is right. The caller has the security locked.</summary>
    private async Task CompareAsync(Fields read, Guid securityId, IReadOnlyCollection<AskedPrice> asked, CancellationToken ct)
    {
        var compared = (await db.SecurityBooksAsync([securityId], onlyOn: null, ct))[securityId].Compare([.. asked.Select(p => (p.Date, p.Micros, p.IsRight))]);
        foreach (var price in asked.Where(p => !p.IsRight && compared[p.Date].IsFar)) read.Wrong(price.Field, FarPrice);
    }

    private static void ReadPrice(Fields read, long micros, string field = "price_micros")
    {
        if (micros is < 0 or > Whole.MostPrice) read.Wrong(field, "Enter the price of one unit, up to a million dollars.");
    }

    private sealed record SecurityDetails(SecurityExchange Exchange, string Code, string Name, SecurityKind Kind);

    private static SecurityDetails ReadSecurity(Fields read, NewSecurity asked)
    {
        var code = read.Line("code", asked.Code, SecurityEntity.CodeMax, "Enter its code.").ToUpperInvariant();
        if (!code.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')) read.Wrong("code", "Use letters, digits, dots and dashes.");
        var name = read.Line("name", asked.Name, SecurityEntity.NameMax, "Enter its name.");
        if (asked.Exchange == SecurityExchange.Unspecified || !Enum.IsDefined(asked.Exchange)) read.Wrong("exchange", "Choose where it trades.");
        if (asked.Kind == SecurityKind.Unspecified || !Enum.IsDefined(asked.Kind)) read.Wrong("security_kind", "Choose what it is.");
        return new(asked.Exchange, code, name, asked.Kind);
    }

    private async Task<SecurityEntity> LockSecurityAsync(Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM securities WHERE id = {id} FOR UPDATE", ct);
        return await db.Securities.SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw RpcErrors.NotFound("Security");
    }

    /// <summary>The one with that code, whatever else was typed about it, or a new one.</summary>
    private async Task<SecurityEntity> FindOrAddAsync(SecurityDetails asked, CancellationToken ct)
    {
        var known = await db.Securities.Where(s => s.Exchange == asked.Exchange && s.Code == asked.Code).Select(s => (Guid?)s.Id).SingleOrDefaultAsync(ct);
        if (known is { } id) return await LockSecurityAsync(id, ct);
        var security = new SecurityEntity { Id = Guid.CreateVersion7(), Exchange = asked.Exchange, Code = asked.Code, Name = asked.Name, Kind = asked.Kind };
        db.Securities.Add(security);
        changes.Record(RecordTypes.Security, security.Id, "created", FieldChange.Between([], Describe(security)));
        await SaveCodeAsync(ct);
        return security;
    }

    private async Task SaveCodeAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (RpcErrors.IsDuplicate(ex))
        {
            throw RpcErrors.Invalid("code", "Another one has this code.");
        }
    }

    private async Task<ILookup<Guid, string>> PastCodesAsync(CancellationToken ct) =>
        (await db.SecurityPastCodes.AsNoTracking().OrderByDescending(c => c.Until).ThenBy(c => c.Code).ToListAsync(ct)).ToLookup(c => c.SecurityId, c => c.Code);

    private static RecordedField[] Describe(SecurityEntity security) =>
    [
        new("code", security.Code),
        new("name", security.Name),
        new("exchange", security.Exchange == SecurityExchange.Asx ? "ASX" : "Not listed"),
        new("security_kind", security.Kind.ToString()),
        RecordedField.Date("no_longer_trades_from", security.NoLongerTradesFrom),
    ];

    private static Security ToMessage(SecurityEntity security, IEnumerable<string> pastCodes, SecurityBook book, DateOnly today) => new()
    {
        Id = security.Id.ToString(), Exchange = security.Exchange, Code = security.Code, Name = security.Name, Kind = security.Kind, NoLongerTradesFrom = security.NoLongerTradesFrom.ToProto(),
        Version = security.Version, PastCodes = { pastCodes }, LastPrice = Price(book, book.PriceOn(today), today), Held = book.Lines.Values.Any(l => l.UnitsOn(today) > 0),
    };

    /// <summary>A price as it is for a unit today.</summary>
    private static SecurityPrice? Price(SecurityBook book, PricePoint? price, DateOnly today) =>
        price is null ? null : new() { Date = price.Date.ToProto(), PriceMicros = book.PriceFor(price, today), Source = price.Source };
}
