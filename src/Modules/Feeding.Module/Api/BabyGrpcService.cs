using System.Globalization;
using System.Text.Json;
using Feeding.Contracts.V1;
using Feeding.Data;
using Feeding.Models;
using Feeding.Module.Auth;
using Feeding.Services;
using Feeding.Services.Ui;
using Foyer;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Feeding.Module.Api;

/// <summary>The profile today's app keeps as one setting. What it holds besides what's here is left as it is.</summary>
[Authorize(Policy = Policies.Member)]
internal sealed class BabyGrpcService(Records records, IDbContextFactory<FeedingContext> contexts, IRealTimeService changes) : BabyService.BabyServiceBase
{
    public override async Task<GetBabyResponse> GetBaby(GetBabyRequest request, ServerCallContext context)
    {
        await using var db = await contexts.CreateDbContextAsync(context.CancellationToken);
        return new() { Baby = ToContract(await db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == BabyProfileService.SettingsKey, context.CancellationToken)) };
    }

    [Authorize(Policy = FeedingPolicies.Baby)]
    public override async Task<UpdateBabyResponse> UpdateBaby(UpdateBabyRequest request, ServerCallContext context)
    {
        var (sent, ct) = (request.Baby ?? new(), context.CancellationToken);
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var held = await db.Database.BeginTransactionAsync(ct);
        // One at a time, the first save included, when there's no row to hold yet.
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtext('feeding.baby'))", ct);
        var row = await db.AppSettings.FromSql($"""SELECT * FROM "AppSettings" WHERE "Key" = {BabyProfileService.SettingsKey} FOR UPDATE""").FirstOrDefaultAsync(ct);
        if (row?.UpdatedAt != sent.UpdateTime?.ToDateTime()) throw Problems.Changed();
        var profile = Read(row);
        Apply(profile, sent, ToContract(row));
        // Kept to the microsecond, and always later than it was.
        var now = new DateTime(records.Now.Ticks / 10 * 10, DateTimeKind.Utc);
        if (row is null) db.AppSettings.Add(row = new() { Key = BabyProfileService.SettingsKey, CreatedAt = now });
        else if (now <= row.UpdatedAt) now = row.UpdatedAt.AddMicroseconds(1);
        (row.Value, row.UpdatedAt) = (JsonSerializer.Serialize(profile), now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Today's app saved its first at the same moment.
            throw Problems.Changed();
        }

        await held.CommitAsync(ct);
        await changes.NotifyDataChanged();
        return new() { Baby = ToContract(row) };
    }

    private void Apply(BabyProfileData profile, Baby sent, Baby was)
    {
        var problems = new Problems();
        var (name, notes) = (sent.Name.Trim(), sent.Notes.Trim());
        problems.Unless(name.Length <= 60 || name == was.Name, "name", "Use 60 characters or fewer.");
        problems.Unless(notes.Length <= 2000 || notes == was.Notes, "notes", "Use 2000 characters or fewer.");
        problems.Unless(Enum.IsDefined(sent.Sex), "sex", "Choose one.");
        problems.Unless(!sent.HasBirthWeightKg || sent.BirthWeightKg is >= 0.3 and <= 8 || was.HasBirthWeightKg && was.BirthWeightKg == sent.BirthWeightKg, "birth_weight_kg", "Use 0.3 to 8 kg.");
        problems.Unless(!sent.HasBirthLengthCm || sent.BirthLengthCm is >= 20 and <= 70 || was.HasBirthLengthCm && was.BirthLengthCm == sent.BirthLengthCm, "birth_length_cm", "Use 20 to 70 cm.");
        DateOnly? born = null;
        if (sent.BirthDate.Length > 0)
        {
            // It's already tomorrow somewhere.
            var latest = DateOnly.FromDateTime(records.Now.AddHours(14));
            if (!DateOnly.TryParseExact(sent.BirthDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) problems.Add("birth_date", "Enter a date.");
            else if (sent.BirthDate != was.BirthDate)
            {
                problems.Unless(date <= latest, "birth_date", "That day hasn't come yet.");
                problems.Unless(date >= latest.AddYears(-6), "birth_date", "Check the year.");
            }

            born = date;
        }

        problems.ThrowIfAny();
        (profile.Name, profile.Initial, profile.Notes, profile.DateOfBirth) = (name, name.Length > 0 ? new StringInfo(name).SubstringByTextElements(0, 1).ToUpperInvariant() : "", notes, born);
        profile.Sex = sent.Sex switch { BabySex.Female => "female", BabySex.Male => "male", BabySex.Other => "other", _ => "unspecified" };
        profile.BirthWeightGrams = sent.HasBirthWeightKg ? decimal.Round((decimal)sent.BirthWeightKg * 1000, 1) : null;
        profile.BirthHeightCm = sent.HasBirthLengthCm ? decimal.Round((decimal)sent.BirthLengthCm, 2) : null;
    }

    private static BabyProfileData Read(AppSetting? row)
    {
        try
        {
            return row is null ? new() : JsonSerializer.Deserialize<BabyProfileData>(row.Value) ?? new();
        }
        catch (JsonException)
        {
            // As today's app takes it: as good as nothing saved.
            return new();
        }
    }

    private static Baby ToContract(AppSetting? row)
    {
        var kept = Read(row);
        var baby = new Baby
        {
            Name = kept.Name ?? "", BirthDate = kept.DateOfBirth?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "", Notes = kept.Notes ?? "", UpdateTime = row?.UpdatedAt.ToTimestamp(),
            Sex = kept.Sex switch { "female" => BabySex.Female, "male" => BabySex.Male, "other" => BabySex.Other, _ => BabySex.Unspecified },
        };
        if (kept.BirthWeightGrams is { } grams) baby.BirthWeightKg = (double)(grams / 1000);
        if (kept.BirthHeightCm is { } length) baby.BirthLengthCm = (double)length;
        return baby;
    }
}
