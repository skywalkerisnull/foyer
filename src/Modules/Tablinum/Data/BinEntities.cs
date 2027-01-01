using Microsoft.EntityFrameworkCore;
using Tablinum.Bins;

namespace Tablinum.Data;

public sealed class BinEntity : IMayBeLeft
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Holds { get; set; } = "";
    /// <summary>"#d5224f", in small letters. So is <see cref="Body"/>, which is empty for the usual.</summary>
    public string Lid { get; set; } = "";
    public string Body { get; set; } = "";
    public int Count { get; set; } = 1;
    public List<string> Yes { get; set; } = [];
    public List<string> No { get; set; } = [];
    public bool GardenWaste { get; set; }
    public bool OnlyIfFull { get; set; }
    public int? EveryWeeks { get; set; }
    /// <summary>Any day of a week it's collected in. Needed for more than every week.</summary>
    public DateOnly? Known { get; set; }
    /// <summary>As .NET numbers them, from Sunday at 0. Null for the home's usual day.</summary>
    public short? OnDay { get; set; }
    public List<short> Weekdays { get; set; } = [];
    public List<DateOnly> Dates { get; set; } = [];
    public DateOnly? PausedFrom { get; set; }
    /// <summary>Null until somebody ends it.</summary>
    public DateOnly? PausedUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public int Revision { get; set; }
    public Guid? LeftWith { get; set; }
    /// <summary>The home's usual day when it was left, as the next home's may be another.</summary>
    public short? LeftDay { get; set; }

    public BinTimes Times
    {
        get => EveryWeeks is { } n ? new BinTimes.Every(n, Known, (DayOfWeek?)OnDay) : Dates.Count > 0 ? new BinTimes.On(Dates) : new BinTimes.Weekly([.. Weekdays.Select(d => (DayOfWeek)d)]);
        set
        {
            var every = value as BinTimes.Every;
            (EveryWeeks, Known, OnDay) = (every?.Weeks, every?.Known, (short?)every?.Day);
            Weekdays = value is BinTimes.Weekly w ? [.. w.Days.Select(d => (short)d)] : [];
            Dates = value is BinTimes.On on ? [.. on.Days] : [];
        }
    }
}

/// <summary>One collection that somebody moved.</summary>
public sealed class BinChangeEntity
{
    public Guid BinId { get; set; }
    /// <summary>The day its schedule has.</summary>
    public DateOnly Planned { get; set; }
    /// <summary>Null when it isn't collected.</summary>
    public DateOnly? Day { get; set; }
}

public sealed class BinHolidayEntity
{
    public DateOnly Day { get; set; }
}

/// <summary>The bins of a day were put out.</summary>
public sealed class BinsOutEntity
{
    public DateOnly Day { get; set; }
    /// <summary>In <c>home.people</c>, as <see cref="InBy"/>.</summary>
    public Guid? OutBy { get; set; }
    public DateTimeOffset? InAt { get; set; }
    public Guid? InBy { get; set; }
}

public sealed class BinTurnEntity
{
    public int Place { get; set; }
    /// <summary>In <c>home.people</c>, and gone when they are.</summary>
    public Guid PersonId { get; set; }
    /// <summary>The Monday of the week that's the first one's.</summary>
    public DateOnly Since { get; set; }
}

public sealed partial class TablinumDbContext
{
    public DbSet<BinEntity> Bins => Set<BinEntity>();
    public DbSet<BinChangeEntity> BinChanges => Set<BinChangeEntity>();
    public DbSet<BinHolidayEntity> BinHolidays => Set<BinHolidayEntity>();
    public DbSet<BinsOutEntity> BinsOut => Set<BinsOutEntity>();
    public DbSet<BinTurnEntity> BinTurns => Set<BinTurnEntity>();

    private static void AddBins(ModelBuilder model)
    {
        model.Entity<BinEntity>(e =>
        {
            e.ToTable("bins", t =>
            {
                t.HasCheckConstraint("ck_bins_count", "count BETWEEN 1 AND 9");
                t.HasCheckConstraint("ck_bins_weeks", "every_weeks BETWEEN 1 AND 12 AND (every_weeks = 1 OR known IS NOT NULL)");
            });
            e.Ignore(b => b.Times);
            e.Property(b => b.Name).HasMaxLength(40);
            e.Property(b => b.Holds).HasMaxLength(60);
            e.Property(b => b.Lid).HasMaxLength(7);
            e.Property(b => b.Body).HasMaxLength(7);
        });
        model.Entity<BinChangeEntity>(e =>
        {
            e.ToTable("bin_changes");
            e.HasKey(c => new { c.BinId, c.Planned });
            e.HasOne<BinEntity>().WithMany().HasForeignKey(c => c.BinId);
        });
        model.Entity<BinHolidayEntity>(e =>
        {
            e.ToTable("bin_holidays");
            e.HasKey(h => h.Day);
        });
        model.Entity<BinsOutEntity>(e =>
        {
            e.ToTable("bins_out");
            e.HasKey(o => o.Day);
            e.HasIndex(o => o.OutBy);
            e.HasIndex(o => o.InBy);
        });
        model.Entity<BinTurnEntity>(e =>
        {
            e.ToTable("bin_turns");
            e.HasKey(t => t.Place);
            e.Property(t => t.Place).ValueGeneratedNever();
            e.HasIndex(t => t.PersonId).IsUnique();
        });
    }
}
