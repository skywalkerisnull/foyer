using Grpc.Core;
using Prospera.Contracts.V1;
using Prospera.Forecasting;
using Prospera.Server.Infrastructure;

namespace Prospera.Server.Forecasts;

/// <summary>The tax and super figures the engine holds.</summary>
public sealed partial class ForecastGrpcService
{
    public override Task<ListTaxTablesResponse> ListTaxTables(ListTaxTablesRequest request, ServerCallContext context) =>
        Task.FromResult(new ListTaxTablesResponse { Tables = { TaxTables.Published.Select(ToMessage) } });

    private static TaxTable ToMessage(TaxYearTable t) => new()
    {
        EndsIn = t.EndsIn,
        Assumed = t.Assumed,
        Brackets = { t.Resident.Value.Select(b => new TaxBracket { OverCents = b.OverCents, RateBp = b.RateTenthsOfPercent * 10 }) },
        BracketsSource = SourceOf(t.Resident),
        MedicareLevyBp = t.MedicareBp.Value,
        MedicareLevySource = SourceOf(t.MedicareBp),
        MedicareLowerCents = t.MedicareSingle.Value.LowerCents,
        MedicareUpperCents = t.MedicareSingle.Value.UpperCents,
        MedicareThresholdsSource = SourceOf(t.MedicareSingle),
        MedicareShadeInBp = t.MedicareShadeInBp.Value,
        MedicareShadeInSource = SourceOf(t.MedicareShadeInBp),
        LowIncomeOffset = { t.Offset.Value.Bands.Select(b => new TaxOffsetBand { OverCents = b.OverCents, OffsetCents = b.OffsetCents, ReducedByBp = b.LessTenthsOfPercent * 10 }) },
        LowIncomeOffsetSource = SourceOf(t.Offset),
        SuperGuaranteeBp = t.SuperGuaranteeBp.Value,
        SuperGuaranteeSource = SourceOf(t.SuperGuaranteeBp),
        MaximumContributionBaseCents = t.MaximumContributionBaseCents.Value,
        MaximumContributionBaseSource = SourceOf(t.MaximumContributionBaseCents),
        ConcessionalCapCents = t.ConcessionalCapCents.Value,
        ConcessionalCapSource = SourceOf(t.ConcessionalCapCents),
        ContributionsTaxBp = t.ContributionsTaxBp.Value,
        ContributionsTaxSource = SourceOf(t.ContributionsTaxBp),
        WorkingOffsetMaximumCents = t.Working?.Value.MaximumCents ?? 0,
        WorkingOffsetIncomeOverCents = t.Working?.Value.IncomeOverCents ?? 0,
        WorkingOffsetSource = t.Working is { } working ? SourceOf(working) : null,
        StandardDeductionCents = t.StandardDeductionCents?.Value ?? 0,
        StandardDeductionSource = t.StandardDeductionCents is { } standard ? SourceOf(standard) : null,
    };

    private static FigureSource SourceOf<T>(Sourced<T> figure) => new()
    {
        Url = figure.SourceUrl,
        CheckedOn = figure.CheckedOn.ToProto(),
        Standing = figure.Standing switch
        {
            Standing.Confirmed => FigureStanding.Confirmed,
            Standing.SeenInExtract => FigureStanding.SeenInExtract,
            Standing.CarriedForward => FigureStanding.CarriedForward,
            _ => FigureStanding.NotVerified,
        },
        Law = figure.Law is { } law ? new() { Act = law.Act, Section = law.Section, Url = law.Url } : null,
    };
}
