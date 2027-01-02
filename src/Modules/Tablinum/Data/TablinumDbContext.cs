using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Tablinum.Data;

/// <summary>Tablinum's own schema. People are Foyer's: a row here points at <c>home.people</c>, which the migration says, not this model.</summary>
public sealed partial class TablinumDbContext(DbContextOptions<TablinumDbContext> options) : PartDbContext(options)
{
    public DbSet<ThingEntity> Things => Set<ThingEntity>();
    public DbSet<PaperEntity> Papers => Set<PaperEntity>();
    public DbSet<PaperFileEntity> PaperFiles => Set<PaperFileEntity>();
    public DbSet<JobEntity> Jobs => Set<JobEntity>();
    public DbSet<JobUseEntity> JobUses => Set<JobUseEntity>();
    public DbSet<ConsumableEntity> Consumables => Set<ConsumableEntity>();
    public DbSet<PurchaseEntity> Purchases => Set<PurchaseEntity>();
    public DbSet<WorkEntity> Work => Set<WorkEntity>();
    public DbSet<WorkUseEntity> WorkUses => Set<WorkUseEntity>();
    public DbSet<TradeEntity> Trades => Set<TradeEntity>();
    public DbSet<BookingEntity> Bookings => Set<BookingEntity>();
    public DbSet<JobThingEntity> JobThings => Set<JobThingEntity>();
    public DbSet<RoomEntity> Rooms => Set<RoomEntity>();
    public DbSet<RoomCheckEntity> RoomChecks => Set<RoomCheckEntity>();
    public DbSet<BatteryChangeEntity> BatteryChanges => Set<BatteryChangeEntity>();
    public DbSet<RoundBeforeMoveEntity> RoundsBeforeMove => Set<RoundBeforeMoveEntity>();

    /// <summary>The filter that hides what was left with a home they've moved out of.</summary>
    public const string Here = "here";

    protected override void OnPartModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(TablinumModule.Id);
        model.Entity<ThingEntity>(e =>
        {
            e.ToTable("things");
            e.Property(t => t.Name).HasMaxLength(80);
            e.Property(t => t.Place).HasMaxLength(60);
            foreach (var p in (string[])[nameof(ThingEntity.Make), nameof(ThingEntity.Model), nameof(ThingEntity.Serial), nameof(ThingEntity.BoughtFrom)]) e.Property(p).HasMaxLength(80);
            e.Property(t => t.Notes).HasMaxLength(2000);
        });
        model.Entity<PaperEntity>(e =>
        {
            e.ToTable("papers");
            e.Property(p => p.Name).HasMaxLength(120);
            e.Property(p => p.ContentType).HasMaxLength(40);
            e.HasOne(p => p.Thing).WithMany(t => t.Papers).HasForeignKey(p => p.ThingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Work).WithMany().HasForeignKey(p => p.WorkId).OnDelete(DeleteBehavior.SetNull);
        });
        // Apart from the paper, so listing papers never reads a file.
        model.Entity<PaperFileEntity>(e =>
        {
            e.ToTable("paper_files");
            e.HasKey(f => f.PaperId);
            e.HasOne<PaperEntity>().WithOne().HasForeignKey<PaperFileEntity>(f => f.PaperId);
        });
        model.Entity<JobEntity>(e =>
        {
            e.ToTable("jobs", t => t.HasCheckConstraint("ck_jobs_schedule", "(every_weeks IS NOT NULL)::int + (every_months IS NOT NULL)::int + (year_month IS NOT NULL AND year_day IS NOT NULL)::int + once::int + when_needed::int = 1"));
            e.Ignore(j => j.Rhythm);
            e.Ignore(j => j.Booking);
            e.Ignore(j => j.Day);
            e.Ignore(j => j.IsOver);
            e.Ignore(j => j.IsRound);
            e.Property(j => j.Place).HasMaxLength(60).HasDefaultValue("");
            e.HasOne<RoomEntity>().WithMany().HasForeignKey(j => j.RoomId).OnDelete(DeleteBehavior.SetNull);
            e.Property(j => j.Name).HasMaxLength(80);
            e.Property(j => j.Tools).HasMaxLength(300);
            e.HasOne(j => j.Thing).WithMany(t => t.Jobs).HasForeignKey(j => j.ThingId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(j => j.NextDue);
            e.HasIndex(j => j.PersonId);
        });
        model.Entity<JobUseEntity>(e =>
        {
            e.ToTable("job_uses", t => t.HasCheckConstraint("ck_job_uses_amount", "amount > 0"));
            e.HasKey(u => new { u.JobId, u.ConsumableId });
            e.HasOne(u => u.Job).WithMany(j => j.Uses).HasForeignKey(u => u.JobId);
            e.HasOne(u => u.Consumable).WithMany(c => c.Uses).HasForeignKey(u => u.ConsumableId);
        });
        model.Entity<BookingEntity>(e =>
        {
            e.ToTable("bookings", t => t.HasCheckConstraint("ck_bookings_times", "until IS NULL OR (\"from\" IS NOT NULL AND until >= \"from\")"));
            e.Property(b => b.Note).HasMaxLength(300);
            e.HasOne(b => b.Job).WithMany(j => j.Bookings).HasForeignKey(b => b.JobId);
            e.HasOne<WorkEntity>().WithMany().HasForeignKey(b => b.WorkId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(b => b.Trade).WithMany().HasForeignKey(b => b.TradeId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<JobThingEntity>(e =>
        {
            e.ToTable("job_things");
            e.HasKey(a => new { a.JobId, a.ThingId });
            e.HasOne(a => a.Job).WithMany(j => j.Also).HasForeignKey(a => a.JobId);
            e.HasOne(a => a.Thing).WithMany().HasForeignKey(a => a.ThingId);
        });
        model.Entity<RoomEntity>(e =>
        {
            e.ToTable("rooms", t => t.HasCheckConstraint("ck_rooms_battery_count", "battery_count >= 0"));
            e.Property(r => r.Name).HasMaxLength(60);
            e.Property(r => r.Note).HasMaxLength(200);
            e.HasOne(r => r.Thing).WithMany(t => t.Rooms).HasForeignKey(r => r.ThingId);
            e.HasOne(r => r.Battery).WithMany(c => c.Rooms).HasForeignKey(r => r.BatteryId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<RoomCheckEntity>(e =>
        {
            e.ToTable("room_checks");
            e.Property(c => c.Note).HasMaxLength(60);
            e.HasOne<JobEntity>().WithMany().HasForeignKey(c => c.JobId);
            e.HasOne<RoomEntity>().WithMany().HasForeignKey(c => c.RoomId);
            e.HasOne<WorkEntity>().WithMany().HasForeignKey(c => c.WorkId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<JobEntity>().WithMany().HasForeignKey(c => c.MadeJobId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<BatteryChangeEntity>(e =>
        {
            e.ToTable("battery_changes");
            e.HasOne(c => c.Room).WithMany(r => r.Changes).HasForeignKey(c => c.RoomId);
            e.HasOne<WorkEntity>().WithMany().HasForeignKey(c => c.WorkId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RoomCheckEntity>().WithMany().HasForeignKey(c => c.CheckId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ConsumableEntity>().WithMany().HasForeignKey(c => c.ConsumableId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<ConsumableEntity>(e =>
        {
            e.ToTable("consumables", t => t.HasCheckConstraint("ck_consumables_remaining", "remaining >= 0"));
            e.Property(c => c.Name).HasMaxLength(80);
            e.Property(c => c.Size).HasMaxLength(80);
            e.Property(c => c.NameKey).HasMaxLength(200);
            e.Property(c => c.Note).HasMaxLength(300);
            e.HasIndex(c => c.NameKey).IsUnique();
        });
        model.Entity<PurchaseEntity>(e =>
        {
            e.ToTable("purchases");
            e.HasOne<ConsumableEntity>().WithMany().HasForeignKey(p => p.ConsumableId);
        });
        model.Entity<WorkEntity>(e =>
        {
            e.ToTable("work", t => t.HasCheckConstraint("ck_work_cost", "cost_cents >= 0"));
            e.Property(w => w.What).HasMaxLength(80);
            e.Property(w => w.PersonName).HasMaxLength(40);
            e.Property(w => w.TradeName).HasMaxLength(80);
            e.Property(w => w.Note).HasMaxLength(1000);
            e.Property(w => w.Place).HasMaxLength(60).HasDefaultValue("");
            e.Property(w => w.RoomsLeft).HasDefaultValueSql("'{}'::text[]");
            e.HasOne(w => w.Thing).WithMany().HasForeignKey(w => w.ThingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<JobEntity>().WithMany(j => j.Work).HasForeignKey(w => w.JobId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<TradeEntity>().WithMany(t => t.Work).HasForeignKey(w => w.TradeId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(w => w.DoneOn);
            e.HasIndex(w => w.PersonId);
            e.HasIndex(w => w.RecordedBy);
        });
        model.Entity<WorkUseEntity>(e =>
        {
            e.ToTable("work_uses");
            e.HasKey(u => new { u.WorkId, u.ConsumableId });
            e.HasOne<WorkEntity>().WithMany(w => w.Uses).HasForeignKey(u => u.WorkId);
            e.HasOne<ConsumableEntity>().WithMany().HasForeignKey(u => u.ConsumableId);
        });
        model.Entity<TradeEntity>(e =>
        {
            e.ToTable("trades");
            e.Property(t => t.Name).HasMaxLength(80);
            e.Property(t => t.Does).HasMaxLength(60);
            e.Property(t => t.Phone).HasMaxLength(30);
            e.Property(t => t.Note).HasMaxLength(1000);
        });
        AddBins(model);
        model.Entity<RoundBeforeMoveEntity>(e =>
        {
            e.ToTable("rounds_before_move");
            e.HasKey(r => new { r.MoveId, r.JobId });
            e.HasOne<JobEntity>().WithMany().HasForeignKey(r => r.JobId);
            e.HasOne<ThingEntity>().WithMany().HasForeignKey(r => r.ThingId);
        });
        model.HasMoving();
        model.HasTakenBack();
        MayBeLeft<ThingEntity>();
        MayBeLeft<PaperEntity>();
        MayBeLeft<JobEntity>();
        MayBeLeft<RoomEntity>();
        MayBeLeft<WorkEntity>();
        MayBeLeft<TradeEntity>();
        MayBeLeft<BinEntity>();
        // What belongs to one of those goes with it.
        model.Entity<JobUseEntity>().HasQueryFilter(Here, u => u.Job.LeftWith == null);
        model.Entity<BookingEntity>().HasQueryFilter(Here, b => b.Job.LeftWith == null);
        model.Entity<JobThingEntity>().HasQueryFilter(Here, a => a.Job.LeftWith == null && a.Thing.LeftWith == null);
        model.Entity<BinChangeEntity>().HasQueryFilter(Here, c => Bins.Any(b => b.Id == c.BinId));
        model.Entity<BatteryChangeEntity>().HasQueryFilter(Here, c => c.Room.LeftWith == null);

        void MayBeLeft<T>() where T : class, IMayBeLeft => model.Entity<T>(e =>
        {
            e.HasQueryFilter(Here, x => x.LeftWith == null);
            e.HasIndex(x => x.LeftWith);
        });

        foreach (var property in model.Model.GetEntityTypes().SelectMany(e => e.GetProperties())) property.SetColumnName(Humps().Replace(property.Name, "$1_$2").ToLowerInvariant());
    }

    /// <summary>
    /// Keeps a thing from being deleted until this transaction is done; false when it has been. Always taken before its jobs and work,
    /// as deleting it does, or the two would each wait for the other.
    /// </summary>
    public async Task<bool> HoldThingAsync(Guid id, CancellationToken ct) => await Things.Where(t => t.Id == id).ForKeyShare().Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct) is not null;

    /// <summary>The same for several, in one order for everybody; those that are still there.</summary>
    public Task<List<Guid>> HoldThingsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct) => Things.Where(t => ids.Contains(t.Id)).OrderBy(t => t.Id).ForKeyShare().Select(t => t.Id).ToListAsync(ct);

    /// <summary>All of them, for what reaches across things.</summary>
    public Task HoldThingsAsync(CancellationToken ct) => Things.OrderBy(t => t.Id).ForKeyShare().Select(t => t.Id).ToListAsync(ct);

    /// <summary>Saves what was added under the client's own id. One that's taken and can't be seen is another home's: refused, and nothing said of whose.</summary>
    public async Task SaveNewAsync(string field, CancellationToken ct)
    {
        try
        {
            await SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } taken && taken.ConstraintName?.StartsWith("PK_", StringComparison.Ordinal) == true)
        {
            throw Infrastructure.Checks.Invalid(field, "That isn't an id of its own.");
        }
    }

    /// <summary>Until this transaction is done, another adding something by the same id waits: a form sent twice at once.</summary>
    public Task InTurnAsync(Guid id, CancellationToken ct) => this.TakeTurnAsync($"tablinum.sent {id}", ct);

    [GeneratedRegex("([a-z])([A-Z])")]
    private static partial Regex Humps();
}

/// <summary>For <c>dotnet ef</c> only: it writes migrations and never connects.</summary>
internal sealed class DesignTime : IDesignTimeDbContextFactory<TablinumDbContext>
{
    public TablinumDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<TablinumDbContext>().UseNpgsql("Host=unused", n => n.MigrationsHistoryTable("__migrations", TablinumModule.Id)).Options);
}
