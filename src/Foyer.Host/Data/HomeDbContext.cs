using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Foyer.Host.Data;

/// <summary>What every part shares, in the schema <c>home</c>. It only gains things from one version to the next: an older part may still be reading it.</summary>
public sealed class HomeDbContext(DbContextOptions<HomeDbContext> options) : PartDbContext(options)
{
    public const string Schema = "home";

    public DbSet<PersonEntity> People => Set<PersonEntity>();
    public DbSet<HouseholdEntity> Households => Set<HouseholdEntity>();
    public DbSet<MembershipEntity> Memberships => Set<MembershipEntity>();
    public DbSet<SignInEntity> SignIns => Set<SignInEntity>();
    public DbSet<KeptSignInEntity> KeptSignIns => Set<KeptSignInEntity>();
    public DbSet<UsedProofEntity> UsedProofs => Set<UsedProofEntity>();
    public DbSet<MergeEntity> Merges => Set<MergeEntity>();
    public DbSet<MergeRequestEntity> MergeRequests => Set<MergeRequestEntity>();
    public DbSet<ChangingPeopleEntity> ChangingPeople => Set<ChangingPeopleEntity>();
    public DbSet<PartEntity> Parts => Set<PartEntity>();
    public DbSet<RunningPartEntity> RunningParts => Set<RunningPartEntity>();

    public DbSet<PersonAccessEntity> PersonAccess => Set<PersonAccessEntity>();
    public DbSet<AccessChangeEntity> AccessChanges => Set<AccessChangeEntity>();
    public DbSet<AssistantGrantEntity> AssistantGrants => Set<AssistantGrantEntity>();
    public DbSet<AssistantAskEntity> AssistantAsks => Set<AssistantAskEntity>();
    public DbSet<AssistantActEntity> AssistantActs => Set<AssistantActEntity>();
    public DbSet<ConnectionEntity> Connections => Set<ConnectionEntity>();
    public DbSet<CalendarEntity> Calendars => Set<CalendarEntity>();
    public DbSet<CalendarEventEntity> CalendarEvents => Set<CalendarEventEntity>();
    public DbSet<PushDeviceEntity> PushDevices => Set<PushDeviceEntity>();
    public DbSet<NotificationChoiceEntity> NotificationChoices => Set<NotificationChoiceEntity>();
    public DbSet<NotificationSentEntity> NotificationsSent => Set<NotificationSentEntity>();
    public DbSet<VapidKeyEntity> VapidKeys => Set<VapidKeyEntity>();
    public DbSet<LumenConversationEntity> LumenConversations => Set<LumenConversationEntity>();
    public DbSet<LumenMessageEntity> LumenMessages => Set<LumenMessageEntity>();
    public DbSet<LumenAnsweringEntity> LumenAnswering => Set<LumenAnsweringEntity>();
    public DbSet<LumenDraftEntity> LumenDrafts => Set<LumenDraftEntity>();
    public DbSet<LumenUseEntity> LumenUse => Set<LumenUseEntity>();
    public DbSet<ModelUseEntity> ModelUse => Set<ModelUseEntity>();
    public DbSet<NoticeEntity> Notices => Set<NoticeEntity>();
    public DbSet<HeardBackEntity> HeardBack => Set<HeardBackEntity>();
    public DbSet<TakenBackEntity> TakenBack => Set<TakenBackEntity>();
    public DbSet<ClearedAttentionEntity> ClearedAttention => Set<ClearedAttentionEntity>();

    public DbSet<DueEntity> Due => Set<DueEntity>();

    public DbSet<SetupStepEntity> SetupSteps => Set<SetupStepEntity>();
    public DbSet<SetupOwnStepEntity> SetupOwnSteps => Set<SetupOwnStepEntity>();

    public DbSet<FileEntity> Files => Set<FileEntity>();
    public DbSet<FilesLookedAtEntity> FilesLookedAt => Set<FilesLookedAtEntity>();
    public DbSet<FilesMarkEntity> FilesMark => Set<FilesMarkEntity>();

    public DbSet<WeatherPlaceEntity> WeatherPlace => Set<WeatherPlaceEntity>();
    public DbSet<WeatherHourEntity> WeatherHours => Set<WeatherHourEntity>();
    public DbSet<WeatherDayEntity> WeatherDays => Set<WeatherDayEntity>();
    public DbSet<ClimateMonthEntity> ClimateMonths => Set<ClimateMonthEntity>();
    public DbSet<HomeEntity> Homes => Set<HomeEntity>();
    public DbSet<HomeMonthEntity> HomeMonths => Set<HomeMonthEntity>();
    public DbSet<MoveEntity> Moves => Set<MoveEntity>();
    public DbSet<MovingJobEntity> MovingJobs => Set<MovingJobEntity>();

    /// <summary>PostgreSQL's own, for a query: what's long is compared without being sent.</summary>
    public static string Md5(string said) => throw new NotSupportedException("Only in a query.");

    // Npgsql's own wraps a database that's away in an InvalidOperationException, which nothing that makes do without it would know.
    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseNpgsql(n => n.ExecutionStrategy(d => new NonRetryingExecutionStrategy(d)));

    private static void Place<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e) where T : PlaceFacts
    {
        e.Property(p => p.Town).HasColumnName("town").HasMaxLength(80);
        e.Property(p => p.LatitudeTenths).HasColumnName("latitude_tenths");
        e.Property(p => p.LongitudeTenths).HasColumnName("longitude_tenths");
        e.Property(p => p.ElevationM).HasColumnName("elevation_m");
        e.Property(p => p.Climate).HasColumnName("climate");
        e.Property(p => p.SuggestedClimate).HasColumnName("suggested_climate");
        e.Property(p => p.FirstFrost).HasColumnName("first_frost");
        e.Property(p => p.LastFrost).HasColumnName("last_frost");
        e.Property(p => p.OwnFirstFrost).HasColumnName("own_first_frost");
        e.Property(p => p.OwnLastFrost).HasColumnName("own_last_frost");
        e.Property(p => p.Source).HasColumnName("source");
        e.Property(p => p.HouseWeather).HasColumnName("house_weather").HasMaxLength(255);
        e.Property(p => p.RainSensor).HasColumnName("rain_sensor").HasMaxLength(255);
        e.Property(p => p.WindSensor).HasColumnName("wind_sensor").HasMaxLength(255);
        e.Property(p => p.GustSensor).HasColumnName("gust_sensor").HasMaxLength(255);
        e.Property(p => p.TemperatureSensor).HasColumnName("temperature_sensor").HasMaxLength(255);
        e.Property(p => p.HumiditySensor).HasColumnName("humidity_sensor").HasMaxLength(255);
        e.Property(p => p.FillIn).HasColumnName("fill_in");
        e.Property(p => p.HouseCredit).HasColumnName("house_credit").HasMaxLength(200);
        e.Ignore(p => p.AsksOpenMeteo);
        e.Ignore(p => p.UsualFirstFrost);
        e.Ignore(p => p.UsualLastFrost);
        e.Property(p => p.ClimateFrom).HasColumnName("climate_from");
        e.Property(p => p.ClimateTo).HasColumnName("climate_to");
    }

    private static void Figures<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e) where T : MonthFacts
    {
        e.Property(m => m.MeanMinC).HasColumnName("mean_min_c").HasPrecision(4, 1);
        e.Property(m => m.MeanMaxC).HasColumnName("mean_max_c").HasPrecision(4, 1);
        e.Property(m => m.MeanRainMm).HasColumnName("mean_rain_mm").HasPrecision(6, 1);
        e.Property(m => m.MeanEt0Mm).HasColumnName("mean_et0_mm").HasPrecision(5, 2);
        e.Property(m => m.FrostNights).HasColumnName("frost_nights").HasPrecision(4, 1);
    }

    public override IReadOnlyDictionary<Type, string> Installations { get; } = new Dictionary<Type, string>
    {
        [typeof(HouseholdEntity)] = "the list of homes",
        [typeof(KeptSignInEntity)] = "a browser's session, found by its random id",
        [typeof(UsedProofEntity)] = "proofs between our own containers, each good once: a random number",
        [typeof(VapidKeyEntity)] = "one push key for all, or phones would need signing up again",
        [typeof(SettingTrialEntity)] = "trials of the installation's own settings",
        [typeof(FileEntity)] = "the file store, when it's the database: as in any other store, a file's name says whose it is",
        [typeof(FilesMarkEntity)] = "whose the file store is",
        [typeof(FilesLookedAtEntity)] = "when each part's folder was last tidied",
        [typeof(RunningPartEntity)] = "which container runs each part",
        [typeof(ServerSettingValueEntity)] = "what whoever runs Foyer says of a setting, for every home",
        [typeof(ServerSettingChangeEntity)] = "the history of those",
        [typeof(ServerSettingsVersionEntity)] = "moves with each of those",
        [typeof(ServerMarkEntity)] = "what Foyer notes for itself",
        [typeof(DueEntity)] = "when each piece of work is next due: whose, which and when. The loop asks for every home at once",
    };

    // These hold the installation's rows and a home's, until step 10 (Whose.Both).
    public override bool HasNoHomeYet(Type row) =>
        row == typeof(PartEntity) || row == typeof(SettingEntity) || row == typeof(SettingValueEntity) || row == typeof(SettingChangeEntity) || row == typeof(SettingsVersionEntity);

    protected override void OnPartModelCreating(ModelBuilder model)
    {
        model.HasDefaultSchema(Schema);
        model.HasDbFunction(() => Md5("")).HasName("md5").IsBuiltIn();
        model.Entity<PersonEntity>(e =>
        {
            e.ToTable("people", t => t.HasCheckConstraint("ck_people_role", "role IN (1, 2)"));
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id");
            e.Property(p => p.Name).HasColumnName("name").HasMaxLength(40);
            e.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(40);
            e.Property(p => p.Role).HasColumnName("role");
            e.Property(p => p.Colour).HasColumnName("colour");
            e.Property(p => p.Subject).HasColumnName("subject").HasMaxLength(200);
            e.Property(p => p.SignedInAsAdult).HasColumnName("signed_in_as_adult");
            e.Property(p => p.TimeZone).HasColumnName("time_zone").HasMaxLength(64);
            e.Property(p => p.DeviceZone).HasColumnName("device_zone").HasMaxLength(64);
            e.Property(p => p.BirthYear).HasColumnName("birth_year");
            // With a default: the version before still adds people while this one starts.
            e.Property(p => p.NeverSignsIn).HasColumnName("never_signs_in").HasDefaultValue(false);
            e.Property(p => p.CreatedAt).HasColumnName("created_at");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(p => p.NameKey).IsUnique();
            e.HasIndex(p => p.Subject).IsUnique();
        });
        model.Entity<HouseholdEntity>(e =>
        {
            e.ToTable("households");
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).HasColumnName("id");
            e.Property(h => h.Name).HasColumnName("name").HasMaxLength(60);
            e.Property(h => h.CreatedAt).HasColumnName("created_at");
            e.Property(h => h.UsedAt).HasColumnName("used_at");
        });
        model.Entity<DueEntity>(e =>
        {
            e.ToTable("due");
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(d => d.HouseholdId).HasColumnName("household_id");
            e.Property(d => d.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(d => d.Job).HasColumnName("job").HasMaxLength(60);
            e.Property(d => d.Tidy).HasColumnName("tidy");
            e.Property(d => d.At).HasColumnName("at");
            e.Property(d => d.TakenUntil).HasColumnName("taken_until");
            e.Property(d => d.Turn).HasColumnName("turn");
            e.Property(d => d.Failures).HasColumnName("failures");
            // The installation's own have no home, and are there once all the same.
            e.HasIndex(d => new { d.HouseholdId, d.Part, d.Job }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(d => d.At);
            e.HasOne<HouseholdEntity>().WithMany().HasForeignKey(d => d.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MembershipEntity>(e =>
        {
            e.ToTable("memberships", t => t.HasCheckConstraint("ck_memberships_kind", "kind IN (1, 2, 3)"));
            e.HasKey(m => new { m.HouseholdId, m.PersonId });
            e.Property(m => m.HouseholdId).HasColumnName("household_id");
            e.Property(m => m.PersonId).HasColumnName("person_id");
            e.Property(m => m.Kind).HasColumnName("kind");
            e.Property(m => m.EndsOn).HasColumnName("ends_on");
            e.Property(m => m.CreatedAt).HasColumnName("created_at");
            e.Property(m => m.UpdatedAt).HasColumnName("updated_at");
            e.HasIndex(m => m.PersonId);
            e.HasOne<HouseholdEntity>().WithMany().HasForeignKey(m => m.HouseholdId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(m => m.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SignInEntity>(e =>
        {
            e.ToTable("sign_ins");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.PersonId).HasColumnName("person_id");
            e.Property(s => s.Issuer).HasColumnName("issuer").HasMaxLength(300);
            e.Property(s => s.Subject).HasColumnName("subject").HasMaxLength(200);
            e.Property(s => s.ObjectId).HasColumnName("object_id").HasMaxLength(200);
            e.Property(s => s.Unconfirmed).HasColumnName("unconfirmed").HasDefaultValue(false);
            e.Property(s => s.LinkedAt).HasColumnName("linked_at");
            e.Property(s => s.LinkedBy).HasColumnName("linked_by").HasMaxLength(40);
            e.Property(s => s.Username).HasColumnName("username").HasMaxLength(320);
            // One each, as people.subject has room for one.
            e.HasIndex(s => s.PersonId).IsUnique();
            // Two whose issuer isn't known yet can't have the same subject either.
            e.HasIndex(s => new { s.Issuer, s.Subject }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(s => new { s.Issuer, s.ObjectId }).IsUnique().HasFilter("object_id IS NOT NULL");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<KeptSignInEntity>(e =>
        {
            e.ToTable("kept_sign_ins");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id");
            e.Property(s => s.Subject).HasColumnName("subject").HasMaxLength(200);
            e.Property(s => s.Tokens).HasColumnName("tokens");
            e.Property(s => s.AskAt).HasColumnName("ask_at");
            e.Property(s => s.GoodUntil).HasColumnName("good_until");
            e.Property(s => s.StartedAt).HasColumnName("started_at");
            e.Property(s => s.UsedAt).HasColumnName("used_at");
            e.Property(s => s.EndsAt).HasColumnName("ends_at");
            e.HasIndex(s => s.EndsAt);
        });
        model.Entity<UsedProofEntity>(e =>
        {
            e.ToTable("used_proofs");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(p => p.Until).HasColumnName("until");
            e.HasIndex(p => p.Until);
        });
        model.Entity<ChangingPeopleEntity>(e =>
        {
            e.ToTable("changing_people");
            e.HasKey(c => c.HouseholdId);
            e.Property(c => c.HouseholdId).HasColumnName("household_id").ValueGeneratedNever();
            e.Property(c => c.Holder).HasColumnName("holder");
            e.Property(c => c.Until).HasColumnName("until");
            e.HasOne<HouseholdEntity>().WithOne().HasForeignKey<ChangingPeopleEntity>(c => c.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MergeEntity>(e =>
        {
            e.ToTable("merges");
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.PersonId).HasColumnName("person_id");
            e.Property(m => m.OtherId).HasColumnName("other_id");
            e.Property(m => m.OtherName).HasColumnName("other_name").HasMaxLength(40);
            e.Property(m => m.ByName).HasColumnName("by_name").HasMaxLength(40);
            e.Property(m => m.BySubject).HasColumnName("by_subject").HasMaxLength(200);
            e.Property(m => m.ByIssuer).HasColumnName("by_issuer").HasMaxLength(300);
            e.Property(m => m.ByObjectId).HasColumnName("by_object_id").HasMaxLength(200);
            e.Property(m => m.At).HasColumnName("at");
            e.HasIndex(m => m.PersonId);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(m => m.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MergeRequestEntity>(e =>
        {
            e.ToTable("merge_requests");
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.KeepId).HasColumnName("keep_id");
            e.Property(m => m.OtherId).HasColumnName("other_id");
            e.Property(m => m.AskedBy).HasColumnName("asked_by");
            e.Property(m => m.AskedAt).HasColumnName("asked_at");
            // One at a time from each: asking again changes what's asked.
            e.HasIndex(m => m.AskedBy).IsUnique();
            foreach (var person in new[] { nameof(MergeRequestEntity.KeepId), nameof(MergeRequestEntity.OtherId), nameof(MergeRequestEntity.AskedBy) })
            {
                e.HasOne<PersonEntity>().WithMany().HasForeignKey(person).OnDelete(DeleteBehavior.Cascade);
            }
        });
        model.Entity<PersonAccessEntity>(e =>
        {
            e.ToTable("person_access");
            e.HasKey(a => new { a.PersonId, a.What });
            e.Property(a => a.PersonId).HasColumnName("person_id");
            e.Property(a => a.What).HasColumnName("what").HasMaxLength(80);
            e.Property(a => a.Allowed).HasColumnName("allowed");
            e.Property(a => a.UpdatedAt).HasColumnName("updated_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AccessChangeEntity>(e =>
        {
            e.ToTable("access_changes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(c => c.Who).HasColumnName("who").HasMaxLength(40);
            e.Property(c => c.ByWhom).HasColumnName("by_whom").HasMaxLength(40);
            e.Property(c => c.Allowed).HasColumnName("allowed");
            e.Property(c => c.At).HasColumnName("at");
            e.HasIndex(c => new { c.Part, c.Id });
        });
        model.Entity<ConnectionEntity>(e =>
        {
            e.ToTable("connections", t => t.HasCheckConstraint("ck_connections_state", "state BETWEEN 1 AND 3"));
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.Service).HasColumnName("service").HasMaxLength(40);
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.Account).HasColumnName("account").HasMaxLength(200);
            e.Property(c => c.Address).HasColumnName("address").HasMaxLength(300);
            e.Property(c => c.Secret).HasColumnName("secret");
            e.Property(c => c.State).HasColumnName("state");
            e.Property(c => c.ConnectedAt).HasColumnName("connected_at");
            e.Property(c => c.WorkedAt).HasColumnName("worked_at");
            // One of each for the household, and for each person.
            e.HasIndex(c => new { c.Service, c.PersonId }).IsUnique().AreNullsDistinct(false);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<CalendarEntity>(e =>
        {
            e.ToTable("calendars", t => t.HasCheckConstraint("ck_calendars_sharing", "sharing BETWEEN 1 AND 3"));
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.SourceId).HasColumnName("source_id").HasMaxLength(500);
            e.Property(c => c.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(c => c.IsMain).HasColumnName("is_main");
            e.Property(c => c.Sharing).HasColumnName("sharing");
            e.Property(c => c.IsListed).HasColumnName("is_listed");
            e.Property(c => c.ReadAt).HasColumnName("read_at");
            e.Property(c => c.Address).HasColumnName("address");
            e.Property(c => c.Problem).HasColumnName("problem").HasMaxLength(200);
            e.HasIndex(c => new { c.PersonId, c.SourceId }).IsUnique();
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<CalendarEventEntity>(e =>
        {
            e.ToTable("calendar_events");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.CalendarId).HasColumnName("calendar_id");
            e.Property(c => c.StartsAt).HasColumnName("starts_at");
            e.Property(c => c.EndsAt).HasColumnName("ends_at");
            e.Property(c => c.AllDay).HasColumnName("all_day");
            e.Property(c => c.Title).HasColumnName("title").HasMaxLength(300);
            e.Property(c => c.Place).HasColumnName("place").HasMaxLength(300);
            e.HasIndex(c => c.StartsAt);
            e.HasOne<CalendarEntity>().WithMany().HasForeignKey(c => c.CalendarId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<WeatherPlaceEntity>(e =>
        {
            e.ToTable("weather_place", t =>
            {
                t.HasCheckConstraint("ck_weather_place_one", "id = 1");
                t.HasCheckConstraint("ck_weather_place_where", "latitude_tenths BETWEEN -900 AND 900 AND longitude_tenths BETWEEN -1800 AND 1800");
                t.HasCheckConstraint("ck_weather_place_height", "elevation_m BETWEEN 0 AND 5000 AND elevation_m % 50 = 0");
                t.HasCheckConstraint("ck_weather_place_climate", "climate BETWEEN 0 AND 5 AND suggested_climate BETWEEN 0 AND 5");
                t.HasCheckConstraint("ck_weather_place_source", "source BETWEEN 0 AND 2 AND (source = 2) = (house_weather IS NOT NULL) AND (source = 2 OR NOT fill_in)");
                t.HasCheckConstraint("ck_weather_place_own_frost", "(own_first_frost IS NULL) = (own_last_frost IS NULL)");
            });
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
            Place(e);
            e.Property(p => p.Trouble).HasColumnName("trouble").HasMaxLength(300);
            e.Property(p => p.SetBy).HasColumnName("set_by");
            e.Property(p => p.SetAt).HasColumnName("set_at");
            e.Property(p => p.NextFetchAt).HasColumnName("next_fetch_at");
            e.Property(p => p.LastTriedAt).HasColumnName("last_tried_at");
            e.Property(p => p.LastOkAt).HasColumnName("last_ok_at");
            e.Property(p => p.HoursAt).HasColumnName("hours_at");
            e.Property(p => p.Failures).HasColumnName("failures");
            e.Property(p => p.UpdatedAt).HasColumnName("updated_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(p => p.SetBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<WeatherHourEntity>(e =>
        {
            e.ToTable("weather_hours");
            e.HasKey(h => h.At);
            e.Property(h => h.At).HasColumnName("at").ValueGeneratedNever();
            e.Property(h => h.TemperatureC).HasColumnName("temperature_c").HasPrecision(4, 1);
            e.Property(h => h.HumidityPct).HasColumnName("humidity_pct");
            e.Property(h => h.DewPointC).HasColumnName("dew_point_c").HasPrecision(4, 1);
            e.Property(h => h.RainMm).HasColumnName("rain_mm").HasPrecision(5, 2);
            e.Property(h => h.RainChancePct).HasColumnName("rain_chance_pct");
            e.Property(h => h.WindKmh).HasColumnName("wind_kmh").HasPrecision(5, 1);
            e.Property(h => h.ForecastWindKmh).HasColumnName("forecast_wind_kmh").HasPrecision(5, 1);
            e.Property(h => h.GustKmh).HasColumnName("gust_kmh").HasPrecision(5, 1);
            e.Property(h => h.WindFromDeg).HasColumnName("wind_from_deg");
            e.Property(h => h.CloudPct).HasColumnName("cloud_pct");
            e.Property(h => h.Et0Mm).HasColumnName("et0_mm").HasPrecision(5, 2);
            e.Property(h => h.SoilC).HasColumnName("soil_c").HasPrecision(4, 1);
            e.Property(h => h.Forecast).HasColumnName("forecast");
        });
        model.Entity<WeatherDayEntity>(e =>
        {
            e.ToTable("weather_days");
            e.HasKey(d => d.Day);
            e.Property(d => d.Day).HasColumnName("day").ValueGeneratedNever();
            e.Property(d => d.MinC).HasColumnName("min_c").HasPrecision(4, 1);
            e.Property(d => d.MaxC).HasColumnName("max_c").HasPrecision(4, 1);
            e.Property(d => d.RainMm).HasColumnName("rain_mm").HasPrecision(7, 2);
            e.Property(d => d.Et0Mm).HasColumnName("et0_mm").HasPrecision(6, 2);
            e.Property(d => d.Et0Rough).HasColumnName("et0_rough");
            e.Property(d => d.GustKmh).HasColumnName("gust_kmh").HasPrecision(5, 1);
            e.Property(d => d.Hours).HasColumnName("hours");
            e.Property(d => d.Forecast).HasColumnName("forecast");
        });
        model.Entity<ClimateMonthEntity>(e =>
        {
            e.ToTable("climate_months", t => t.HasCheckConstraint("ck_climate_months_month", "month BETWEEN 1 AND 12"));
            e.HasKey(m => m.Month);
            e.Property(m => m.Month).HasColumnName("month").ValueGeneratedNever();
            Figures(e);
        });
        model.Entity<HomeEntity>(e =>
        {
            e.ToTable("homes", t =>
            {
                t.HasCheckConstraint("ck_homes_where", "latitude_tenths BETWEEN -900 AND 900 AND longitude_tenths BETWEEN -1800 AND 1800");
                t.HasCheckConstraint("ck_homes_dates", "until_at IS NULL OR from_at IS NULL OR from_at < until_at");
            });
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(h => h.Name).HasColumnName("name").HasMaxLength(80);
            Place(e);
            e.Property(h => h.Zone).HasColumnName("zone").HasMaxLength(64);
            e.Property(h => h.FromAt).HasColumnName("from_at");
            e.Property(h => h.UntilAt).HasColumnName("until_at");
            e.Property(h => h.LookAt).HasColumnName("look_at");
            e.Ignore(h => h.HasPlace);
        });
        model.Entity<HomeMonthEntity>(e =>
        {
            e.ToTable("home_months", t => t.HasCheckConstraint("ck_home_months_month", "month BETWEEN 1 AND 12"));
            e.HasKey(m => new { m.HomeId, m.Month });
            e.Property(m => m.HomeId).HasColumnName("home_id");
            e.Property(m => m.Month).HasColumnName("month").ValueGeneratedNever();
            Figures(e);
            e.HasOne<HomeEntity>().WithMany().HasForeignKey(m => m.HomeId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MoveEntity>(e =>
        {
            e.ToTable("moves");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.FromHome).HasColumnName("from_home");
            e.Property(m => m.ToHome).HasColumnName("to_home");
            e.Property(m => m.Day).HasColumnName("day");
            e.Property(m => m.PlannedBy).HasColumnName("planned_by");
            e.Property(m => m.PlannedAt).HasColumnName("planned_at");
            e.Property(m => m.SwitchedAt).HasColumnName("switched_at");
            e.Property(m => m.SwitchedBy).HasColumnName("switched_by");
            e.Property(m => m.TakenBackAt).HasColumnName("taken_back_at");
            e.Property(m => m.TakenBackBy).HasColumnName("taken_back_by");
            e.HasIndex(m => m.ToHome).IsUnique();
            e.HasOne<HomeEntity>().WithMany().HasForeignKey(m => m.FromHome).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<HomeEntity>().WithMany().HasForeignKey(m => m.ToHome).OnDelete(DeleteBehavior.Restrict);
            foreach (var who in (string[])[nameof(MoveEntity.PlannedBy), nameof(MoveEntity.SwitchedBy), nameof(MoveEntity.TakenBackBy)]) e.HasOne<PersonEntity>().WithMany().HasForeignKey(who).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<MovingJobEntity>(e =>
        {
            e.ToTable("moving_jobs", t => t.HasCheckConstraint("ck_moving_jobs_kind", "kind BETWEEN 1 AND 2"));
            e.HasKey(j => j.Id);
            e.Property(j => j.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(j => j.MoveId).HasColumnName("move_id");
            e.Property(j => j.Kind).HasColumnName("kind");
            e.Property(j => j.Name).HasColumnName("name").HasMaxLength(120);
            e.Property(j => j.Note).HasColumnName("note").HasMaxLength(300);
            e.Property(j => j.Key).HasColumnName("key").HasMaxLength(100);
            e.Property(j => j.DaysFrom).HasColumnName("days_from");
            e.Property(j => j.Day).HasColumnName("day");
            e.Property(j => j.PersonId).HasColumnName("person_id");
            e.Property(j => j.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(j => j.AddedBy).HasColumnName("added_by");
            e.Property(j => j.AddedAt).HasColumnName("added_at");
            e.Property(j => j.DoneAt).HasColumnName("done_at");
            e.Property(j => j.DoneBy).HasColumnName("done_by");
            e.HasIndex(j => new { j.MoveId, j.Key }).IsUnique();
            e.HasOne<MoveEntity>().WithMany().HasForeignKey(j => j.MoveId).OnDelete(DeleteBehavior.Cascade);
            foreach (var who in (string[])[nameof(MovingJobEntity.PersonId), nameof(MovingJobEntity.AddedBy), nameof(MovingJobEntity.DoneBy)]) e.HasOne<PersonEntity>().WithMany().HasForeignKey(who).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SettingEntity>(e =>
        {
            e.ToTable("settings");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id").HasMaxLength(80);
            e.Property(s => s.Value).HasColumnName("value").HasMaxLength(500);
            e.Property(s => s.Usual).HasColumnName("usual").HasMaxLength(500);
            e.Property(s => s.ChangedBy).HasColumnName("changed_by");
            e.Property(s => s.ChangedAt).HasColumnName("changed_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.ChangedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SettingValueEntity>(e =>
        {
            e.ToTable("setting_values");
            e.HasKey(v => v.Id);
            e.Property(v => v.Id).HasColumnName("id");
            e.Property(v => v.Setting).HasColumnName("setting").HasMaxLength(100);
            e.Property(v => v.Level).HasColumnName("level");
            e.Property(v => v.PersonId).HasColumnName("person_id");
            e.Property(v => v.Subject).HasColumnName("subject").HasMaxLength(80);
            e.Property(v => v.Value).HasColumnName("value").HasMaxLength(Setting.Longest);
            e.Property(v => v.Least).HasColumnName("least");
            e.Property(v => v.Most).HasColumnName("most");
            e.PrimitiveCollection(v => v.Choices).HasColumnName("choices");
            e.Property(v => v.Locked).HasColumnName("locked");
            e.Property(v => v.FixedAt).HasColumnName("fixed_at").HasMaxLength(Setting.Longest);
            e.Property(v => v.SaidOn).HasColumnName("said_on");
            e.Property(v => v.Version).HasColumnName("version");
            e.Property(v => v.ChangedBy).HasColumnName("changed_by");
            e.Property(v => v.ChangedAt).HasColumnName("changed_at");
            e.HasIndex(v => new { v.Setting, v.Level, v.PersonId, v.Subject }).IsUnique().AreNullsDistinct(false);
            e.HasIndex(v => v.Version);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(v => v.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(v => v.ChangedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SettingChangeEntity>(e =>
        {
            e.ToTable("setting_changes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Setting).HasColumnName("setting").HasMaxLength(100);
            e.Property(c => c.Level).HasColumnName("level");
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.Subject).HasColumnName("subject").HasMaxLength(80);
            e.Property(c => c.ValueBefore).HasColumnName("value_before").HasMaxLength(Setting.Longest);
            e.Property(c => c.Value).HasColumnName("value").HasMaxLength(Setting.Longest);
            e.Property(c => c.Least).HasColumnName("least");
            e.Property(c => c.Most).HasColumnName("most");
            e.PrimitiveCollection(c => c.Choices).HasColumnName("choices");
            e.Property(c => c.Locked).HasColumnName("locked");
            e.Property(c => c.ChangedBy).HasColumnName("changed_by");
            e.Property(c => c.At).HasColumnName("at");
            e.HasIndex(c => new { c.Setting, c.At });
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.ChangedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SettingTrialEntity>(e =>
        {
            e.ToTable("setting_trials");
            e.HasKey(t => t.Setting);
            e.Property(t => t.Setting).HasColumnName("setting").HasMaxLength(100);
            e.Property(t => t.Id).HasColumnName("id");
            e.Property(t => t.ValueBefore).HasColumnName("value_before").HasMaxLength(Setting.Longest);
            e.Property(t => t.Since).HasColumnName("since");
            e.Property(t => t.Until).HasColumnName("until");
        });
        model.Entity<SettingsVersionEntity>(e =>
        {
            e.ToTable("settings_version");
            e.HasKey(v => v.Id);
            e.Property(v => v.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(v => v.Version).HasColumnName("version");
            e.Property(v => v.Began).HasColumnName("began");
        });
        model.Entity<FeatureChoiceEntity>(e =>
        {
            e.ToTable("feature_choices");
            e.HasKey(c => new { c.Feature, c.Subject });
            e.Property(c => c.Feature).HasColumnName("feature").HasMaxLength(80);
            e.Property(c => c.Subject).HasColumnName("subject").HasMaxLength(80);
            e.Property(c => c.On).HasColumnName("on_");
            e.Property(c => c.ChangedBy).HasColumnName("changed_by");
            e.Property(c => c.ChangedAt).HasColumnName("changed_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.ChangedBy).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<LumenConversationEntity>(e =>
        {
            e.ToTable("lumen_conversations");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(c => c.Title).HasColumnName("title").HasMaxLength(100);
            e.Property(c => c.AskedAt).HasColumnName("asked_at");
            e.HasIndex(c => new { c.PersonId, c.AskedAt });
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<LumenAnsweringEntity>(e =>
        {
            e.ToTable("lumen_answering");
            e.HasKey(a => a.ConversationId);
            e.Property(a => a.ConversationId).HasColumnName("conversation_id").ValueGeneratedNever();
            e.Property(a => a.Holder).HasColumnName("holder");
            e.Property(a => a.Subject).HasColumnName("subject");
            e.Property(a => a.Text).HasColumnName("text");
            e.PrimitiveCollection(a => a.LookedAt).HasColumnName("looked_at");
            e.Property(a => a.SaidAt).HasColumnName("said_at");
        });
        model.Entity<LumenMessageEntity>(e =>
        {
            e.ToTable("lumen_messages");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id");
            e.Property(m => m.ConversationId).HasColumnName("conversation_id");
            e.Property(m => m.Question).HasColumnName("question");
            e.Property(m => m.Text).HasColumnName("text");
            e.PrimitiveCollection(m => m.LookedAt).HasColumnName("looked_at");
            e.PrimitiveCollection(m => m.Kept).HasColumnName("kept");
            e.Property(m => m.CutShort).HasColumnName("cut_short");
            e.Property(m => m.Problem).HasColumnName("problem").HasMaxLength(300);
            e.Property(m => m.About).HasColumnName("about").HasMaxLength(200);
            e.Property(m => m.Seen).HasColumnName("seen");
            e.Property(m => m.At).HasColumnName("at");
            e.HasIndex(m => new { m.ConversationId, m.Id });
            e.HasOne<LumenConversationEntity>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<LumenDraftEntity>(e =>
        {
            e.ToTable("lumen_drafts", t => t.HasCheckConstraint("ck_lumen_drafts_state", "state BETWEEN 1 AND 6"));
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(d => d.MessageId).HasColumnName("message_id");
            e.Property(d => d.Place).HasColumnName("place");
            e.Property(d => d.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(d => d.Tool).HasColumnName("tool").HasMaxLength(100);
            e.Property(d => d.Arguments).HasColumnName("arguments");
            e.Property(d => d.Lookups).HasColumnName("lookups");
            e.Property(d => d.Instead).HasColumnName("instead");
            e.Property(d => d.Says).HasColumnName("says");
            e.Property(d => d.State).HasColumnName("state");
            e.Property(d => d.Problem).HasColumnName("problem").HasMaxLength(300);
            e.Property(d => d.RunsOutAt).HasColumnName("runs_out_at");
            e.HasOne<LumenMessageEntity>().WithMany().HasForeignKey(d => d.MessageId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<LumenUseEntity>(e =>
        {
            e.ToTable("lumen_use");
            e.HasKey(u => new { u.PersonId, u.Day });
            e.Property(u => u.PersonId).HasColumnName("person_id");
            e.Property(u => u.Day).HasColumnName("day");
            e.Property(u => u.Answers).HasColumnName("answers");
            e.Property(u => u.TokensSent).HasColumnName("tokens_sent");
            e.Property(u => u.TokensWritten).HasColumnName("tokens_written");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(u => u.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ModelUseEntity>(e =>
        {
            e.ToTable("model_use");
            e.HasKey(u => new { u.Use, u.Day });
            e.Property(u => u.Use).HasColumnName("use").HasMaxLength(80);
            e.Property(u => u.Day).HasColumnName("day");
            e.Property(u => u.Asked).HasColumnName("asked");
        });
        model.Entity<AssistantGrantEntity>(e =>
        {
            e.ToTable("assistant_grants");
            e.HasKey(g => new { g.PersonId, g.Assistant, g.Part });
            e.Property(g => g.PersonId).HasColumnName("person_id");
            e.Property(g => g.Assistant).HasColumnName("assistant").HasMaxLength(100);
            e.Property(g => g.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(g => g.MayChange).HasColumnName("may_change");
            e.Property(g => g.Until).HasColumnName("until");
            e.Property(g => g.GivenAt).HasColumnName("given_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(g => g.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AssistantAskEntity>(e =>
        {
            e.ToTable("assistant_asks", t => t.HasCheckConstraint("ck_assistant_asks_state", "state BETWEEN 1 AND 5"));
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(a => a.PersonId).HasColumnName("person_id");
            e.Property(a => a.Assistant).HasColumnName("assistant").HasMaxLength(100);
            e.Property(a => a.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(a => a.Change).HasColumnName("change");
            e.Property(a => a.Tool).HasColumnName("tool").HasMaxLength(100);
            e.Property(a => a.Arguments).HasColumnName("arguments");
            e.Property(a => a.Says).HasColumnName("says");
            e.Property(a => a.State).HasColumnName("state");
            e.Property(a => a.AskedAt).HasColumnName("asked_at");
            e.Property(a => a.RunsOutAt).HasColumnName("runs_out_at");
            e.HasIndex(a => new { a.PersonId, a.State });
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<AssistantActEntity>(e =>
        {
            e.ToTable("assistant_acts", t => t.HasCheckConstraint("ck_assistant_acts_outcome", "outcome BETWEEN 1 AND 4"));
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).HasColumnName("id");
            e.Property(a => a.PersonId).HasColumnName("person_id");
            e.Property(a => a.Assistant).HasColumnName("assistant").HasMaxLength(100);
            e.Property(a => a.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(a => a.Tool).HasColumnName("tool").HasMaxLength(100);
            e.Property(a => a.Looked).HasColumnName("looked");
            e.Property(a => a.Outcome).HasColumnName("outcome");
            e.Property(a => a.At).HasColumnName("at");
            e.HasIndex(a => new { a.PersonId, a.Id });
            e.HasIndex(a => a.At);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(a => a.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PartEntity>(e =>
        {
            e.ToTable("parts");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").HasMaxLength(40);
            e.Property(p => p.IsInstalled).HasColumnName("is_installed").HasDefaultValue(true);
            e.Property(p => p.IsOn).HasColumnName("is_on").HasDefaultValue(true);
            e.Property(p => p.AdultsOnly).HasColumnName("adults_only");
            e.Property(p => p.LetInOnly).HasColumnName("let_in_only").HasDefaultValue(false);
            e.PrimitiveCollection(p => p.Features).HasColumnName("features").HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(p => p.Instance).HasColumnName("instance");
            e.Property(p => p.SeenAt).HasColumnName("seen_at");
            e.Property(p => p.StartedAt).HasColumnName("started_at");
            e.Property(p => p.Files).HasColumnName("files").HasMaxLength(40).HasDefaultValue("");
        });
        model.Entity<RunningPartEntity>(e =>
        {
            e.ToTable("running_parts");
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).HasColumnName("id").HasMaxLength(40);
            e.Property(p => p.IsInstalled).HasColumnName("is_installed").HasDefaultValue(true);
            e.PrimitiveCollection(p => p.Features).HasColumnName("features").HasColumnType("text[]").HasDefaultValueSql("'{}'");
            e.Property(p => p.Instance).HasColumnName("instance");
            e.Property(p => p.SeenAt).HasColumnName("seen_at");
            e.Property(p => p.StartedAt).HasColumnName("started_at");
            e.Property(p => p.Files).HasColumnName("files").HasMaxLength(40).HasDefaultValue("");
        });
        model.Entity<ServerSettingValueEntity>(e =>
        {
            e.ToTable("server_setting_values");
            e.HasKey(v => new { v.Setting, v.Level });
            e.Property(v => v.Setting).HasColumnName("setting").HasMaxLength(100);
            e.Property(v => v.Level).HasColumnName("level");
            e.Property(v => v.Value).HasColumnName("value").HasMaxLength(Setting.Longest);
            e.Property(v => v.Least).HasColumnName("least");
            e.Property(v => v.Most).HasColumnName("most");
            e.PrimitiveCollection(v => v.Choices).HasColumnName("choices");
            e.Property(v => v.Locked).HasColumnName("locked");
            e.Property(v => v.FixedAt).HasColumnName("fixed_at").HasMaxLength(Setting.Longest);
            e.Property(v => v.Version).HasColumnName("version");
            e.Property(v => v.ChangedBy).HasColumnName("changed_by");
            e.Property(v => v.ChangedAt).HasColumnName("changed_at");
        });
        model.Entity<ServerSettingChangeEntity>(e =>
        {
            e.ToTable("server_setting_changes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id");
            e.Property(c => c.Setting).HasColumnName("setting").HasMaxLength(100);
            e.Property(c => c.Level).HasColumnName("level");
            e.Property(c => c.ValueBefore).HasColumnName("value_before").HasMaxLength(Setting.Longest);
            e.Property(c => c.Value).HasColumnName("value").HasMaxLength(Setting.Longest);
            e.Property(c => c.Least).HasColumnName("least");
            e.Property(c => c.Most).HasColumnName("most");
            e.PrimitiveCollection(c => c.Choices).HasColumnName("choices");
            e.Property(c => c.Locked).HasColumnName("locked");
            e.Property(c => c.ChangedBy).HasColumnName("changed_by");
            e.Property(c => c.At).HasColumnName("at");
            e.Property(c => c.CopyOf).HasColumnName("copy_of");
            e.HasIndex(c => new { c.Setting, c.At });
            e.HasIndex(c => c.CopyOf).IsUnique();
        });
        model.Entity<ServerSettingsVersionEntity>(e =>
        {
            e.ToTable("server_settings_version");
            e.HasKey(v => v.Id);
            e.Property(v => v.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(v => v.Version).HasColumnName("version");
            e.Property(v => v.Began).HasColumnName("began");
        });
        model.Entity<ServerMarkEntity>(e =>
        {
            e.ToTable("server_marks");
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id").HasMaxLength(80);
            e.Property(m => m.Value).HasColumnName("value").HasMaxLength(500);
        });
        model.Entity<SentChangeEntity>(e =>
        {
            e.ToTable("sent_changes");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(c => c.ReceivedAt).HasColumnName("received_at");
            e.Property(c => c.SentBy).HasColumnName("sent_by");
            e.Property(c => c.UnderWayAt).HasColumnName("under_way_at");
            e.HasIndex(c => c.ReceivedAt);
        });
        model.Entity<PushDeviceEntity>(e =>
        {
            e.ToTable("push_devices");
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).HasColumnName("id");
            e.Property(d => d.PersonId).HasColumnName("person_id");
            e.Property(d => d.IsAdult).HasColumnName("is_adult");
            e.Property(d => d.Endpoint).HasColumnName("endpoint").HasMaxLength(2000);
            e.Property(d => d.P256dh).HasColumnName("p256dh").HasMaxLength(200);
            e.Property(d => d.Auth).HasColumnName("auth").HasMaxLength(100);
            e.Property(d => d.Label).HasColumnName("label").HasMaxLength(60);
            e.Property(d => d.Enabled).HasColumnName("enabled");
            e.Property(d => d.CreatedAt).HasColumnName("created_at");
            e.Property(d => d.LastSentAt).HasColumnName("last_sent_at");
            e.Property(d => d.Failures).HasColumnName("failures");
            e.HasIndex(d => d.Endpoint).IsUnique();
            e.HasIndex(d => d.PersonId);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(d => d.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ClearedAttentionEntity>(e =>
        {
            e.ToTable("cleared_attention");
            e.HasKey(c => new { c.PersonId, c.Part, c.Item });
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(c => c.Item).HasColumnName("item").HasMaxLength(64);
            e.Property(c => c.At).HasColumnName("at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<SetupStepEntity>(e =>
        {
            e.ToTable("setup_steps", t => t.HasCheckConstraint("ck_setup_steps_state", "state IN (1, 2)"));
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasColumnName("id").HasMaxLength(80);
            e.Property(s => s.State).HasColumnName("state");
            e.Property(s => s.PersonId).HasColumnName("person_id");
            e.Property(s => s.At).HasColumnName("at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.PersonId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<SetupOwnStepEntity>(e =>
        {
            e.ToTable("setup_own_steps");
            e.HasKey(s => new { s.PersonId, s.Id });
            e.Property(s => s.PersonId).HasColumnName("person_id");
            e.Property(s => s.Id).HasColumnName("id").HasMaxLength(80);
            e.Property(s => s.At).HasColumnName("at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(s => s.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.HasTakenBack(owned: true);
        model.Entity<TakenBackEntity>().HasOne<HouseholdEntity>().WithMany().HasForeignKey(t => t.HouseholdId).OnDelete(DeleteBehavior.Cascade);
        model.Entity<NoticeEntity>(e =>
        {
            e.ToTable("notices");
            e.HasKey(n => n.Id);
            e.Property(n => n.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(n => n.PersonId).HasColumnName("person_id");
            e.Property(n => n.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(n => n.Kind).HasColumnName("kind").HasMaxLength(80);
            e.Property(n => n.Tag).HasColumnName("tag").HasMaxLength(Notice.LongestAbout);
            e.Property(n => n.Item).HasColumnName("item").HasMaxLength(64);
            e.Property(n => n.About).HasColumnName("about").HasMaxLength(Notice.LongestAbout);
            e.Property(n => n.Occasion).HasColumnName("occasion").HasMaxLength(Notice.LongestAbout);
            e.Property(n => n.Words).HasColumnName("words");
            e.Property(n => n.At).HasColumnName("at");
            e.Property(n => n.Until).HasColumnName("until");
            e.HasIndex(n => new { n.PersonId, n.Part, n.Tag }).IsUnique();
            e.HasIndex(n => new { n.Part, n.About });
            e.HasIndex(n => n.Until);
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<FileEntity>(e =>
        {
            e.ToTable("files");
            e.HasKey(f => f.Name);
            e.Property(f => f.Name).HasColumnName("name").HasMaxLength(FileNames.Longest);
            e.Property(f => f.Type).HasColumnName("type").HasMaxLength(200);
            e.Property(f => f.Size).HasColumnName("size");
            e.Property(f => f.Bytes).HasColumnName("bytes");
            e.Property(f => f.KeptAt).HasColumnName("kept_at");
        });
        model.Entity<FilesLookedAtEntity>(e =>
        {
            e.ToTable("files_looked_at");
            e.HasKey(f => f.Part);
            e.Property(f => f.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(f => f.Store).HasColumnName("store").HasMaxLength(20);
            e.Property(f => f.Wrong).HasColumnName("wrong").HasMaxLength(400);
            e.Property(f => f.Missing).HasColumnName("missing");
            e.Property(f => f.Others).HasColumnName("others");
        });
        model.Entity<FilesMarkEntity>(e =>
        {
            e.ToTable("files_mark", t => t.HasCheckConstraint("ck_files_mark_one", "id = 1"));
            e.HasKey(m => m.Id);
            e.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(m => m.Mark).HasColumnName("mark");
        });
        model.Entity<HeardBackEntity>(e =>
        {
            e.ToTable("heard_back");
            e.HasKey(h => h.Id);
            e.Property(h => h.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(h => h.Turn).HasColumnName("turn").UseIdentityAlwaysColumn();
            e.Property(h => h.PersonId).HasColumnName("person_id");
            e.Property(h => h.Part).HasColumnName("part").HasMaxLength(40);
            e.Property(h => h.What).HasColumnName("what");
            e.Property(h => h.Kind).HasColumnName("kind").HasMaxLength(80);
            e.Property(h => h.About).HasColumnName("about").HasMaxLength(Notice.LongestAbout);
            e.Property(h => h.Occasion).HasColumnName("occasion").HasMaxLength(Notice.LongestAbout);
            e.Property(h => h.At).HasColumnName("at");
            e.Property(h => h.Tries).HasColumnName("tries");
            e.Property(h => h.NextAt).HasColumnName("next_at");
            e.HasIndex(h => new { h.Part, h.Turn });
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(h => h.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<NotificationChoiceEntity>(e =>
        {
            e.ToTable("notification_choices", t => t.HasCheckConstraint("ck_notification_choices_lead", "lead_days BETWEEN 0 AND 7"));
            e.HasKey(c => new { c.PersonId, c.Kind });
            e.Property(c => c.PersonId).HasColumnName("person_id");
            e.Property(c => c.Kind).HasColumnName("kind").HasMaxLength(80);
            e.Property(c => c.Enabled).HasColumnName("enabled");
            e.Property(c => c.LeadDays).HasColumnName("lead_days");
            e.Property(c => c.LeadTime).HasColumnName("lead_time").HasColumnType("time");
            e.Property(c => c.UpdatedAt).HasColumnName("updated_at");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<NotificationSentEntity>(e =>
        {
            e.ToTable("notifications_sent");
            e.HasKey(n => new { n.PersonId, n.Kind, n.About, n.DueAt });
            e.Property(n => n.PersonId).HasColumnName("person_id");
            e.Property(n => n.Kind).HasColumnName("kind").HasMaxLength(80);
            e.Property(n => n.About).HasColumnName("about").HasMaxLength(120);
            e.Property(n => n.DueAt).HasColumnName("due_at");
            e.Property(n => n.SentAt).HasColumnName("sent_at");
            e.Property(n => n.Held).HasColumnName("held").HasDefaultValue(false);
            e.Property(n => n.PushSince).HasColumnName("push_since");
            e.Property(n => n.Item).HasColumnName("item").HasMaxLength(64);
            e.HasIndex(n => n.SentAt);
            e.HasIndex(n => n.PersonId).HasFilter("held").HasDatabaseName("ix_notifications_sent_held");
            e.HasOne<PersonEntity>().WithMany().HasForeignKey(n => n.PersonId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<VapidKeyEntity>(e =>
        {
            e.ToTable("vapid_keys", t => t.HasCheckConstraint("ck_vapid_keys_one", "id = 1"));
            e.HasKey(k => k.Id);
            e.Property(k => k.Id).HasColumnName("id").ValueGeneratedNever();
            e.Property(k => k.PublicKey).HasColumnName("public_key").HasMaxLength(200);
            e.Property(k => k.PrivateKey).HasColumnName("private_key").HasMaxLength(200);
            e.Property(k => k.CreatedAt).HasColumnName("created_at");
        });
    }
}

/// <summary>A proof between our own containers that has been used (<see cref="Foyer.Host.Infrastructure.UsedProofs"/>).</summary>
public sealed class UsedProofEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset Until { get; set; }
}

/// <summary>An answer of Lumen's being written, for the containers that aren't writing it. It's gone once it's written (<see cref="Foyer.Host.Lumen.Answers"/>).</summary>
public sealed class LumenAnsweringEntity
{
    public Guid ConversationId { get; set; }
    /// <summary>Which one of them writes it: made up for each answer.</summary>
    public Guid Holder { get; set; }
    /// <summary>The sign-in that asked.</summary>
    public string? Subject { get; set; }
    public string Text { get; set; } = "";
    public string[] LookedAt { get; set; } = [];
    /// <summary>When it was last said to be going on.</summary>
    public DateTimeOffset SaidAt { get; set; }
}

/// <summary>A change made offline that has arrived (SentChanges).</summary>
public sealed class SentChangeEntity
{
    public Guid Id { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    /// <summary>The sign-in that sent it. None on one from before this was kept.</summary>
    public string? SentBy { get; set; }
    /// <summary>When whoever is doing it last said so. None once it's done.</summary>
    public DateTimeOffset? UnderWayAt { get; set; }
}

public sealed class PersonEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    /// <summary>The name as compared: names are unique ignoring case.</summary>
    public required string NameKey { get; set; }
    /// <summary>1 adult, 2 child. Describes them; what they may do comes from their sign-in.</summary>
    public short Role { get; set; }
    public short Colour { get; set; }
    /// <summary>The sign-in's OIDC subject.</summary>
    public string? Subject { get; set; }
    /// <summary>Whether their latest sign-in was an adult's, for showing what they may do and for what they're told. Null until they sign in, and again once they do with no role here.</summary>
    public bool? SignedInAsAdult { get; set; }
    /// <summary>The zone they chose, or null to go by where their device is.</summary>
    public string? TimeZone { get; set; }
    /// <summary>Where their browser last was.</summary>
    public string? DeviceZone { get; set; }
    /// <summary>The year alone: nobody is asked for a birthday.</summary>
    public short? BirthYear { get; set; }
    /// <summary>Someone who won't be signing in, such as a baby: no sign-in is ever linked to them.</summary>
    public bool NeverSignsIn { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Who is changing who's who in a home just now. One row for each home, kept (<see cref="Foyer.Host.Home.ChangingPeople"/>).</summary>
public sealed class ChangingPeopleEntity
{
    public Guid HouseholdId { get; set; }
    /// <summary>Who has the turn: a number made for it, and nobody's who can be found. Null when nobody has.</summary>
    public Guid? Holder { get; set; }
    /// <summary>Until when, made longer while the work goes on. After that another may have it: whoever had it has stopped.</summary>
    public DateTimeOffset? Until { get; set; }
}

/// <summary>That someone was made the same person as another. Whoever is asked later whether a sign-in is that person's is told (ADR-0014).</summary>
public sealed class MergeEntity
{
    public Guid Id { get; set; }
    /// <summary>The one kept, or whoever they've been merged into since.</summary>
    public Guid PersonId { get; set; }
    /// <summary>The one who went, who isn't in <c>home.people</c> any more.</summary>
    public Guid OtherId { get; set; }
    public string OtherName { get; set; } = "";
    /// <summary>Whoever did it, by the name they had then.</summary>
    public string ByName { get; set; } = "";
    /// <summary>And by their sign-in, which stays theirs whoever they become.</summary>
    public string BySubject { get; set; } = "";
    public string? ByIssuer { get; set; }
    public string? ByObjectId { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>Someone asked for themselves and another entry to be made one person. Nothing changes until another adult agrees.</summary>
public sealed class MergeRequestEntity
{
    public Guid Id { get; set; }
    /// <summary>The one kept.</summary>
    public Guid KeepId { get; set; }
    /// <summary>The one that goes.</summary>
    public Guid OtherId { get; set; }
    /// <summary>One of the two.</summary>
    public Guid AskedBy { get; set; }
    public DateTimeOffset AskedAt { get; set; }
}

/// <summary>A home. There's one (ADR-0014).</summary>
public sealed class HouseholdEntity
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>When somebody last used it, to the hour. One that nobody uses has its work looked at less often (<c>Due.DueLoop</c>).</summary>
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>Someone's place in a household. Written beside <see cref="PersonEntity"/>; what they may do still comes from their sign-in.</summary>
public sealed class MembershipEntity
{
    public const short Adult = 1, Child = 2, Guest = 3;
    public Guid HouseholdId { get; set; }
    public Guid PersonId { get; set; }
    public short Kind { get; set; }
    /// <summary>The last day of it. Null while it lasts.</summary>
    public DateOnly? EndsOn { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>The sign-in someone is known by. <see cref="PersonEntity.Subject"/> always says the same subject.</summary>
public sealed class SignInEntity
{
    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    /// <summary>The provider that vouches for it. Null for one from before this was kept, until it's next used.</summary>
    public string? Issuer { get; set; }
    public required string Subject { get; set; }
    /// <summary>Entra's "oid", which stays the same when Foyer is registered afresh and the subject doesn't. Null when the provider gives none.</summary>
    public string? ObjectId { get; set; }
    /// <summary>They said who they were themselves, and no adult has confirmed it: until then nobody can give them more than anyone new has.</summary>
    public bool Unconfirmed { get; set; }
    public DateTimeOffset LinkedAt { get; set; }
    /// <summary>
    /// The adult who linked it, by name so it outlives them; null when it linked itself. While <see cref="Unconfirmed"/>, the name the sign-in gives itself, for
    /// the adults to judge by.
    /// </summary>
    public string? LinkedBy { get; set; }
    /// <summary>What they type to sign in, for the adults to judge by. Kept only while <see cref="Unconfirmed"/>.</summary>
    public string? Username { get; set; }
}

/// <summary>What an adult has said of one person. Without a row, the part's own starting point holds.</summary>
public sealed class PersonAccessEntity
{
    public Guid PersonId { get; set; }
    /// <summary>A part's id, or a permission's.</summary>
    public required string What { get; set; }
    public bool Allowed { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>Someone let into, or put out of, a part that opens only to those let in. By name, so it outlives them.</summary>
public sealed class AccessChangeEntity
{
    public long Id { get; set; }
    public required string Part { get; set; }
    public required string Who { get; set; }
    public required string ByWhom { get; set; }
    public bool Allowed { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>A part: an adult's choices about it, and the last word from the container running it.</summary>
public sealed class PartEntity
{
    public required string Id { get; set; }
    /// <summary>Whether Foyer's own container is set up with it. A part taken out of the settings leaves its data and this row.</summary>
    public bool IsInstalled { get; set; } = true;
    public bool IsOn { get; set; } = true;
    public bool AdultsOnly { get; set; }
    /// <summary>Only those let in may open it, adults too.</summary>
    public bool LetInOnly { get; set; }
    public string[] Features { get; set; } = [];
    /// <summary>The container that last said it's running, and when. Cleared when it stops.</summary>
    public Guid? Instance { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
    /// <summary>When that container started, by the database's clock.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>A hash of its stylesheets and scripts.</summary>
    public string Files { get; set; } = "";
}
