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

/// <summary>Why a dose then would be wrong: another within the hours between them, or more than the most in its period (0 when it isn't).</summary>
public sealed record DoseClash(Medicine Medicine, DateTime? Near, int Given);

/// <summary>When two medicines are one: by name, whatever its capitals and spaces. Two brands of one drug can't be known.</summary>
public static partial class MedicineNames
{
    public static string Key(string name) => string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>"Vitamin D", and as drops are labelled: "Vit D3", "Vitamin D drops".</summary>
    public static bool IsVitaminD(string name) => VitaminD().IsMatch(name);

    [System.Text.RegularExpressions.GeneratedRegex(@"\bvit(amin)?\.?[\s-]*d3?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex VitaminD();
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
        var medicine = await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(m => m.Id == id);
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
        if (includeDeleted) query = query.IgnoreQueryFilters([FeedingContext.Deleted]);
        return await query
            .Include(d => d.Medicine)
            .Where(d => d.AdministeredAt >= fromUtc && d.AdministeredAt <= toUtc)
            .OrderByDescending(d => d.AdministeredAt)
            .ToListAsync();
    }

    public async Task RestoreDoseAsync(int doseId)
    {
        using var db = _contextFactory.CreateDbContext();
        var dose = await db.MedicationDoses.IgnoreQueryFilters([FeedingContext.Deleted])
            .FirstOrDefaultAsync(d => d.Id == doseId);
        if (dose == null) return;

        dose.IsDeleted = false;
        dose.DeletedAt = null;
        await db.SaveChangesAsync();
        await _realTimeService.NotifyDataChanged();
    }

    // ── Status ───────────────────────────────────────────────────────────────

    /// <summary>How far ahead of the server a phone's clock may be. A dose timed there is taken, so it counts from the moment it is.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromMinutes(5);

    public async Task<List<MedicineStatus>> GetActiveStatusesAsync()
    {
        using var db = _contextFactory.CreateDbContext();
        var meds = await db.Medicines
            .Where(m => m.IsActive)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Name)
            .ToListAsync();

        if (meds.Count == 0) return new List<MedicineStatus>();

        var now = DateTime.UtcNow;
        var given = await GivenAsync(db, meds, now.AddHours(-meds.Max(WindowHours)), now + Ahead);
        var result = new List<MedicineStatus>(meds.Count);
        foreach (var med in meds) result.Add(BuildStatus(med, given[med.Id], now));
        return result;
    }

    public async Task<MedicineStatus?> GetStatusAsync(int medicineId)
    {
        using var db = _contextFactory.CreateDbContext();
        var med = await db.Medicines.FirstOrDefaultAsync(m => m.Id == medicineId);
        if (med == null) return null;

        var now = DateTime.UtcNow;
        return BuildStatus(med, (await GivenAsync(db, [med], now.AddHours(-WindowHours(med)), now + Ahead))[med.Id], now);
    }

    /// <summary>
    /// When each was given, newest first, by its name and not only its record: one deleted and added again, or recorded twice, is still the
    /// same medicine to the baby. Vitamin D ticked on a feed is a dose of a medicine called that.
    /// </summary>
    private static async Task<Dictionary<int, List<DateTime>>> GivenAsync(FeedingContext db, List<Medicine> meds, DateTime from, DateTime to, int? except = null, int? exceptFeed = null)
    {
        var called = (await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).Select(m => new { m.Id, m.Name }).ToListAsync()).ToLookup(m => MedicineNames.Key(m.Name), m => m.Id);
        var ids = meds.SelectMany(m => called[MedicineNames.Key(m.Name)]).Distinct().ToList();
        var doses = await db.MedicationDoses
            .Where(d => ids.Contains(d.MedicineId) && d.AdministeredAt >= from && d.AdministeredAt <= to && d.Id != except)
            .Select(d => new { d.MedicineId, d.AdministeredAt }).ToListAsync();
        var feeds = meds.Any(m => MedicineNames.IsVitaminD(m.Name))
            ? await db.FeedingEntries.Where(e => e.VitaminDAdministered && e.DateTime >= from && e.DateTime <= to && e.Id != exceptFeed).Select(e => e.DateTime).ToListAsync()
            : [];
        // Before all that matters, the last there was: "never given" is only said when it's so.
        var before = await db.MedicationDoses.Where(d => ids.Contains(d.MedicineId) && d.AdministeredAt < from).GroupBy(d => d.MedicineId)
            .Select(g => new { MedicineId = g.Key, AdministeredAt = g.Max(d => d.AdministeredAt) }).ToListAsync();
        if (meds.Any(m => MedicineNames.IsVitaminD(m.Name)) && await db.FeedingEntries.Where(e => e.VitaminDAdministered && e.DateTime < from).MaxAsync(e => (DateTime?)e.DateTime) is { } fed) feeds.Add(fed);
        return meds.ToDictionary(m => m.Id, m =>
        {
            var same = called[MedicineNames.Key(m.Name)].ToHashSet();
            return doses.Concat(before).Where(d => same.Contains(d.MedicineId)).Select(d => d.AdministeredAt).Concat(MedicineNames.IsVitaminD(m.Name) ? feeds : []).OrderDescending().ToList();
        });
    }

    /// <summary>What's against giving this medicine then, or null. <paramref name="except"/> is a dose already recorded, asked about itself, and <paramref name="exceptFeed"/> a feed it was ticked on.</summary>
    public async Task<DoseClash?> GetClashAsync(int medicineId, DateTime at, int? except = null, int? exceptFeed = null)
    {
        using var db = _contextFactory.CreateDbContext();
        var med = await db.Medicines.IgnoreQueryFilters([FeedingContext.Deleted]).FirstOrDefaultAsync(m => m.Id == medicineId);
        if (med is null) return null;
        var hours = WindowHours(med);
        return Clash(med, (await GivenAsync(db, [med], at.AddHours(-hours), at.AddHours(hours), except, exceptFeed))[med.Id], at);
    }

    /// <summary>The same for vitamin D ticked on a feed: null too when no medicine is called that, as then there's no rule.</summary>
    public async Task<DoseClash?> GetVitaminDClashAsync(DateTime at, int? exceptFeed = null)
    {
        List<Medicine> all;
        using (var db = _contextFactory.CreateDbContext()) all = await db.Medicines.OrderBy(m => m.Id).ToListAsync();
        foreach (var med in all.Where(m => MedicineNames.IsVitaminD(m.Name)))
            if (await GetClashAsync(med.Id, at, exceptFeed: exceptFeed) is { } clash) return clash;
        return null;
    }

    internal static DoseClash? Clash(Medicine med, IReadOnlyList<DateTime> others, DateTime at)
    {
        // To the minute, as forms say it and people read it: "wait until 14:00" is over at 14:00.
        static DateTime Minute(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerMinute, t.Kind);
        at = Minute(at);
        // Before it or after: one put in late can be too near what was given since.
        var near = others.Select(Minute).Where(o => (o - at).Duration() < TimeSpan.FromHours(med.IntervalHours)).OrderBy(o => (o - at).Duration()).Select(o => (DateTime?)o).FirstOrDefault();
        var most = 0;
        if (med is { PeriodHours: { } period, MaxDosesPerPeriod: { } max })
        {
            var all = others.Select(Minute).Append(at).ToList();
            most = all.Where(start => start <= at && start > at.AddHours(-period)).Max(start => all.Count(t => t >= start && t < start.AddHours(period)));
            if (most <= max) most = 0;
        }

        return near is null && most == 0 ? null : new(med, near, most);
    }

    /// <summary>How far back a dose can still matter: to the interval, the period, or the day's count.</summary>
    private static int WindowHours(Medicine med) => Math.Max(24, Math.Max(med.IntervalHours, med.PeriodHours ?? 0));

    internal static MedicineStatus BuildStatus(Medicine med, List<DateTime> recentDoses, DateTime now)
    {
        var status = new MedicineStatus { Medicine = med };

        if (recentDoses.Count > 0)
        {
            var last = recentDoses[0];
            status.LastDoseAt = last;
            status.TimeSinceLastDose = last > now ? TimeSpan.Zero : now - last;

            var nextAllowed = last.AddHours(med.IntervalHours);
            if (nextAllowed > now)
                status.TimeUntilNextDose = nextAllowed - now;
        }

        if (med.PeriodHours is int periodHours && med.MaxDosesPerPeriod is int max)
        {
            var periodStart = now.AddHours(-periodHours);
            var dosesInPeriod = recentDoses.Where(d => d >= periodStart).ToList();
            status.DosesInPeriod = dosesInPeriod.Count;

            if (dosesInPeriod.Count >= max)
            {
                // Another is allowed once enough have aged out to leave fewer than the most: the oldest, or more if too many were given.
                var lastToLeave = dosesInPeriod.Order().ElementAt(dosesInPeriod.Count - max);
                status.PeriodResetsAt = lastToLeave.AddHours(periodHours);
                status.State = MedicineState.MaxReached;
                return status;
            }
        }
        else
        {
            status.DosesInPeriod = recentDoses.Count(d => d >= now.AddHours(-24));
        }

        status.State = status.TimeUntilNextDose.HasValue ? MedicineState.Waiting : MedicineState.Safe;
        return status;
    }
}
