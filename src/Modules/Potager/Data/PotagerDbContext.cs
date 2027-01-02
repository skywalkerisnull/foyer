using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Potager.Data;

public sealed class PotagerDbContext(DbContextOptions<PotagerDbContext> options) : PartDbContext(options)
{
    public const string Schema = PotagerModule.Id;

    public DbSet<BedEntity> Beds => Set<BedEntity>();
    public DbSet<AreaEntity> Areas => Set<AreaEntity>();
    public DbSet<MapMoveEntity> MapMoves => Set<MapMoveEntity>();
    public DbSet<PlantEntity> Plants => Set<PlantEntity>();
    public DbSet<PlantMonthsEntity> PlantMonths => Set<PlantMonthsEntity>();
    public DbSet<SupportEntity> Supports => Set<SupportEntity>();
    public DbSet<PlantFiguresEntity> PlantFigures => Set<PlantFiguresEntity>();
    public DbSet<PlantingEntity> Plantings => Set<PlantingEntity>();
    public DbSet<SeedPacketEntity> SeedPackets => Set<SeedPacketEntity>();
    public DbSet<JobTickEntity> JobTicks => Set<JobTickEntity>();
    public DbSet<HarvestEntity> Harvests => Set<HarvestEntity>();
    public DbSet<FillEntity> Fills => Set<FillEntity>();
    public DbSet<FillNoticeEntity> FillNotices => Set<FillNoticeEntity>();
    public DbSet<SowNoticeEntity> SowNotices => Set<SowNoticeEntity>();
    public DbSet<FrostNightEntity> FrostNights => Set<FrostNightEntity>();
    public DbSet<SprayProductEntity> SprayProducts => Set<SprayProductEntity>();
    public DbSet<SprayEntity> Sprays => Set<SprayEntity>();
    public DbSet<SprayBedEntity> SprayBeds => Set<SprayBedEntity>();
    public DbSet<SprayPlantingEntity> SprayPlantings => Set<SprayPlantingEntity>();
    public DbSet<PlantingMoveEntity> PlantingMoves => Set<PlantingMoveEntity>();
    public DbSet<SprayWaitEntity> SprayWaits => Set<SprayWaitEntity>();
    public DbSet<SprayGroundEntity> SprayGrounds => Set<SprayGroundEntity>();
    public DbSet<GroundEntity> Grounds => Set<GroundEntity>();
    public DbSet<ChoreEntity> Chores => Set<ChoreEntity>();
    public DbSet<ChoreRecordEntity> ChoreRecords => Set<ChoreRecordEntity>();

    public DbSet<BedBeforeMoveEntity> BedsBeforeMove => Set<BedBeforeMoveEntity>();
    public DbSet<PlantingBeforeMoveEntity> PlantingsBeforeMove => Set<PlantingBeforeMoveEntity>();
    public DbSet<MonthsBeforeMoveEntity> MonthsBeforeMove => Set<MonthsBeforeMoveEntity>();

    /// <summary>The filter that hides what was left with a home they've moved out of.</summary>
    public const string Here = "here";

    public override IReadOnlyDictionary<Type, string> Installations { get; } = new Dictionary<Type, string>
    {
        [typeof(PlantFiguresEntity)] = "the figures as each release shipped them, to tell what a home has changed",
        [typeof(PlantMonthsEntity)] = "the months for each climate, as each release shipped them. A home's own are on its plants",
    };

    protected override void OnPartModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.HasMoving();
        model.HasTakenBack();
        MayBeLeft<BedEntity>();
        MayBeLeft<AreaEntity>();
        MayBeLeft<SupportEntity>();
        MayBeLeft<GroundEntity>();
        MayBeLeft<ChoreEntity>();
        MayBeLeft<ChoreRecordEntity>();
        // What belongs to a bed goes with it.
        model.Entity<FillEntity>().HasQueryFilter(Here, f => f.Bed!.LeftWith == null);
        model.Entity<MapMoveEntity>().HasQueryFilter(Here, m => m.Bed!.LeftWith == null);
        model.Entity<SprayBedEntity>().HasQueryFilter(Here, b => b.Bed.LeftWith == null);
        model.Entity<SprayGroundEntity>().HasQueryFilter(Here, g => g.Ground.LeftWith == null);
        model.Entity<BedBeforeMoveEntity>(e =>
        {
            e.ToTable("beds_before_move");
            e.HasKey(b => new { b.MoveId, b.BedId });
            e.Property(b => b.MoveId).HasColumnName("move_id");
            e.Property(b => b.BedId).HasColumnName("bed_id");
            e.Property(b => b.AreaId).HasColumnName("area_id");
            e.Property(b => b.XCm).HasColumnName("x_cm");
            e.Property(b => b.YCm).HasColumnName("y_cm");
            e.Property(b => b.TurnDeg).HasColumnName("turn_deg");
            e.Property(b => b.WaterFactor).HasColumnName("water_factor").HasPrecision(4, 2);
            e.Property(b => b.MadeRevision).HasColumnName("made_revision");
            e.HasOne<BedEntity>().WithMany().HasForeignKey(b => b.BedId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PlantingBeforeMoveEntity>(e =>
        {
            e.ToTable("plantings_before_move");
            e.HasKey(p => new { p.MoveId, p.PlantingId });
            e.Property(p => p.MoveId).HasColumnName("move_id");
            e.Property(p => p.PlantingId).HasColumnName("planting_id");
            e.Property(p => p.BedId).HasColumnName("bed_id");
            e.Property(p => p.SupportId).HasColumnName("support_id");
            e.Property(p => p.EndedOn).HasColumnName("ended_on");
            e.HasOne<PlantingEntity>().WithMany().HasForeignKey(p => p.PlantingId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MonthsBeforeMoveEntity>(e =>
        {
            e.ToTable("months_before_move");
            e.HasKey(p => new { p.MoveId, p.PlantId });
            e.Property(p => p.MoveId).HasColumnName("move_id");
            e.Property(p => p.PlantId).HasColumnName("plant_id");
            e.Property(p => p.SowFrom).HasColumnName("sow_from");
            e.Property(p => p.SowTo).HasColumnName("sow_to");
            e.Property(p => p.MonthsFor).HasColumnName("months_for");
            e.Property(p => p.Source).HasColumnName("source");
            e.Property(p => p.Note).HasColumnName("note");
            e.Property(p => p.MadeRevision).HasColumnName("made_revision");
            e.HasOne<PlantEntity>().WithMany().HasForeignKey(p => p.PlantId).OnDelete(DeleteBehavior.Cascade);
        });

        void MayBeLeft<T>() where T : class, IMayBeLeft => model.Entity<T>(e =>
        {
            e.Property(x => x.LeftWith).HasColumnName("left_with");
            e.HasQueryFilter(Here, x => x.LeftWith == null);
            e.HasIndex(x => x.LeftWith);
        });

        model.Entity<PersonRow>(e =>
        {
            e.ToTable("people", "home", t => t.ExcludeFromMigrations());
            e.Property(p => p.Id).HasColumnName("id");
        });
        model.Entity<BedEntity>(e =>
        {
            e.ToTable("beds", t =>
            {
                t.HasCheckConstraint("ck_beds_kind", "kind BETWEEN 1 AND 4");
                t.HasCheckConstraint("ck_beds_shape", "shape BETWEEN 1 AND 2 AND (shape = 1 OR width_cm IS NOT DISTINCT FROM length_cm)");
                t.HasCheckConstraint("ck_beds_measured", "(width_cm IS NULL) = (length_cm IS NULL) AND width_cm BETWEEN 10 AND 5000 AND length_cm BETWEEN 10 AND 5000");
                t.HasCheckConstraint("ck_beds_placed", "num_nulls(area_id, x_cm, y_cm, turn_deg) IN (0, 4) AND (x_cm IS NULL OR width_cm IS NOT NULL) AND turn_deg BETWEEN 0 AND 359");
                t.HasCheckConstraint("ck_beds_sun", "sun BETWEEN 0 AND 3");
                t.HasCheckConstraint("ck_beds_water", "water_every_days BETWEEN 1 AND 60");
                t.HasCheckConstraint("ck_beds_feed", "feed_every_weeks BETWEEN 1 AND 52");
                t.HasCheckConstraint("ck_beds_float", "reservoir_litres IS NOT NULL OR NOT has_float");
                t.HasCheckConstraint("ck_beds_reservoir", "reservoir_litres BETWEEN 5 AND 2000 AND water_factor BETWEEN 0.5 AND 2.5");
            });
            e.Property(b => b.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(b => b.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(b => b.NameKey).HasColumnName("name_key").HasMaxLength(60);
            e.Property(b => b.Kind).HasColumnName("kind");
            e.Property(b => b.Size).HasColumnName("size").HasMaxLength(60);
            e.Property(b => b.Sun).HasColumnName("sun");
            e.Property(b => b.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(b => b.WaterEveryDays).HasColumnName("water_every_days");
            e.Property(b => b.FeedEveryWeeks).HasColumnName("feed_every_weeks");
            e.Property(b => b.AddedOn).HasColumnName("added_on");
            e.Property(b => b.Shape).HasColumnName("shape").HasDefaultValue((short)1);
            e.Property(b => b.WidthCm).HasColumnName("width_cm");
            e.Property(b => b.LengthCm).HasColumnName("length_cm");
            e.Property(b => b.AreaId).HasColumnName("area_id");
            e.HasOne<AreaEntity>().WithMany().HasForeignKey(b => b.AreaId).OnDelete(DeleteBehavior.Restrict);
            e.Property(b => b.XCm).HasColumnName("x_cm");
            e.Property(b => b.YCm).HasColumnName("y_cm");
            e.Property(b => b.TurnDeg).HasColumnName("turn_deg");
            e.Ignore(b => b.Place);
            e.Property(b => b.ReservoirLitres).HasColumnName("reservoir_litres");
            e.Property(b => b.HasFloat).HasColumnName("has_float");
            e.Property(b => b.WaterFactor).HasColumnName("water_factor").HasPrecision(4, 2).HasDefaultValue(1.20m);
            e.Property(b => b.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(b => b.NameKey).IsUnique().HasFilter("left_with IS NULL");
        });
        model.Entity<FillEntity>(e =>
        {
            e.ToTable("fills", t =>
            {
                t.HasCheckConstraint("ck_fills_found", "found BETWEEN 0 AND 6 AND (found > 0 OR NOT only_looked)");
                t.HasCheckConstraint("ck_fills_factor", "factor_before BETWEEN 0.5 AND 2.5 AND factor_after BETWEEN 0.5 AND 2.5");
                t.HasCheckConstraint("ck_fills_expected", "expected_left BETWEEN 0 AND 1");
            });
            e.Property(f => f.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(f => f.BedId).HasColumnName("bed_id");
            e.Property(f => f.FilledAt).HasColumnName("filled_at");
            e.Property(f => f.Found).HasColumnName("found");
            e.Property(f => f.OnlyLooked).HasColumnName("only_looked");
            e.Property(f => f.FactorBefore).HasColumnName("factor_before").HasPrecision(4, 2);
            e.Property(f => f.FactorAfter).HasColumnName("factor_after").HasPrecision(4, 2);
            e.Property(f => f.ExpectedLeft).HasColumnName("expected_left").HasPrecision(4, 2);
            e.Property(f => f.FilledBy).HasColumnName("filled_by");
            e.Property(f => f.Unwatched).HasColumnName("unwatched");
            e.Property(f => f.LowFrom).HasColumnName("low_from");
            e.Property(f => f.EmptyFrom).HasColumnName("empty_from");
            e.HasOne(f => f.Bed).WithMany().HasForeignKey(f => f.BedId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(f => f.FilledBy).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(f => new { f.BedId, f.FilledAt });
        });
        model.Entity<FillNoticeEntity>(e =>
        {
            e.ToTable("fill_notices");
            e.HasKey(n => new { n.FillId, n.Subject, n.Empty });
            e.Property(n => n.FillId).HasColumnName("fill_id");
            e.Property(n => n.Subject).HasColumnName("subject");
            e.Property(n => n.PersonId).HasColumnName("person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(n => new { n.FillId, n.PersonId, n.Empty }).IsUnique();
            e.Property(n => n.Empty).HasColumnName("empty");
            e.HasOne<FillEntity>().WithMany().HasForeignKey(n => n.FillId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SowNoticeEntity>(e =>
        {
            e.ToTable("sow_notices");
            e.HasKey(n => new { n.PlantId, n.Subject, n.FromOn, n.LastWeeks });
            e.Property(n => n.PlantId).HasColumnName("plant_id");
            e.Property(n => n.Subject).HasColumnName("subject");
            e.Property(n => n.PersonId).HasColumnName("person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(n => new { n.PlantId, n.PersonId, n.FromOn, n.LastWeeks }).IsUnique();
            e.Property(n => n.FromOn).HasColumnName("from_on");
            e.Property(n => n.LastWeeks).HasColumnName("last_weeks");
            e.HasOne<PlantEntity>().WithMany().HasForeignKey(n => n.PlantId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<FrostNightEntity>(e =>
        {
            e.ToTable("frost_nights");
            e.HasKey(n => new { n.Night, n.Subject });
            e.Property(n => n.Night).HasColumnName("night");
            e.Property(n => n.Subject).HasColumnName("subject");
            e.Property(n => n.PersonId).HasColumnName("person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(n => new { n.Night, n.PersonId }).IsUnique();
            e.Property(n => n.CalledOff).HasColumnName("called_off");
            e.Property(n => n.Again).HasColumnName("again");
        });
        model.Entity<AreaEntity>(e =>
        {
            e.ToTable("areas", t =>
            {
                t.HasCheckConstraint("ck_areas_size", "width_cm BETWEEN 100 AND 20000 AND length_cm BETWEEN 100 AND 20000");
                t.HasCheckConstraint("ck_areas_north", "north_deg BETWEEN 0 AND 359");
            });
            e.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(g => g.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(g => g.NameKey).HasColumnName("name_key").HasMaxLength(60);
            e.Property(g => g.WidthCm).HasColumnName("width_cm");
            e.Property(g => g.LengthCm).HasColumnName("length_cm");
            e.Property(g => g.NorthDeg).HasColumnName("north_deg");
            e.Property(g => g.AddedAt).HasColumnName("added_at");
            e.Property(g => g.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(g => g.NameKey).IsUnique().HasFilter("left_with IS NULL");
        });
        model.Entity<SupportEntity>(e =>
        {
            e.ToTable("supports", t =>
            {
                t.HasCheckConstraint("ck_supports_kind", "kind BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_supports_height", "height_cm BETWEEN 10 AND 600");
                t.HasCheckConstraint("ck_supports_place", "(bed_id IS NOT NULL AND side BETWEEN 1 AND 5 AND num_nonnulls(area_id, x1_cm, y1_cm, x2_cm, y2_cm) = 0) OR (bed_id IS NULL AND side IS NULL AND num_nulls(area_id, x1_cm, y1_cm, x2_cm, y2_cm) = 0)");
            });
            e.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(s => s.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(s => s.Kind).HasColumnName("kind");
            e.Property(s => s.BedId).HasColumnName("bed_id");
            e.Property(s => s.Side).HasColumnName("side");
            e.Property(s => s.AreaId).HasColumnName("area_id");
            e.Property(s => s.X1Cm).HasColumnName("x1_cm");
            e.Property(s => s.Y1Cm).HasColumnName("y1_cm");
            e.Property(s => s.X2Cm).HasColumnName("x2_cm");
            e.Property(s => s.Y2Cm).HasColumnName("y2_cm");
            e.Property(s => s.HeightCm).HasColumnName("height_cm");
            e.Property(s => s.BlocksSun).HasColumnName("blocks_sun");
            e.Property(s => s.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(s => s.AddedAt).HasColumnName("added_at");
            // Two at once can't both win.
            e.Property(s => s.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
            e.HasOne(s => s.Bed).WithMany().HasForeignKey(s => s.BedId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AreaEntity>().WithMany().HasForeignKey(s => s.AreaId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<SprayProductEntity>(e =>
        {
            e.ToTable("spray_products", t =>
            {
                t.HasCheckConstraint("ck_spray_products_rain_free", "rain_free_hours BETWEEN 1 AND 72");
                t.HasCheckConstraint("ck_spray_products_max", "max_c BETWEEN 10 AND 45");
                t.HasCheckConstraint("ck_spray_products_withholding", "withholding_days BETWEEN 0 AND 365");
                t.HasCheckConstraint("ck_spray_products_reapply", "reapply_days BETWEEN 1 AND 365");
                t.HasCheckConstraint("ck_spray_products_keep_off", "keep_off_hours BETWEEN 1 AND 336");
            });
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(60);
            e.Property(p => p.UsedFor).HasColumnName("used_for").HasMaxLength(120);
            e.Property(p => p.RainFreeHours).HasColumnName("rain_free_hours");
            e.Property(p => p.MaxC).HasColumnName("max_c");
            e.Property(p => p.BeeWarning).HasColumnName("bee_warning");
            e.Property(p => p.WithholdingDays).HasColumnName("withholding_days");
            e.Property(p => p.ReapplyDays).HasColumnName("reapply_days");
            e.Property(p => p.KeepOffHours).HasColumnName("keep_off_hours");
            e.Property(p => p.KeepOffUntilDry).HasColumnName("keep_off_until_dry");
            e.Property(p => p.PutAway).HasColumnName("put_away");
            e.Property(p => p.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
            // One put away leaves its name free.
            e.HasIndex(p => p.NameKey).IsUnique().HasFilter("NOT put_away");
        });
        model.Entity<SprayEntity>(e =>
        {
            e.ToTable("sprays", t =>
            {
                t.HasCheckConstraint("ck_sprays_withholding", "withholding_days BETWEEN 0 AND 365");
                t.HasCheckConstraint("ck_sprays_asked", "asked_days IS NULL OR (asked_days BETWEEN 0 AND 365 AND withholding_days IS NOT NULL)");
                t.HasCheckConstraint("ck_sprays_asked_to_check", "NOT asked_to_check OR (asked_days IS NULL AND withholding_days IS NOT NULL)");
            });
            e.Property(s => s.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(s => s.ProductId).HasColumnName("product_id");
            e.Property(s => s.SprayedAt).HasColumnName("sprayed_at");
            e.Property(s => s.WithholdingDays).HasColumnName("withholding_days");
            e.Property(s => s.AskedDays).HasColumnName("asked_days");
            e.Property(s => s.AskedToCheck).HasColumnName("asked_to_check");
            e.Property(s => s.KeepOffHours).HasColumnName("keep_off_hours");
            e.Property(s => s.KeepOffUntilDry).HasColumnName("keep_off_until_dry");
            e.Property(s => s.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(s => s.SprayedBy).HasColumnName("sprayed_by");
            e.Property(s => s.RecordedAt).HasColumnName("recorded_at");
            e.HasIndex(s => s.SprayedAt);
            e.HasOne(s => s.Product).WithMany().HasForeignKey(s => s.ProductId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(s => s.SprayedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SprayBedEntity>(e =>
        {
            e.ToTable("spray_beds");
            e.HasKey(b => new { b.SprayId, b.BedId });
            e.Property(b => b.SprayId).HasColumnName("spray_id");
            e.Property(b => b.BedId).HasColumnName("bed_id");
            e.Property(b => b.Tree).HasColumnName("tree");
            e.HasOne<SprayEntity>().WithMany(s => s.Beds).HasForeignKey(b => b.SprayId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(b => b.Bed).WithMany().HasForeignKey(b => b.BedId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SprayGroundEntity>(e =>
        {
            e.ToTable("spray_grounds");
            e.HasKey(g => new { g.SprayId, g.GroundId });
            e.Property(g => g.SprayId).HasColumnName("spray_id");
            e.Property(g => g.GroundId).HasColumnName("ground_id");
            e.HasOne(g => g.Spray).WithMany(s => s.Grounds).HasForeignKey(g => g.SprayId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(g => g.Ground).WithMany().HasForeignKey(g => g.GroundId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<GroundEntity>(e =>
        {
            e.ToTable("grounds", t =>
            {
                t.HasCheckConstraint("ck_grounds_kind", "kind BETWEEN 1 AND 2 AND (kind = 1 OR NOT round)");
                t.HasCheckConstraint("ck_grounds_place", "num_nulls(area_id, x1_cm, y1_cm, x2_cm, y2_cm) IN (0, 5)");
                t.HasCheckConstraint("ck_grounds_measured", "(square_metres IS NULL OR (kind = 1 AND square_metres BETWEEN 1 AND 100000)) AND (length_cm IS NULL OR (kind = 2 AND length_cm BETWEEN 10 AND 100000))");
            });
            e.Property(g => g.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(g => g.Kind).HasColumnName("kind");
            e.Property(g => g.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(g => g.NameKey).HasColumnName("name_key").HasMaxLength(60);
            e.Property(g => g.AreaId).HasColumnName("area_id");
            e.Property(g => g.X1Cm).HasColumnName("x1_cm");
            e.Property(g => g.Y1Cm).HasColumnName("y1_cm");
            e.Property(g => g.X2Cm).HasColumnName("x2_cm");
            e.Property(g => g.Y2Cm).HasColumnName("y2_cm");
            e.Property(g => g.Round).HasColumnName("round");
            e.Property(g => g.SquareMetres).HasColumnName("square_metres");
            e.Property(g => g.LengthCm).HasColumnName("length_cm");
            e.Property(g => g.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(g => g.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
            e.Property(g => g.AddedAt).HasColumnName("added_at").HasDefaultValueSql("now()");
            e.Ignore(g => g.Line);
            e.HasIndex(g => g.NameKey).IsUnique().HasFilter("left_with IS NULL");
            e.HasOne<AreaEntity>().WithMany().HasForeignKey(g => g.AreaId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ChoreEntity>(e =>
        {
            e.ToTable("chores", t =>
            {
                t.HasCheckConstraint("ck_chores_kind", "kind BETWEEN 1 AND 8");
                t.HasCheckConstraint("ck_chores_about", "num_nonnulls(ground_id, bed_id, area_id) <= 1");
                t.HasCheckConstraint("ck_chores_every", "(every_count IS NULL) = (every_unit IS NULL) AND (every_count IS NULL OR once IS NULL) AND every_count BETWEEN 1 AND 365 AND every_unit BETWEEN 1 AND 3");
                t.HasCheckConstraint("ck_chores_months", "months BETWEEN 0 AND 4095 AND (months = 0 OR every_count IS NOT NULL)");
                t.HasCheckConstraint("ck_chores_other", "(other_count IS NULL) = (other_unit IS NULL) AND (other_count IS NULL OR months > 0) AND other_count BETWEEN 1 AND 365 AND other_unit BETWEEN 1 AND 3");
                t.HasCheckConstraint("ck_chores_put_off", "(put_off_to IS NULL) = (put_off_at IS NULL)");
                t.HasCheckConstraint("ck_chores_wants", "wants BETWEEN 0 AND 15");
                t.HasCheckConstraint("ck_chores_booked", "(booked_on IS NULL) = (booked_at IS NULL) AND (booked_on IS NOT NULL OR booked_from IS NULL) AND (booked_to IS NULL OR booked_from < booked_to)");
            });
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Kind).HasColumnName("kind");
            e.Property(c => c.Name).HasColumnName("name").HasMaxLength(80);
            e.Property(c => c.GroundId).HasColumnName("ground_id");
            e.Property(c => c.BedId).HasColumnName("bed_id");
            e.Property(c => c.AreaId).HasColumnName("area_id");
            e.Property(c => c.EveryCount).HasColumnName("every_count");
            e.Property(c => c.EveryUnit).HasColumnName("every_unit");
            e.Property(c => c.Months).HasColumnName("months");
            e.Property(c => c.OtherCount).HasColumnName("other_count");
            e.Property(c => c.OtherUnit).HasColumnName("other_unit");
            e.Property(c => c.Once).HasColumnName("once");
            e.Property(c => c.StartedOn).HasColumnName("started_on");
            e.Property(c => c.PutOffTo).HasColumnName("put_off_to");
            e.Property(c => c.PutOffAt).HasColumnName("put_off_at");
            e.Property(c => c.Wants).HasColumnName("wants");
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.Steps).HasColumnName("steps");
            e.Property(c => c.Tools).HasColumnName("tools").HasMaxLength(300);
            e.Property(c => c.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(c => c.MakesWaste).HasColumnName("makes_waste");
            e.Property(c => c.Product).HasColumnName("product").HasMaxLength(80);
            e.Property(c => c.WaterIn).HasColumnName("water_in");
            e.Property(c => c.SprayProductId).HasColumnName("spray_product_id");
            e.Property(c => c.BookedOn).HasColumnName("booked_on");
            e.Property(c => c.BookedAt).HasColumnName("booked_at");
            e.Property(c => c.BookedFrom).HasColumnName("booked_from");
            e.Property(c => c.BookedTo).HasColumnName("booked_to");
            e.Property(c => c.BookedWho).HasColumnName("booked_who").HasMaxLength(80);
            e.Property(c => c.BookedPhone).HasColumnName("booked_phone").HasMaxLength(40);
            e.Property(c => c.BookedNote).HasColumnName("booked_note").HasMaxLength(300);
            e.Property(c => c.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
            e.HasOne(c => c.Ground).WithMany().HasForeignKey(c => c.GroundId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.Bed).WithMany().HasForeignKey(c => c.BedId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.Area).WithMany().HasForeignKey(c => c.AreaId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.SprayProduct).WithMany().HasForeignKey(c => c.SprayProductId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<ChoreRecordEntity>(e =>
        {
            e.ToTable("chore_records", t => t.HasCheckConstraint("ck_chore_records_watered", "watered_on IS NULL OR water_in"));
            e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(r => r.ChoreId).HasColumnName("chore_id");
            e.Property(r => r.GroundId).HasColumnName("ground_id");
            e.Property(r => r.BedId).HasColumnName("bed_id");
            e.Property(r => r.AreaId).HasColumnName("area_id");
            e.Property(r => r.Kind).HasColumnName("kind");
            e.Property(r => r.Title).HasColumnName("title").HasMaxLength(160);
            e.Property(r => r.DoneOn).HasColumnName("done_on");
            e.Property(r => r.CountsFrom).HasColumnName("counts_from");
            e.Property(r => r.Skipped).HasColumnName("skipped");
            e.Property(r => r.PersonId).HasColumnName("person_id");
            e.Property(r => r.Who).HasColumnName("who").HasMaxLength(80);
            e.Property(r => r.RecordedBy).HasColumnName("recorded_by");
            e.Property(r => r.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(r => r.Product).HasColumnName("product").HasMaxLength(80);
            e.Property(r => r.Amount).HasColumnName("amount").HasMaxLength(60);
            e.Property(r => r.WaterIn).HasColumnName("water_in");
            e.Property(r => r.WateredOn).HasColumnName("watered_on");
            e.Property(r => r.SprayId).HasColumnName("spray_id");
            e.Property(r => r.RecordedAt).HasColumnName("recorded_at");
            e.HasIndex(r => new { r.ChoreId, r.DoneOn });
            e.HasOne<ChoreEntity>().WithMany().HasForeignKey(r => r.ChoreId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<GroundEntity>().WithMany().HasForeignKey(r => r.GroundId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<BedEntity>().WithMany().HasForeignKey(r => r.BedId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AreaEntity>().WithMany().HasForeignKey(r => r.AreaId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SprayEntity>().WithMany().HasForeignKey(r => r.SprayId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(r => r.PersonId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(r => r.RecordedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SprayPlantingEntity>(e =>
        {
            e.ToTable("spray_plantings");
            e.HasKey(p => new { p.SprayId, p.PlantingId });
            e.Property(p => p.SprayId).HasColumnName("spray_id");
            e.Property(p => p.PlantingId).HasColumnName("planting_id");
            e.HasOne(p => p.Spray).WithMany(s => s.Plantings).HasForeignKey(p => p.SprayId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Planting).WithMany().HasForeignKey(p => p.PlantingId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PlantingMoveEntity>(e =>
        {
            e.ToTable("planting_moves");
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.PlantingId).HasColumnName("planting_id");
            e.Property(m => m.FromBedId).HasColumnName("from_bed_id");
            e.Property(m => m.ToBedId).HasColumnName("to_bed_id");
            e.Property(m => m.ArrivedOn).HasColumnName("arrived_on");
            e.Property(m => m.LeftOn).HasColumnName("left_on");
            e.Property(m => m.MovedAt).HasColumnName("moved_at");
            e.HasOne<PlantingEntity>().WithMany(p => p.Moves).HasForeignKey(m => m.PlantingId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SprayWaitEntity>(e =>
        {
            e.ToTable("spray_waits");
            e.Property(w => w.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(w => w.ProductId).HasColumnName("product_id");
            e.Property(w => w.Subject).HasColumnName("subject");
            e.Property(w => w.PersonId).HasColumnName("person_id");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(w => w.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.Property(w => w.Until).HasColumnName("until");
            e.HasIndex(w => new { w.Subject, w.ProductId }).IsUnique().AreNullsDistinct(false);
            e.HasOne(w => w.Product).WithMany().HasForeignKey(w => w.ProductId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MapMoveEntity>(e =>
        {
            e.ToTable("map_moves");
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.BedId).HasColumnName("bed_id");
            e.Property(m => m.MovedBy).HasColumnName("moved_by");
            e.Property(m => m.MovedAt).HasColumnName("moved_at");
            e.Property(m => m.Added).HasColumnName("added");
            e.Property(m => m.Shape).HasColumnName("shape");
            e.Property(m => m.WidthCm).HasColumnName("width_cm");
            e.Property(m => m.LengthCm).HasColumnName("length_cm");
            e.Property(m => m.AreaId).HasColumnName("area_id");
            // There's no putting a bed back in an area that's gone.
            e.HasOne<AreaEntity>().WithMany().HasForeignKey(m => m.AreaId).OnDelete(DeleteBehavior.Cascade);
            e.Property(m => m.XCm).HasColumnName("x_cm");
            e.Property(m => m.YCm).HasColumnName("y_cm");
            e.Property(m => m.TurnDeg).HasColumnName("turn_deg");
            e.Ignore(m => m.Before);
            e.Property(m => m.FromRevision).HasColumnName("from_revision");
            e.Property(m => m.MadeRevision).HasColumnName("made_revision");
            e.HasIndex(m => new { m.MovedBy, m.MovedAt });
            e.HasOne(m => m.Bed).WithMany().HasForeignKey(m => m.BedId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(m => m.MovedBy).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PlantEntity>(e =>
        {
            e.ToTable("plants", t =>
            {
                t.HasCheckConstraint("ck_plants_start", "start BETWEEN 0 AND 4");
                t.HasCheckConstraint("ck_plants_window", "(sow_from IS NULL) = (sow_to IS NULL) AND sow_from BETWEEN 1 AND 12 AND sow_to BETWEEN 1 AND 12");
                t.HasCheckConstraint("ck_plants_family", "family BETWEEN 0 AND 13");
                t.HasCheckConstraint("ck_plants_seed", "seed_keeps_years BETWEEN 1 AND 50");
                t.HasCheckConstraint("ck_plants_frost", "frost BETWEEN 0 AND 3");
                t.HasCheckConstraint("ck_plants_months_for", "months_for BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_plants_sowing", "sow_every_days BETWEEN 1 AND 365 AND min_soil_c BETWEEN 1 AND 40");
            });
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(60);
            e.Property(p => p.Chosen).HasColumnName("chosen");
            e.Property(p => p.Start).HasColumnName("start");
            e.Property(p => p.SowFrom).HasColumnName("sow_from");
            e.Property(p => p.SowTo).HasColumnName("sow_to");
            e.Property(p => p.DaysFrom).HasColumnName("days_from");
            e.Property(p => p.DaysTo).HasColumnName("days_to");
            e.Property(p => p.SpacingFromCm).HasColumnName("spacing_from_cm");
            e.Property(p => p.SpacingToCm).HasColumnName("spacing_to_cm");
            e.Property(p => p.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(p => p.Source).HasColumnName("source").HasMaxLength(400);
            e.Property(p => p.PantryNote).HasColumnName("pantry_note").HasMaxLength(200).HasDefaultValue("");
            e.Property(p => p.SeedKeepsYears).HasColumnName("seed_keeps_years");
            e.Property(p => p.Family).HasColumnName("family").HasDefaultValue((short)0);
            e.Property(p => p.Frost).HasColumnName("frost").HasDefaultValue((short)0);
            e.Property(p => p.SowEveryDays).HasColumnName("sow_every_days");
            e.Property(p => p.MinSoilC).HasColumnName("min_soil_c");
            e.Property(p => p.Key).HasColumnName("key").HasMaxLength(40);
            e.HasIndex(p => p.Key).IsUnique();
            e.Property(p => p.MonthsFor).HasColumnName("months_for");
            e.Property(p => p.Climbs).HasColumnName("climbs");
            e.Property(p => p.HeightCm).HasColumnName("height_cm");
            e.Property(p => p.OldDays).HasColumnName("old_days").HasDefaultValue(false);
            e.Property(p => p.OldSpacing).HasColumnName("old_spacing").HasDefaultValue(false);
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(p => p.NameKey).IsUnique();
        });
        model.Entity<PlantMonthsEntity>(e =>
        {
            e.ToTable("plant_months", t =>
            {
                t.HasCheckConstraint("ck_plant_months_climate", "climate BETWEEN 1 AND 5");
                t.HasCheckConstraint("ck_plant_months_window", "sow_from BETWEEN 1 AND 12 AND sow_to BETWEEN 1 AND 12");
            });
            e.HasKey(m => new { m.PlantKey, m.Climate });
            e.Property(m => m.PlantKey).HasColumnName("plant_key").HasMaxLength(40);
            e.Property(m => m.Climate).HasColumnName("climate");
            e.Property(m => m.SowFrom).HasColumnName("sow_from");
            e.Property(m => m.SowTo).HasColumnName("sow_to");
            e.Property(m => m.Source).HasColumnName("source").HasMaxLength(200);
            e.Property(m => m.Note).HasColumnName("note").HasMaxLength(200);
        });
        model.Entity<PlantFiguresEntity>(e =>
        {
            e.ToTable("plant_figures", t => t.HasCheckConstraint("ck_plant_figures", "days_from > 0 AND days_to >= days_from AND spacing_from_cm > 0 AND spacing_to_cm >= spacing_from_cm"));
            e.HasKey(f => f.PlantKey);
            e.Property(f => f.PlantKey).HasColumnName("plant_key").HasMaxLength(40);
            e.Property(f => f.DaysFrom).HasColumnName("days_from");
            e.Property(f => f.DaysTo).HasColumnName("days_to");
            e.Property(f => f.SpacingFromCm).HasColumnName("spacing_from_cm");
            e.Property(f => f.SpacingToCm).HasColumnName("spacing_to_cm");
            e.Property(f => f.Source).HasColumnName("source").HasMaxLength(200);
        });
        model.Entity<PlantingEntity>(e =>
        {
            e.ToTable("plantings", t =>
            {
                t.HasCheckConstraint("ck_plantings_outcome", "outcome BETWEEN 0 AND 3");
                t.HasCheckConstraint("ck_plantings_came_up", "came_up BETWEEN 0 AND 3");
                t.HasCheckConstraint("ck_plantings_seeds", "seeds_used > 0");
                t.HasCheckConstraint("ck_plantings_area", "num_nulls(plot_x_cm, plot_y_cm, plot_width_cm, plot_length_cm) IN (0, 4) AND plot_x_cm >= 0 AND plot_y_cm >= 0 AND plot_width_cm > 0 AND plot_length_cm > 0");
                t.HasCheckConstraint("ck_plantings_layout", "layout BETWEEN 0 AND 2 AND spacing_cm > 0 AND row_spacing_cm > 0 AND count > 0");
            });
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.PlantId).HasColumnName("plant_id");
            e.Property(p => p.BedId).HasColumnName("bed_id");
            e.Property(p => p.StartedOn).HasColumnName("started_on");
            e.Property(p => p.Start).HasColumnName("start");
            e.Property(p => p.ReadyOn).HasColumnName("ready_on");
            e.Property(p => p.FinishedOn).HasColumnName("finished_on");
            e.Property(p => p.Outcome).HasColumnName("outcome");
            e.Property(p => p.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(p => p.PacketId).HasColumnName("packet_id");
            e.Property(p => p.Variety).HasColumnName("variety").HasMaxLength(60).HasDefaultValue("");
            e.Property(p => p.CameUp).HasColumnName("came_up").HasDefaultValue((short)0);
            e.Property(p => p.SeedsUsed).HasColumnName("seeds_used");
            e.Ignore(p => p.Plot);
            e.Property(p => p.PlotXCm).HasColumnName("plot_x_cm");
            e.Property(p => p.PlotYCm).HasColumnName("plot_y_cm");
            e.Property(p => p.PlotWidthCm).HasColumnName("plot_width_cm");
            e.Property(p => p.PlotLengthCm).HasColumnName("plot_length_cm");
            e.Property(p => p.Layout).HasColumnName("layout").HasDefaultValue((short)0);
            e.Property(p => p.SpacingCm).HasColumnName("spacing_cm");
            e.Property(p => p.RowSpacingCm).HasColumnName("row_spacing_cm");
            e.Property(p => p.Count).HasColumnName("count");
            // What a change was drawn from: two at once can't both win.
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
            e.Property(p => p.SupportId).HasColumnName("support_id");
            e.Property(p => p.BeforeSupports).HasColumnName("before_supports").HasDefaultValue(false);
            e.HasIndex(p => p.ReadyOn);
            e.HasOne(p => p.Support).WithMany().HasForeignKey(p => p.SupportId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(p => p.Plant).WithMany().HasForeignKey(p => p.PlantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Packet).WithMany().HasForeignKey(p => p.PacketId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(p => p.Bed).WithMany().HasForeignKey(p => p.BedId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SeedPacketEntity>(e =>
        {
            e.ToTable("seed_packets", t =>
            {
                t.HasCheckConstraint("ck_seed_packets_origin", "origin BETWEEN 1 AND 3");
                t.HasCheckConstraint("ck_seed_packets_left", "amount_left BETWEEN 1 AND 4 AND (seeds_left IS NULL OR (seeds_left > 0 AND amount_left < 4))");
            });
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.PlantId).HasColumnName("plant_id");
            e.Property(p => p.Variety).HasColumnName("variety").HasMaxLength(60);
            e.Property(p => p.Origin).HasColumnName("origin");
            e.Property(p => p.Supplier).HasColumnName("supplier").HasMaxLength(60);
            e.Property(p => p.PackedOn).HasColumnName("packed_on");
            e.Property(p => p.UseBy).HasColumnName("use_by");
            e.Property(p => p.AmountLeft).HasColumnName("amount_left");
            e.Property(p => p.SeedsLeft).HasColumnName("seeds_left");
            e.Property(p => p.KeptIn).HasColumnName("kept_in").HasMaxLength(60);
            e.Property(p => p.DepthMm).HasColumnName("depth_mm");
            e.Property(p => p.SpacingCm).HasColumnName("spacing_cm");
            e.Property(p => p.RowSpacingCm).HasColumnName("row_spacing_cm");
            e.Property(p => p.DaysFrom).HasColumnName("days_from");
            e.Property(p => p.DaysTo).HasColumnName("days_to");
            e.Property(p => p.SavedFrom).HasColumnName("saved_from");
            e.Property(p => p.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(p => p.AddedBy).HasColumnName("added_by");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
            e.HasOne(p => p.Plant).WithMany().HasForeignKey(p => p.PlantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(p => p.Source).WithMany().HasForeignKey(p => p.SavedFrom).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(p => p.AddedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<JobTickEntity>(e =>
        {
            e.ToTable("job_ticks", t => t.HasCheckConstraint("ck_job_ticks_kind", "kind BETWEEN 1 AND 4 OR kind = 7"));
            // One a day: two people ticking it at once is once.
            e.HasKey(t => new { t.Kind, t.About, t.DoneOn });
            e.Property(t => t.Kind).HasColumnName("kind");
            e.Property(t => t.About).HasColumnName("about");
            e.Property(t => t.DoneOn).HasColumnName("done_on");
            e.Property(t => t.DoneBy).HasColumnName("done_by");
            e.HasOne<PersonRow>().WithMany().HasForeignKey(t => t.DoneBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<HarvestEntity>(e =>
        {
            e.ToTable("harvests", t =>
            {
                t.HasCheckConstraint("ck_harvests_unit", "unit BETWEEN 1 AND 4");
                t.HasCheckConstraint("ck_harvests_amount", "amount > 0");
            });
            e.Property(h => h.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(h => h.PlantId).HasColumnName("plant_id");
            e.Property(h => h.PlantingId).HasColumnName("planting_id");
            e.Property(h => h.TreeId).HasColumnName("tree_id");
            e.Property(h => h.PickedOn).HasColumnName("picked_on");
            e.Property(h => h.Amount).HasColumnName("amount").HasPrecision(9, 3);
            e.Property(h => h.Unit).HasColumnName("unit");
            e.Property(h => h.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(h => h.PickedBy).HasColumnName("picked_by");
            e.Property(h => h.PantryWanted).HasColumnName("pantry_wanted");
            e.Property(h => h.InPantryAt).HasColumnName("in_pantry_at");
            e.Property(h => h.RecordedAt).HasColumnName("recorded_at");
            e.HasIndex(h => h.PickedOn);
            e.HasOne(h => h.Plant).WithMany().HasForeignKey(h => h.PlantId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(h => h.Planting).WithMany().HasForeignKey(h => h.PlantingId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(h => h.Tree).WithMany().HasForeignKey(h => h.TreeId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<PersonRow>().WithMany().HasForeignKey(h => h.PickedBy).OnDelete(DeleteBehavior.SetNull);
        });
    }
}

/// <summary>For <c>dotnet ef</c> only: it writes migrations and never connects.</summary>
internal sealed class DesignTime : IDesignTimeDbContextFactory<PotagerDbContext>
{
    public PotagerDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PotagerDbContext>().UseNpgsql("Host=unused", n => n.MigrationsHistoryTable("__migrations", PotagerDbContext.Schema)).Options);
}
