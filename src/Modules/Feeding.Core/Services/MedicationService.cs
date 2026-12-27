using Feeding.Data;
using Feeding.Models.Medications;
using Microsoft.EntityFrameworkCore;

namespace Feeding.Services;

public enum MedicineState
{
    Safe,         // OK to give now
    Waiting,      // Interval not elapsed since last dose
    MaxReached    // Max doses for the rolling period reached
}

public class MedicineStatus
{
    public Medicine Medicine { get; set; } = null!;
    public DateTime? LastDoseAt { get; set; }
    public TimeSpan? TimeSinceLastDose { get; set; }
    public TimeSpan? TimeUntilNextDose { get; set; }
    public int DosesInPeriod { get; set; }
    public DateTime? PeriodResetsAt { get; set; }
    public MedicineState State { get; set; }
}

public class MedicationService
{
    private readonly IDbContextFactory<FeedingContext> _contextFactory;
    private readonly IRealTimeService _realTimeService;
    private readonly ILogger<MedicationService> _logger;
    private readonly SubmissionDedupService? _dedup;

    public MedicationService(
        IDbContextFactory<FeedingContext> contextFactory,
        IRealTimeService realTimeService,
        ILogger<MedicationService> logger,
        SubmissionDedupService? dedup = null)
    {
        _contextFactory = contextFactory;
        _realTimeService = realTimeService;
        _logger = logger;
        _dedup = dedup;
    }

    private Task<T> WithNonceAsync<T>(string op, Guid? key, Func<Task<T>> create) where T : class =>
        _dedup is null ? create() : _dedup.RunIdempotentAsync(op, key, create);

    // ── Medicines ────────────────────────────────────────────────────────────

    public async Task<List<Medicine>> GetActiveMedicinesAsync()
    {
        using var db = _contextFactory.CreateDbContext();
        return await db.Medicines
            .Where(m => m.IsActive)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .ToListAsync();
    }

    public async Task<List<Medicine>> GetAllMedicinesAsync()
    {
        using var db = _contextFactory.CreateDbContext();
        return await db.Medicines
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .ToListAsync();
    }

    public async Task<Medicine?> GetMedicineAsync(int id)
    {
        using var db = _contextFactory.CreateDbContext();
        return await db.Medicines.FirstOrDefaultAsync(m => m.Id == id);
    }

    public async Task<Medicine> CreateMedicineAsync(Medicine medicine)
    {
        using var db = _contextFactory.CreateDbContext();
        medicine.Name = medicine.Name.Trim();
        medicine.CreatedAt = DateTime.UtcNow;
        db.Medicines.Add(medicine);
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
        _logger.LogInformation("Created medicine {Name}", medicine.Name);
        return medicine;
    }

    public async Task UpdateMedicineAsync(Medicine medicine)
    {
        using var db = _contextFactory.CreateDbContext();
        var existing = await db.Medicines.FirstOrDefaultAsync(m => m.Id == medicine.Id);
        if (existing == null) return;

        existing.Name = medicine.Name.Trim();
        existing.IntervalHours = medicine.IntervalHours;
        existing.MaxDosesPerPeriod = medicine.MaxDosesPerPeriod;
        existing.PeriodHours = medicine.PeriodHours;
        existing.Notes = medicine.Notes;
        existing.IsActive = medicine.IsActive;
        existing.SortOrder = medicine.SortOrder;
        existing.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task DeleteMedicineAsync(int id)
    {
        using var db = _contextFactory.CreateDbContext();
        var medicine = await db.Medicines.FirstOrDefaultAsync(m => m.Id == id);
        if (medicine == null) return;

        medicine.IsDeleted = true;
        medicine.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
        _logger.LogInformation("Soft-deleted medicine {Id}", id);
    }

    public async Task RestoreMedicineAsync(int id)
    {
        using var db = _contextFactory.CreateDbContext();
        var medicine = await db.Medicines.IgnoreQueryFilters().FirstOrDefaultAsync(m => m.Id == id);
        if (medicine == null) return;

        medicine.IsDeleted = false;
        medicine.DeletedAt = null;
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    // ── Doses ────────────────────────────────────────────────────────────────

    public Task<MedicationDose> LogDoseAsync(
        int medicineId,
        DateTime administeredAtUtc,
        string? notes = null,
        Guid? submissionKey = null,
        Guid? clientId = null) =>
        WithNonceAsync("dose", submissionKey, async () =>
        {
            using var db = _contextFactory.CreateDbContext();
            var dose = new MedicationDose
            {
                MedicineId = medicineId,
                ClientId = clientId,
                AdministeredAt = DateTime.SpecifyKind(administeredAtUtc, DateTimeKind.Utc),
                Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            db.MedicationDoses.Add(dose);
            await db.SaveChangesAsync();
            await _realTimeService.NotifyDataChanged();
            _logger.LogInformation("Logged dose {DoseId} for medicine {MedicineId} at {At}",
                dose.Id, medicineId, dose.AdministeredAt);
            return dose;
        });

    public async Task UpdateDoseAsync(int doseId, DateTime administeredAtUtc, string? notes)
    {
        using var db = _contextFactory.CreateDbContext();
        var dose = await db.MedicationDoses.FirstOrDefaultAsync(d => d.Id == doseId);
        if (dose == null) return;

        dose.AdministeredAt = DateTime.SpecifyKind(administeredAtUtc, DateTimeKind.Utc);
        dose.UpdatedAt = DateTime.UtcNow;
        dose.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    /// <summary>
    /// Updates a dose's medicine, administered time, and notes in one call.
    /// Used by the polymorphic DetailSheet which lets the user reassign a
    /// dose to a different medicine.
    /// </summary>
    public async Task UpdateDoseAsync(int doseId, int medicineId, DateTime administeredAtUtc, string? notes)
    {
        using var db = _contextFactory.CreateDbContext();
        var dose = await db.MedicationDoses.FirstOrDefaultAsync(d => d.Id == doseId);
        if (dose == null) return;

        dose.MedicineId = medicineId;
        dose.AdministeredAt = DateTime.SpecifyKind(administeredAtUtc, DateTimeKind.Utc);
        dose.UpdatedAt = DateTime.UtcNow;
        dose.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task DeleteDoseAsync(int doseId)
    {
        using var db = _contextFactory.CreateDbContext();
        var dose = await db.MedicationDoses.FirstOrDefaultAsync(d => d.Id == doseId);
        if (dose == null) return;

        dose.IsDeleted = true;
        dose.DeletedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    public async Task<List<MedicationDose>> GetRecentDosesAsync(int medicineId, int take = 20)
    {
        using var db = _contextFactory.CreateDbContext();
        return await db.MedicationDoses
            .Where(d => d.MedicineId == medicineId)
            .OrderByDescending(d => d.AdministeredAt)
            .Take(take)
            .ToListAsync();
    }

    public async Task<List<MedicationDose>> GetDosesInRangeAsync(DateTime fromUtc, DateTime toUtc, bool includeDeleted = false)
    {
        using var db = _contextFactory.CreateDbContext();
        var query = db.MedicationDoses.AsQueryable();
        if (includeDeleted) query = query.IgnoreQueryFilters();
        return await query
            .Include(d => d.Medicine)
            .Where(d => d.AdministeredAt >= fromUtc && d.AdministeredAt <= toUtc)
            .OrderByDescending(d => d.AdministeredAt)
            .ToListAsync();
    }

    public async Task RestoreDoseAsync(int doseId)
    {
        using var db = _contextFactory.CreateDbContext();
        var dose = await db.MedicationDoses.IgnoreQueryFilters()
            .FirstOrDefaultAsync(d => d.Id == doseId);
        if (dose == null) return;

        dose.IsDeleted = false;
        dose.DeletedAt = null;
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    // ── Status ───────────────────────────────────────────────────────────────

    public async Task<List<MedicineStatus>> GetActiveStatusesAsync()
    {
        using var db = _contextFactory.CreateDbContext();
        var meds = await db.Medicines
            .Where(m => m.IsActive)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .ToListAsync();

        if (meds.Count == 0) return new List<MedicineStatus>();

        var now = DateTime.UtcNow;
        var ids = meds.Select(m => m.Id).ToList();

        var windowStart = now.AddHours(-meds.Max(WindowHours));

        var recentDoses = await db.MedicationDoses
            .Where(d => ids.Contains(d.MedicineId) && d.AdministeredAt >= windowStart)
            .ToListAsync();

        var dosesByMedicine = recentDoses
            .GroupBy(d => d.MedicineId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.AdministeredAt).ToList());

        var result = new List<MedicineStatus>(meds.Count);
        foreach (var med in meds)
        {
            dosesByMedicine.TryGetValue(med.Id, out var doses);
            result.Add(BuildStatus(med, doses ?? new List<MedicationDose>(), now));
        }
        return result;
    }

    public async Task<MedicineStatus?> GetStatusAsync(int medicineId)
    {
        using var db = _contextFactory.CreateDbContext();
        var med = await db.Medicines.FirstOrDefaultAsync(m => m.Id == medicineId);
        if (med == null) return null;

        var now = DateTime.UtcNow;
        var windowStart = now.AddHours(-WindowHours(med));

        var doses = await db.MedicationDoses
            .Where(d => d.MedicineId == medicineId && d.AdministeredAt >= windowStart)
            .OrderByDescending(d => d.AdministeredAt)
            .ToListAsync();

        return BuildStatus(med, doses, now);
    }

    /// <summary>How far back a dose can still matter: to the interval, the period, or the day's count.</summary>
    private static int WindowHours(Medicine med) => Math.Max(24, Math.Max(med.IntervalHours, med.PeriodHours ?? 0));

    internal static MedicineStatus BuildStatus(Medicine med, List<MedicationDose> recentDoses, DateTime now)
    {
        var status = new MedicineStatus { Medicine = med };

        var last = recentDoses.FirstOrDefault();
        if (last != null)
        {
            status.LastDoseAt = last.AdministeredAt;
            status.TimeSinceLastDose = now - last.AdministeredAt;

            var nextAllowed = last.AdministeredAt.AddHours(med.IntervalHours);
            if (nextAllowed > now)
                status.TimeUntilNextDose = nextAllowed - now;
        }

        if (med.PeriodHours is int periodHours && med.MaxDosesPerPeriod is int max)
        {
            var periodStart = now.AddHours(-periodHours);
            var dosesInPeriod = recentDoses.Where(d => d.AdministeredAt >= periodStart).ToList();
            status.DosesInPeriod = dosesInPeriod.Count;

            if (dosesInPeriod.Count >= max)
            {
                // Another is allowed once enough have aged out to leave fewer than the most: the oldest, or more if too many were given.
                var lastToLeave = dosesInPeriod.OrderBy(d => d.AdministeredAt).ElementAt(dosesInPeriod.Count - max);
                status.PeriodResetsAt = lastToLeave.AdministeredAt.AddHours(periodHours);
                status.State = MedicineState.MaxReached;
                return status;
            }
        }
        else
        {
            status.DosesInPeriod = recentDoses.Count(d => d.AdministeredAt >= now.AddHours(-24));
        }

        status.State = status.TimeUntilNextDose.HasValue ? MedicineState.Waiting : MedicineState.Safe;
        return status;
    }
}
