using Foyer;
using Microsoft.EntityFrameworkCore;
using Feeding.Models;
using Feeding.Models.Measurements;
using Feeding.Models.Medications;
using Feeding.Models.Solids;
using Feeding.Models.Chat;
using Feeding.Models.Events;
using Feeding.Models.Environment;
using Feeding.Models.Persistence;

namespace Feeding.Data;

public class FeedingContext : PartDbContext
{
    public FeedingContext(DbContextOptions<FeedingContext> options) : base(options)
    {
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        // Here and not where it's registered, so that no context of this kind, however it was made, asks for a lock and goes without.
        optionsBuilder.AddInterceptors(RowLockInterceptor.Instance);
        optionsBuilder.ConfigureWarnings(w => 
            w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
    }

    public DbSet<Baby> Babies { get; set; }
    public DbSet<FeedingEntry> FeedingEntries { get; set; }
    public DbSet<BaseMeasurement> Measurements { get; set; }
    public DbSet<TemperatureMeasurement> TemperatureMeasurements { get; set; }
    public DbSet<WeightMeasurement> WeightMeasurements { get; set; }
    public DbSet<HeightMeasurement> HeightMeasurements { get; set; }
    public DbSet<GrowthMeasurement> GrowthMeasurements { get; set; }
    public DbSet<HeadCircumferenceMeasurement> HeadCircumferenceMeasurements { get; set; }
    public DbSet<SleepMeasurement> SleepMeasurements { get; set; }
    public DbSet<AppSetting> AppSettings { get; set; }
    public DbSet<PumpSession> PumpSessions { get; set; }
    public DbSet<PumpSessionSegment> PumpSessionSegments { get; set; }
    public DbSet<SleepSession> SleepSessions { get; set; }

    // Solids tracking
    public DbSet<SolidFood> SolidFoods { get; set; }
    public DbSet<FoodClassification> FoodClassifications { get; set; }
    public DbSet<SolidFoodLog> SolidFoodLogs { get; set; }
    public DbSet<FoodReaction> FoodReactions { get; set; }
    public DbSet<FoodPlan> FoodPlans { get; set; }
    public DbSet<SolidFoodHierarchy> SolidFoodHierarchy { get; set; }
    public DbSet<Meal> Meals { get; set; }
    public DbSet<MealComponent> MealComponents { get; set; }
    public DbSet<MealLog> MealLogs { get; set; }

    // Medication tracking
    public DbSet<Medicine> Medicines { get; set; }
    public DbSet<MedicineForBaby> MedicinesForBabies { get; set; }
    public DbSet<MedicationDose> MedicationDoses { get; set; }

    // Generic events (firsts, injuries, medical, notes)
    public DbSet<BabyEvent> Events { get; set; }

    // Ambient environment readings (Ecowitt sensors)
    public DbSet<EnvironmentReading> EnvironmentReadings { get; set; }

    // Seed tracking
    public DbSet<SeedHistory> SeedHistory { get; set; }

    // Lumen assistant (chat)
    public DbSet<ChatConversation> ChatConversations { get; set; }
    public DbSet<ChatMessage> ChatMessages { get; set; }
    public DbSet<ChartInsight> ChartInsights { get; set; }

    // Infrastructure persistence (DataProtection key ring + HybridCache L2) so
    // auth + persistent circuits survive a restart/deploy (ADR-0010).
    public DbSet<DataProtectionKeyRecord> DataProtectionKeys { get; set; }
    public DbSet<DistributedCacheEntry> DistributedCache { get; set; }

    // Between the containers that run Feeding for the same homes.
    public DbSet<RecordsVersion> Versions { get; set; }
    public DbSet<HeldFile> HeldFiles { get; set; }

    private static void MadeOnce<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> entity) where T : class, IMadeOnce
    {
        entity.HasIndex(e => e.ClientId).IsUnique();
        // Written once: a page that saves a copy without it must not wipe it.
        entity.Property(e => e.ClientId).Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
    }

    /// <summary>The names of the filters. Taking off <see cref="Deleted"/> shows what's been deleted; taking off both would show every child's. Neither takes off the home's (<see cref="HomesApart.Filter"/>).</summary>
    public const string Deleted = "deleted", Whose = "baby";

    // What the filter compares with, on the context: EF keeps the filter for every context there is, but reads these for each query. A
    // query of work that doesn't say whose it is fails here.
    private int BabyId => WhoseRecords.IsEveryone ? 0 : WhoseRecords.Baby;
    private bool Everyones => WhoseRecords.IsEveryone;

    private void OfABaby<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> entity) where T : class, IOfABaby
    {
        entity.HasQueryFilter(Whose, e => Everyones || e.BabyId == BabyId);
        entity.HasOne<Baby>().WithMany().HasForeignKey(e => e.BabyId).OnDelete(DeleteBehavior.Restrict);
        // In the WHERE of each change: a copy that says another child than the record itself changes nothing, and fails.
        entity.Property(e => e.BabyId).IsConcurrencyToken().Metadata.SetAfterSaveBehavior(Microsoft.EntityFrameworkCore.Metadata.PropertySaveBehavior.Ignore);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        Stamp();
        foreach (var entry in Milks()) MilkAsFood(entry, entry.State == EntityState.Added ? null : OfFeed(entry.Entity).SingleOrDefault());
        if (NewOf() is not { Count: > 0 } babies) return base.SaveChanges(acceptAllChangesOnSuccess);
        using var held = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
        foreach (var baby in babies)
        {
            if (Held(baby).ToList().Count == 0) throw new ChildGoneException();
        }

        var saved = base.SaveChanges(acceptAllChangesOnSuccess);
        held?.Commit();
        return saved;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        Stamp();
        foreach (var entry in Milks()) MilkAsFood(entry, entry.State == EntityState.Added ? null : await OfFeed(entry.Entity).SingleOrDefaultAsync(cancellationToken));
        if (NewOf() is not { Count: > 0 } babies) return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        await using var held = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        foreach (var baby in babies)
        {
            if ((await Held(baby).ToListAsync(cancellationToken)).Count == 0) throw new ChildGoneException();
        }

        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (held is not null) await held.CommitAsync(cancellationToken);
        return saved;
    }

    /// <summary>The feeds being saved that are, or may have been, of other milk.</summary>
    private List<Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<FeedingEntry>> Milks() =>
        [.. ChangeTracker.Entries<FeedingEntry>().Where(e => e.State == EntityState.Modified || e.State == EntityState.Added && e.Entity.OtherMilkFoodId != null)];

    private IQueryable<SolidFoodLog> OfFeed(FeedingEntry feed) => SolidFoodLogs.IgnoreQueryFilters([FeedingContext.Deleted]).Where(l => l.OfFeedId == feed.Id);

    /// <summary>
    /// Other milk is that food, had then: kept as a food's record in the same save, so everything that goes by what's been had goes by it too, and whatever
    /// changes, deletes or restores the feed does the same to the record.
    /// </summary>
    private void MilkAsFood(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry<FeedingEntry> entry, SolidFoodLog? log)
    {
        var feed = entry.Entity;
        if (feed.OtherMilkFoodId is not { } food)
        {
            if (log is not null) Remove(log);
            return;
        }

        var day = feed.MilkDay ?? (log is not null && log.LoggedAt == feed.DateTime ? log.LogDate : DateOnly.FromDateTime(feed.DateTime));
        log ??= Add(new SolidFoodLog { BabyId = feed.BabyId, OfFeed = feed, CreatedAt = DateTime.UtcNow }).Entity;
        (log.FoodId, log.LogDate, log.LoggedAt, log.IsDeleted, log.DeletedAt) = (food, day, feed.DateTime, feed.IsDeleted, feed.DeletedAt);
    }

    /// <summary>The children there are new records of.</summary>
    private List<int> NewOf() => [.. ChangeTracker.Entries<IOfABaby>().Where(e => e.State == EntityState.Added).Select(e => e.Entity.BabyId).Distinct()];

    /// <summary>The child, if they're not deleted, and kept so until the record is saved: deleting one waits for this, or this for it. The foreign key doesn't see to it, as the row stays.</summary>
    private IQueryable<int> Held(int baby) => Babies.IgnoreQueryFilters([FeedingContext.Deleted]).Where(b => b.Id == baby && !b.IsDeleted).ForKeyShare().Select(b => b.Id);

    /// <summary>A new record is the child's whom this work is about. One of another child is neither made, changed nor taken away, and none changes hands.</summary>
    private void Stamp()
    {
        // What's said in a conversation is its child's.
        if (!WhoseRecords.IsEveryone && ChangeTracker.Entries<ChatMessage>().Any(e => e.State != EntityState.Unchanged)) _ = WhoseRecords.Baby;
        foreach (var entry in ChangeTracker.Entries<IOfABaby>().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var whose = entry.Property(e => e.BabyId);
            if (entry.State == EntityState.Added && whose.CurrentValue == 0) whose.CurrentValue = WhoseRecords.Baby;
            if (entry.State != EntityState.Added && whose.CurrentValue != whose.OriginalValue) throw new InvalidOperationException($"A {entry.Metadata.ClrType.Name} can't be given to another child.");
            if (!WhoseRecords.IsEveryone && whose.CurrentValue != WhoseRecords.Baby) throw new InvalidOperationException($"This {entry.Metadata.ClrType.Name} is another child's.");
        }
    }

    public override IReadOnlyDictionary<Type, string> Installations { get; } = new Dictionary<Type, string>
    {
        [typeof(DataProtectionKeyRecord)] = "keys of the app Feeding was. Nothing writes it now",
        [typeof(DistributedCacheEntry)] = "a cache of the app Feeding was. Nothing writes it now",
        [typeof(SeedHistory)] = "which seeds ran, in the app Feeding was",
    };

    protected override void OnPartModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Baby>(entity =>
        {
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
        });

        // Configure AppSetting
        modelBuilder.Entity<AppSetting>(entity =>
        {
            entity.HasKey(e => e.Id);
            
            entity.Property(e => e.Key)
                .IsRequired()
                .HasMaxLength(100);
            
            entity.Property(e => e.Value)
                .IsRequired();
            
            entity.Property(e => e.CreatedAt)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.UpdatedAt)
                .HasColumnType("timestamp with time zone");
            
            // Create unique index on Key
            entity.HasIndex(e => e.Key)
                .IsUnique();
        });

        // Configure FeedingEntry
        modelBuilder.Entity<FeedingEntry>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
                
            entity.Property(e => e.WetNappies)
                .HasConversion<string>();
                
            entity.Property(e => e.DirtyNappies)
                .HasConversion<string>();
                
            entity.Property(e => e.Bowels)
                .HasConversion<string>();

            // Configure DateTime properties for PostgreSQL
            entity.Property(e => e.DateTime)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.CreatedAt)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.UpdatedAt)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.DeletedAt)
                .HasColumnType("timestamp with time zone");

            // Global query filter to exclude soft-deleted records
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
        });

        // Configure BaseMeasurement with Table Per Hierarchy (TPH) inheritance
        modelBuilder.Entity<BaseMeasurement>(entity =>
        {
            OfABaby(entity);
            MadeOnce(entity);
            entity.HasKey(e => e.Id);
            
            // Discriminator for inheritance
            entity.HasDiscriminator<string>("MeasurementType")
                .HasValue<TemperatureMeasurement>("Temperature")
                .HasValue<WeightMeasurement>("Weight")
                .HasValue<HeightMeasurement>("Height")
                .HasValue<GrowthMeasurement>("Growth")
                .HasValue<HeadCircumferenceMeasurement>("HeadCircumference")
                .HasValue<SleepMeasurement>("Sleep");

            // Configure DateTime properties for PostgreSQL
            entity.Property(e => e.DateTime)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.CreatedAt)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.UpdatedAt)
                .HasColumnType("timestamp with time zone");
                
            entity.Property(e => e.DeletedAt)
                .HasColumnType("timestamp with time zone");

            // FeedingEntryId is now optional - measurements can be standalone
            entity.Property(e => e.FeedingEntryId)
                .IsRequired(false);

            // Optional relationship with FeedingEntry
            entity.HasOne(m => m.FeedingEntry)
                .WithMany()  // No navigation property on FeedingEntry
                .HasForeignKey(m => m.FeedingEntryId)
                .OnDelete(DeleteBehavior.SetNull);

            // Global query filter to exclude soft-deleted records
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
        });

        // Configure TemperatureMeasurement
        modelBuilder.Entity<TemperatureMeasurement>(entity =>
        {
            entity.Property(e => e.Method)
                .HasConversion<string>();

            entity.Property(e => e.TemperatureCelsius)
                .HasPrecision(6, 3); // 999.999°C
                
            entity.Property(e => e.RoomTemperature)
                .HasPrecision(6, 3);
        });

        // Configure WeightMeasurement (Australian medical standards - metric precision)
        modelBuilder.Entity<WeightMeasurement>(entity =>
        {
            entity.Property(e => e.WeightGrams)
                .HasPrecision(8, 1); // Up to 9,999,999.9 grams (medical precision)
                
            entity.Property(e => e.ClothingWeightGrams)
                .HasPrecision(6, 1); // Up to 99,999.9 grams
                
            entity.Property(e => e.ScaleType)
                .HasConversion<string>();
        });

        // Configure HeightMeasurement (Australian medical standards - metric precision)
        modelBuilder.Entity<HeightMeasurement>(entity =>
        {
            entity.Property(e => e.HeightCentimetres)
                .HasPrecision(6, 1); // Up to 99999.9 cm (medical precision)
                
            entity.Property(e => e.Method)
                .HasConversion<string>();
        });

        // Configure GrowthMeasurement (Combined weight/height for medical checkups)
        modelBuilder.Entity<GrowthMeasurement>(entity =>
        {
            entity.Property(e => e.WeightGrams)
                .HasPrecision(8, 1); // Medical precision for weight
                
            entity.Property(e => e.HeightCentimetres)
                .HasPrecision(6, 1); // Medical precision for height
                
            entity.Property(e => e.ClothingWeightGrams)
                .HasPrecision(6, 1);
                
            entity.Property(e => e.HeadCircumferenceCm)
                .HasPrecision(5, 1); // Up to 999.9 cm
                
            entity.Property(e => e.ScaleType)
                .HasConversion<string>();
                
            entity.Property(e => e.HeightMethod)
                .HasConversion<string>();
        });

        // Configure HeadCircumferenceMeasurement (cm, low precision)
        modelBuilder.Entity<HeadCircumferenceMeasurement>(entity =>
        {
            entity.Property(e => e.HeadCircumferenceCm)
                .HasPrecision(5, 1);
        });

        // Configure SleepMeasurement
        modelBuilder.Entity<SleepMeasurement>(entity =>
        {
            entity.Property(e => e.Quality)
                .HasConversion<string>();
        });

        // Configure PumpSession
        modelBuilder.Entity<PumpSession>(entity =>
        {
            entity.HasKey(e => e.Id);
            
            entity.Property(e => e.LeftBreastVolume)
                .HasPrecision(6, 1); // Up to 9999.9 mL
                
            entity.Property(e => e.RightBreastVolume)
                .HasPrecision(6, 1); // Up to 9999.9 mL
                
            entity.Property(e => e.Status)
                .HasConversion<string>();
                
            entity.HasMany(e => e.Segments)
                .WithOne(s => s.PumpSession)
                .HasForeignKey(s => s.PumpSessionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        // Configure PumpSessionSegment
        modelBuilder.Entity<PumpSessionSegment>(entity =>
        {
            entity.HasKey(e => e.Id);
            
            entity.Property(e => e.Breast)
                .HasConversion<string>();
        });

        // ── Solids tracking ──────────────────────────────────────────────────────

        modelBuilder.Entity<FoodClassification>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Colour).HasMaxLength(50);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
        });

        modelBuilder.Entity<SolidFood>(entity =>
        {
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.Tier).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasIndex(e => e.Tier);

            entity.HasMany(f => f.Classifications)
                  .WithMany(c => c.Foods)
                  .UsingEntity("SolidFoodClassifications");
        });

        modelBuilder.Entity<SolidFoodHierarchy>(entity =>
        {
            entity.ToTable("SolidFoodHierarchy");
            entity.HasKey(e => new { e.ParentId, e.ChildId });

            entity.HasOne(e => e.Parent)
                  .WithMany(f => f.HierarchyAsParent)
                  .HasForeignKey(e => e.ParentId)
                  .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(e => e.Child)
                  .WithMany(f => f.HierarchyAsChild)
                  .HasForeignKey(e => e.ChildId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<FeedingEntry>().Ignore(e => e.MilkDay).Ignore(e => e.MilkName);
        modelBuilder.Entity<SolidFoodLog>(entity =>
        {
            entity.HasOne(l => l.OfFeed).WithMany().HasForeignKey(l => l.OfFeedId).OnDelete(DeleteBehavior.Cascade);
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.MealType).HasConversion<string>();
            entity.Property(e => e.LoggedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasOne(l => l.Food)
                  .WithMany(f => f.Logs)
                  .HasForeignKey(l => l.FoodId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.MealLog)
                  .WithMany(m => m.ComponentLogs)
                  .HasForeignKey(l => l.MealLogId)
                  .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(e => e.MealLogId);
        });

        // ── Meals (named composites of foods) ────────────────────────────────
        modelBuilder.Entity<Meal>(entity =>
        {
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(200);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
        });

        modelBuilder.Entity<MealComponent>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasOne(e => e.Meal)
                  .WithMany(m => m.Components)
                  .HasForeignKey(e => e.MealId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Food)
                  .WithMany()
                  .HasForeignKey(e => e.FoodId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.MealId, e.FoodId }).IsUnique();
        });

        modelBuilder.Entity<MealLog>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.MealType).HasConversion<string>();
            entity.Property(e => e.LoggedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasOne(l => l.Meal)
                  .WithMany(m => m.Logs)
                  .HasForeignKey(l => l.MealId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => e.LogDate);
        });

        modelBuilder.Entity<FoodReaction>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.Description).IsRequired();
            entity.Property(e => e.Severity).HasConversion<string>();
            entity.Property(e => e.ObservedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);

            entity.HasMany(r => r.SuspectedFoods)
                  .WithMany()
                  .UsingEntity("FoodReactionFoods");
        });

        modelBuilder.Entity<FoodPlan>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.MealType).HasConversion<string>();
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasOne(p => p.Food)
                  .WithMany()
                  .HasForeignKey(p => p.FoodId)
                  .OnDelete(DeleteBehavior.Restrict);
            // A plan slot holds a food OR a meal (FoodId/MealId both nullable).
            entity.HasOne(p => p.Meal)
                  .WithMany()
                  .HasForeignKey(p => p.MealId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SeedHistory>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.HasIndex(e => e.SeedName).IsUnique();
            entity.Property(e => e.SeedName).IsRequired().HasMaxLength(100);
            entity.Property(e => e.AppliedAt).HasColumnType("timestamp with time zone");
        });

        // ── Medication tracking ──────────────────────────────────────────────

        modelBuilder.Entity<Medicine>(entity =>
        {
            MadeOnce(entity);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).IsRequired().HasMaxLength(100);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);

            entity.HasMany(m => m.Doses)
                  .WithOne(d => d.Medicine)
                  .HasForeignKey(d => d.MedicineId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MedicineForBaby>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            // A deleted medicine still has them, for when it's restored. They go with it for good.
            entity.HasOne(e => e.Medicine).WithMany(m => m.ForBabies).HasForeignKey(e => e.MedicineId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => new { e.BabyId, e.MedicineId }).IsUnique();
        });

        modelBuilder.Entity<MedicationDose>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);
            entity.Property(e => e.AdministeredAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.Notes).HasMaxLength(500);
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasIndex(e => new { e.MedicineId, e.AdministeredAt });
        });

        // Configure SleepSession
        modelBuilder.Entity<SleepSession>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            MadeOnce(entity);

            entity.Property(e => e.StartTime)
                .HasColumnType("timestamp with time zone");

            entity.Property(e => e.EndTime)
                .HasColumnType("timestamp with time zone");

            entity.Property(e => e.CreatedAt)
                .HasColumnType("timestamp with time zone");

            entity.Property(e => e.UpdatedAt)
                .HasColumnType("timestamp with time zone");

            entity.Property(e => e.DeletedAt)
                .HasColumnType("timestamp with time zone");

            // Global query filter to exclude soft-deleted records
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
        });

        // ── Lumen assistant (chat) ───────────────────────────────────────────
        modelBuilder.Entity<ChatConversation>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.SourceKind).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasMany(c => c.Messages)
                  .WithOne(m => m.Conversation)
                  .HasForeignKey(m => m.ConversationId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(e => e.UpdatedAt);
            entity.HasIndex(e => new { e.IsPinned, e.UpdatedAt });
        });

        // Trigram fuzzy search (pg_trgm) for the Lumen log — typo/substring
        // tolerance. Bundled with PostgreSQL (no extra install); Npgsql-only.
        if (Database.IsNpgsql())
        {
            modelBuilder.HasPostgresExtension("pg_trgm");
        }

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            // Its conversation's child is its own.
            entity.HasQueryFilter(Whose, e => Everyones || e.Conversation!.BabyId == BabyId);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Role).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.Property(e => e.DraftConfirmedAt).HasColumnType("timestamp with time zone");
            entity.HasIndex(e => e.ConversationId);
            entity.HasIndex(e => e.ClientId).IsUnique();

            // Full-text search over message content (GIN-indexed tsvector).
            // Npgsql-only; the in-memory provider (tests/local) can't do tsvector.
            if (Database.IsNpgsql())
            {
                entity.HasGeneratedTsVectorColumn(m => m.SearchVector, "english", m => new { m.Content })
                      .HasIndex(m => m.SearchVector)
                      .HasMethod("GIN");

                // Trigram GIN index on Content → fast ILIKE substring + word-similarity (fuzzy) search.
                entity.HasIndex(m => m.Content)
                      .HasMethod("gin")
                      .HasOperators("gin_trgm_ops");
            }
            else
            {
                entity.Ignore(m => m.SearchVector);
            }
        });

        modelBuilder.Entity<ChartInsight>(entity =>
        {
            OfABaby(entity);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.GeneratedAtUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(e => new { e.BabyId, e.ChartKey, e.RangeKey }).IsUnique();
        });

        modelBuilder.Entity<BabyEvent>(entity =>
        {
            OfABaby(entity);
            MadeOnce(entity);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Category).HasConversion<string>().HasMaxLength(20);
            entity.Property(e => e.Title).IsRequired().HasMaxLength(160);
            entity.Property(e => e.Notes).HasMaxLength(2000);
            entity.Property(e => e.OccurredAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.CreatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.UpdatedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.DeletedAt).HasColumnType("timestamp with time zone");
            entity.HasQueryFilter(Deleted, e => !e.IsDeleted);
            entity.HasIndex(e => e.OccurredAt);
        });

        modelBuilder.Entity<EnvironmentReading>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.RecordedAt).HasColumnType("timestamp with time zone");
            entity.Property(e => e.Source).HasMaxLength(40);
            entity.Property(e => e.SensorName).HasMaxLength(120);
            entity.Property(e => e.TemperatureCelsius).HasPrecision(6, 2);
            entity.HasIndex(e => new { e.Channel, e.RecordedAt });
        });

        modelBuilder.Entity<DataProtectionKeyRecord>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.FriendlyName).HasMaxLength(200);
        });

        modelBuilder.Entity<DistributedCacheEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasMaxLength(449);
            entity.Property(e => e.ExpiresAtUtc).HasColumnType("timestamp with time zone");
            entity.Property(e => e.AbsoluteExpirationUtc).HasColumnType("timestamp with time zone");
            entity.HasIndex(e => e.ExpiresAtUtc);
        });

        modelBuilder.Entity<RecordsVersion>(entity =>
        {
            entity.ToTable("RecordsVersions");
            entity.HasKey(e => e.What);
            entity.Property(e => e.What).HasMaxLength(20);
        });

        modelBuilder.Entity<HeldFile>(entity =>
        {
            entity.ToTable("HeldFiles");
            entity.HasKey(e => new { e.Person, e.What });
            entity.Property(e => e.What).HasMaxLength(20);
            entity.Property(e => e.Until).HasColumnType("timestamp with time zone");
        });
    }
}