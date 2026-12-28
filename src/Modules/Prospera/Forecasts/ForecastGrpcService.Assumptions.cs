using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Prospera.Contracts.V1;
using Prospera.Server.Auth;
using Prospera.Server.Data;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>What the forecast assumes.</summary>
public sealed partial class ForecastGrpcService
{
    public override async Task<GetAssumptionsResponse> GetAssumptions(GetAssumptionsRequest request, ServerCallContext context) => new()
    {
        Assumptions = ToMessage(await db.Assumptions.AsNoTracking().SingleOrDefaultAsync(context.CancellationToken) ?? new()),
        Defaults = ToMessage(new AssumptionsEntity()),
    };

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<SetAssumptionsResponse> SetAssumptions(SetAssumptionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        var asked = request.Assumptions ?? new();
        var read = new Fields();
        // The one it is stays possible when it isn't offered any more, so that the rest can be changed without it.
        var offered = Horizons.Offered(home);
        if (!offered.Contains(asked.Years) && asked.Years != (await db.Assumptions.Select(a => (int?)a.Years).SingleOrDefaultAsync(ct) ?? new AssumptionsEntity().Years))
            read.Wrong("years", $"Choose {Horizons.Words(offered)}.");
        Rate(read, "inflation_bp", asked.InflationBp);
        Rate(read, "wage_growth_bp", asked.WageGrowthBp);
        GrowthRate(read, "property_growth_bp", asked.PropertyGrowthBp);
        GrowthRate(read, "shares_growth_bp", asked.SharesGrowthBp);
        GrowthRate(read, "super_growth_bp", asked.SuperGrowthBp);
        GrowthRate(read, "vehicle_growth_bp", asked.VehicleGrowthBp);
        // Every year has the day, so not 29 February.
        if (asked.SettlementMonth is < 1 or > 12) read.Wrong("settlement_month", "Enter a month from 1 to 12.");
        else if (asked.SettlementDay < 1 || asked.SettlementDay > DateTime.DaysInMonth(2001, asked.SettlementMonth)) read.Wrong("settlement_day", "That month doesn't have this day every year.");
        read.ThrowIfInvalid();
        await current.RequireAsync(ct);

        var stored = await FindAssumptionsAsync(asked.Version, ct);
        var before = Describe(stored ?? new());
        if (stored is null) db.Assumptions.Add(stored = new());
        (stored.Years, stored.InflationBp, stored.WageGrowthBp) = (asked.Years, asked.InflationBp, asked.WageGrowthBp);
        (stored.PropertyGrowthBp, stored.SharesGrowthBp, stored.SuperGrowthBp, stored.VehicleGrowthBp) =
            (asked.PropertyGrowthBp, asked.SharesGrowthBp, asked.SuperGrowthBp, asked.VehicleGrowthBp);
        (stored.SettlementMonth, stored.SettlementDay) = (asked.SettlementMonth, asked.SettlementDay);
        var fields = FieldChange.Between(before, Describe(stored));
        if (fields.Count > 0) changes.Record(RecordTypes.Assumptions, AssumptionsEntity.OnlyId, "changed", fields);
        await SaveOnlyRowAsync(ct);
        return new() { Assumptions = ToMessage(stored) };
    }

    [Authorize(Policy = ProsperaPolicies.Change)]
    public override async Task<ResetAssumptionsResponse> ResetAssumptions(ResetAssumptionsRequest request, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        await current.RequireAsync(ct);
        if (await FindAssumptionsAsync(request.Version, ct) is { } stored)
        {
            var fields = FieldChange.Between(Describe(stored), Describe(new AssumptionsEntity()));
            if (fields.Count > 0) changes.Record(RecordTypes.Assumptions, AssumptionsEntity.OnlyId, "reset", fields);
            db.Assumptions.Remove(stored);
            await SaveOnlyRowAsync(ct);
        }

        return new() { Assumptions = ToMessage(new AssumptionsEntity()) };
    }

    private async Task<AssumptionsEntity?> FindAssumptionsAsync(uint version, CancellationToken ct)
    {
        var stored = await db.Assumptions.SingleOrDefaultAsync(ct);
        return (stored?.Version ?? 0) == version ? stored : throw RpcErrors.Stale();
    }

    private static RecordedField[] Describe(AssumptionsEntity a) =>
    [
        new("years", $"{a.Years}"),
        RecordedField.Percent("inflation", a.InflationBp),
        RecordedField.Percent("wage_growth", a.WageGrowthBp),
        RecordedField.Percent("property_growth", a.PropertyGrowthBp),
        RecordedField.Percent("shares_growth", a.SharesGrowthBp),
        RecordedField.Percent("super_growth", a.SuperGrowthBp),
        RecordedField.Percent("vehicle_growth", a.VehicleGrowthBp),
        new("tax_settlement", $"{a.SettlementDay} {System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(a.SettlementMonth)}"),
    ];

    internal static Assumptions ToMessage(AssumptionsEntity a) => new()
    {
        Years = a.Years,
        InflationBp = a.InflationBp,
        WageGrowthBp = a.WageGrowthBp,
        PropertyGrowthBp = a.PropertyGrowthBp,
        SharesGrowthBp = a.SharesGrowthBp,
        SuperGrowthBp = a.SuperGrowthBp,
        VehicleGrowthBp = a.VehicleGrowthBp,
        SettlementMonth = a.SettlementMonth,
        SettlementDay = a.SettlementDay,
        Version = a.Version,
    };
}
