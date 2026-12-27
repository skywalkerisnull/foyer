using Feeding.Contracts.V1;
using Feeding.Module.Auth;
using Feeding.Models.Measurements;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;

namespace Feeding.Module.Api;

[Authorize(Policy = Policies.Member)]
internal sealed class MeasurementGrpcService(Records records, Feeding.Services.MeasurementService measurements) : Contracts.V1.MeasurementService.MeasurementServiceBase
{
    private const string What = "Measurement";

    public override async Task<ListMeasurementsResponse> ListMeasurements(ListMeasurementsRequest request, ServerCallContext context)
    {
        var (from, to) = new Problems().Range(request.From, request.To, records.Now);
        var rows = await records.ListAsync<BaseMeasurement>(r => r.MeasurementType != "Sleep" && r.DateTime >= from && r.DateTime < to, r => r.DateTime, request.ShowDeleted, context.CancellationToken);
        return new() { Measurements = { rows.Select(ToContract) } };
    }

    public override async Task<GetMeasurementResponse> GetMeasurement(GetMeasurementRequest request, ServerCallContext context) =>
        new() { Measurement = ToContract(await records.GetAsync<BaseMeasurement>(request.Id, What, IsOne, context.CancellationToken)) };

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<CreateMeasurementResponse> CreateMeasurement(CreateMeasurementRequest request, ServerCallContext context)
    {
        var measurement = request.Measurement ?? new();
        var problems = new Problems();
        var (id, time) = (problems.ClientId(measurement.ClientId), problems.Time(measurement.Time, "time", records.Now));
        BaseMeasurement row = measurement switch
        {
            { HasTemperatureC: true } => new TemperatureMeasurement { Method = TemperatureMethod.Axillary },
            { HasWeightKg: true, HasLengthCm: true } => new GrowthMeasurement(),
            { HasLengthCm: true } => new HeightMeasurement(),
            { HasHeadCm: true, HasWeightKg: false } => new HeadCircumferenceMeasurement(),
            _ => new WeightMeasurement(),
        };
        (row.ClientId, row.DateTime) = (id, time);
        if (measurement.HasClothingGrams)
        {
            problems.Unless(measurement is { HasWeightKg: true, ClothingGrams: >= 0 and <= 2000 }, "clothing_grams", measurement.HasWeightKg ? "Use 0 to 2000 g." : "Clothes are only for a weight.");
            // Added back to the weight as it's stored, which is what the scales said.
            if (row is WeightMeasurement w) (w.IsClothed, w.ClothingWeightGrams) = (true, decimal.Round((decimal)Math.Clamp(measurement.ClothingGrams, 0, 2000), 1));
            if (row is GrowthMeasurement g) (g.IsClothed, g.ClothingWeightGrams) = (true, decimal.Round((decimal)Math.Clamp(measurement.ClothingGrams, 0, 2000), 1));
        }

        Apply(row, measurement, problems);

        async Task<BaseMeasurement> MakeAsync() => row switch
        {
            TemperatureMeasurement t => await measurements.CreateTemperatureMeasurementAsync(t),
            GrowthMeasurement g => await measurements.CreateGrowthMeasurementAsync(g),
            HeightMeasurement h => await measurements.CreateHeightMeasurementAsync(h),
            HeadCircumferenceMeasurement h => await measurements.CreateHeadCircumferenceMeasurementAsync(h),
            _ => await measurements.CreateWeightMeasurementAsync((WeightMeasurement)row),
        };

        return new() { Measurement = ToContract(await records.MakeOnceAsync<BaseMeasurement>(id, What, IsOne, MakeAsync, context.CancellationToken)) };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<UpdateMeasurementResponse> UpdateMeasurement(UpdateMeasurementRequest request, ServerCallContext context)
    {
        var measurement = request.Measurement ?? new();
        return new()
        {
            Measurement = ToContract(await records.UpdateAsync<BaseMeasurement>(measurement.Id, measurement.UpdateTime, What, IsOne, row =>
            {
                var problems = new Problems();
                row.DateTime = problems.Time(measurement.Time, "time", records.Now, required: true);
                Apply(row, measurement, problems);
            }, context.CancellationToken)),
        };
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<DeleteMeasurementResponse> DeleteMeasurement(DeleteMeasurementRequest request, ServerCallContext context)
    {
        await records.GetAsync<BaseMeasurement>(request.Id, What, IsOne, context.CancellationToken);
        await measurements.SoftDeleteMeasurementAsync(request.Id);
        return new();
    }

    [Authorize(Policy = FeedingPolicies.Log)]
    public override async Task<RestoreMeasurementResponse> RestoreMeasurement(RestoreMeasurementRequest request, ServerCallContext context)
    {
        await records.GetAsync<BaseMeasurement>(request.Id, What, IsOne, context.CancellationToken, evenDeleted: true);
        await measurements.RestoreMeasurementAsync(request.Id);
        return new() { Measurement = ToContract(await records.GetAsync<BaseMeasurement>(request.Id, What, IsOne, context.CancellationToken)) };
    }

    /// <summary>Early versions kept some sleeps as measurements.</summary>
    private static bool IsOne(BaseMeasurement row) => row is not SleepMeasurement;

    /// <summary>Changes only the figures: how it was measured, and in what clothes, stays.</summary>
    private static void Apply(BaseMeasurement row, Measurement sent, Problems problems)
    {
        var (weight, length, head, heat) = row switch
        {
            WeightMeasurement => (true, false, false, false),
            HeightMeasurement => (false, true, false, false),
            HeadCircumferenceMeasurement => (false, false, true, false),
            TemperatureMeasurement => (false, false, false, true),
            _ => (true, true, sent.HasHeadCm, false),
        };
        // What an old one holds stays as it is until it's changed, whatever may be typed now. Forms have three decimals.
        var old = row.Id == 0 ? new() : ToContract(row);
        static bool Same(double a, double b) => Math.Abs(a - b) < 0.00051;
        Figure(sent.HasWeightKg, sent.WeightKg, weight, 0.3, 40, "weight_kg", "a weight", "kg");
        Figure(sent.HasLengthCm, sent.LengthCm, length, 20, 130, "length_cm", "a length", "cm");
        Figure(sent.HasHeadCm, sent.HeadCm, head, 15, 65, "head_cm", "a head size", "cm");
        Figure(sent.HasTemperatureC, sent.TemperatureC, heat, 30, 45, "temperature_c", "a temperature", "°C");
        row.Notes = problems.Notes(sent.Notes, row.Notes, 500);
        problems.ThrowIfAny();

        switch (row)
        {
            case WeightMeasurement w when row.Id == 0 || !Same(sent.WeightKg, old.WeightKg): w.WeightGrams = Grams(sent.WeightKg) + Clothes(w.IsClothed, w.ClothingWeightGrams); break;
            case HeightMeasurement h: h.HeightCentimetres = (decimal)sent.LengthCm; break;
            case HeadCircumferenceMeasurement h: h.HeadCircumferenceCm = (decimal)sent.HeadCm; break;
            case TemperatureMeasurement t:
                t.TemperatureCelsius = (decimal)sent.TemperatureC;
                if (Sites.FirstOrDefault(s => s.Site == sent.TemperatureSite) is { Site: not TemperatureSite.Unspecified } at) t.Method = at.Method;
                break;
            case GrowthMeasurement g:
                if (row.Id == 0 || !Same(sent.WeightKg, old.WeightKg)) g.WeightGrams = Grams(sent.WeightKg) + Clothes(g.IsClothed, g.ClothingWeightGrams);
                (g.HeightCentimetres, g.HeadCircumferenceCm) = ((decimal)sent.LengthCm, sent.HasHeadCm ? (decimal)sent.HeadCm : null);
                break;
        }

        void Figure(bool given, double figure, bool wanted, double least, double most, string field, string what, string unit)
        {
            if (wanted) problems.Unless(given && (figure >= least && figure <= most || row.Id != 0 && Same(figure, field switch { "weight_kg" => old.WeightKg, "length_cm" => old.LengthCm, "head_cm" => old.HasHeadCm ? old.HeadCm : -1, _ => old.TemperatureC })), field, given ? $"Use {least} to {most} {unit}." : $"Enter {what}.");
            else problems.Unless(!given, field, row is TemperatureMeasurement || field == "temperature_c" ? "Record a temperature on its own."
                : field == "head_cm" && row is HeightMeasurement { Id: 0 } ? "Add the weight too, or record this on its own."
                : field == "head_cm" && row is WeightMeasurement && sent.HasWeightKg ? "Add the length too, or record this on its own." : $"This has no {what[2..]} to change. Record {what} as well.");
        }
    }

    private static readonly (TemperatureSite Site, TemperatureMethod Method)[] Sites =
    [
        (TemperatureSite.UnderArm, TemperatureMethod.Axillary), (TemperatureSite.Mouth, TemperatureMethod.Oral), (TemperatureSite.Ear, TemperatureMethod.Ear),
        (TemperatureSite.Forehead, TemperatureMethod.Temporal), (TemperatureSite.Bottom, TemperatureMethod.Rectal), (TemperatureSite.NoContact, TemperatureMethod.NonContactInfrared),
    ];

    private static decimal Grams(double kg) => decimal.Round((decimal)kg * 1000m, 1);
    private static decimal Clothes(bool clothed, decimal? grams) => clothed ? grams ?? 0 : 0;

    public static string Name(BaseMeasurement row) => row switch
    {
        WeightMeasurement => "Weight", HeightMeasurement => "Length", HeadCircumferenceMeasurement => "Head", TemperatureMeasurement => "Temperature", _ => "Weight and length",
    };

    public static Measurement ToContract(BaseMeasurement row)
    {
        var m = new Measurement { Id = row.Id, Time = row.DateTime.ToTimestamp(), Notes = row.Notes ?? "", UpdateTime = Records.Version(row).ToTimestamp(), ClientId = row.ClientId?.ToString() ?? "", Deleted = row.IsDeleted };
        switch (row)
        {
            case WeightMeasurement w:
                m.WeightKg = (double)w.NetWeightKilograms;
                if (Clothes(w.IsClothed, w.ClothingWeightGrams) is > 0 and var off) m.ClothingGrams = (double)off;
                break;
            case HeightMeasurement h: m.LengthCm = (double)h.HeightCentimetres; break;
            case HeadCircumferenceMeasurement h: m.HeadCm = (double)h.HeadCircumferenceCm; break;
            case TemperatureMeasurement t: (m.TemperatureC, m.TemperatureSite) = ((double)t.TemperatureCelsius, Sites.FirstOrDefault(s => s.Method == t.Method).Site); break;
            case GrowthMeasurement g:
                (m.WeightKg, m.LengthCm) = ((double)g.NetWeightKilograms, (double)g.HeightCentimetres);
                if (g.HeadCircumferenceCm is { } head) m.HeadCm = (double)head;
                if (Clothes(g.IsClothed, g.ClothingWeightGrams) is > 0 and var worn) m.ClothingGrams = (double)worn;
                break;
        }

        return m;
    }
}
