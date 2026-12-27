using Feeding.Data;
using Feeding.Models;
using Feeding.Models.Medications;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services;

/// <summary>
/// Seeds default medicines (e.g. Panadol).
/// Bump <see cref="CurrentVersion"/> to top up new defaults without touching user data.
/// </summary>
public static class MedicationDataSeeder
{
    private const string SeedName       = "MedicationData";
    private const int    CurrentVersion = 1;

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope    = services.CreateScope();
        var factory        = scope.ServiceProvider.GetRequiredService<IDbContextFactory<FeedingContext>>();
        await using var db = await factory.CreateDbContextAsync();

        var history = await db.SeedHistory.FirstOrDefaultAsync(h => h.SeedName == SeedName);
        if (history != null && history.Version >= CurrentVersion) return;

        var defaults = new (string Name, int IntervalHours, int? MaxDosesPerPeriod, int? PeriodHours, string? Notes, int SortOrder)[]
        {
            ("Panadol", 4, 4, 24, "Paracetamol — 4-hourly, max 4 doses in 24 hours. Do not give for more than 48 hours without medical advice.", 0),
        };

        var existing = await db.Medicines
            .IgnoreQueryFilters([FeedingContext.Deleted])
            .ToDictionaryAsync(m => m.Name);

        foreach (var def in defaults)
        {
            if (existing.ContainsKey(def.Name)) continue;

            db.Medicines.Add(new Medicine
            {
                Name              = def.Name,
                IntervalHours     = def.IntervalHours,
                MaxDosesPerPeriod = def.MaxDosesPerPeriod,
                PeriodHours       = def.PeriodHours,
                Notes             = def.Notes,
                SortOrder         = def.SortOrder,
                IsActive          = true,
                CreatedAt         = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync();

        if (history == null)
            db.SeedHistory.Add(new SeedHistory { SeedName = SeedName, Version = CurrentVersion, AppliedAt = DateTime.UtcNow });
        else
            history.Version = CurrentVersion;

        await db.SaveChangesAsync();
    }
}
