using Foyer.Host.Home;
using Microsoft.EntityFrameworkCore;

namespace Foyer.Host.Data;

// What's the installation's own, in tables beside the home's (ADR-0028, step 5). For one release everything is written to the old tables, which the version before reads, and triggers there copy what's the
// installation's to these, whichever version writes it. They're what's read.

/// <summary>A part that's set up here, and whether it's running. Who it's on for is each home's: <see cref="PartEntity"/>.</summary>
public sealed class RunningPartEntity
{
    public required string Id { get; set; }
    /// <summary>Whether Foyer's own container is set up with it. A part taken out of the settings leaves its data and this row.</summary>
    public bool IsInstalled { get; set; } = true;
    public string[] Features { get; set; } = [];
    /// <summary>The container that last said it's running, and when. Cleared when it stops.</summary>
    public Guid? Instance { get; set; }
    public DateTimeOffset? SeenAt { get; set; }
    /// <summary>When that container started, by the database's clock.</summary>
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>A hash of its stylesheets and scripts.</summary>
    public string Files { get; set; } = "";
}

/// <summary>What the server's files or whoever runs Foyer says of a setting, for every home here. A home's own is a <see cref="SettingValueEntity"/>.</summary>
public sealed class ServerSettingValueEntity
{
    public required string Setting { get; set; }
    /// <summary><c>From.Files</c> or <c>From.Platform</c>.</summary>
    public short Level { get; set; }
    public string? Value { get; set; }
    public int? Least { get; set; }
    public int? Most { get; set; }
    public string[]? Choices { get; set; }
    public bool Locked { get; set; }
    /// <summary>As in <see cref="SettingValueEntity.FixedAt"/>.</summary>
    public string? FixedAt { get; set; }
    /// <summary>Which change it was last in (<see cref="ServerSettingsVersionEntity"/>).</summary>
    public long Version { get; set; }
    /// <summary>One of the people of a home. No foreign key, as no table of the installation's points at a home's: once they're gone it's nobody's.</summary>
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
}

/// <summary>One change to what holds for every home. Only ever added to.</summary>
public sealed class ServerSettingChangeEntity
{
    public long Id { get; set; }
    public required string Setting { get; set; }
    public short Level { get; set; }
    public string? ValueBefore { get; set; }
    /// <summary>This and what follows are what was said from then on.</summary>
    public string? Value { get; set; }
    public int? Least { get; set; }
    public int? Most { get; set; }
    public string[]? Choices { get; set; }
    public bool Locked { get; set; }
    /// <summary>As in <see cref="ServerSettingValueEntity.ChangedBy"/>.</summary>
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset At { get; set; }
    /// <summary>The row of <c>home.setting_changes</c> it's a copy of. Goes with the copying.</summary>
    public long? CopyOf { get; set; }
}

/// <summary>Moves with every change to <see cref="ServerSettingValueEntity"/>, as <see cref="SettingsVersionEntity"/> does with a home's. One row.</summary>
public sealed class ServerSettingsVersionEntity
{
    public short Id { get; set; } = 1;
    public long Version { get; set; }
    public Guid Began { get; set; }
}

/// <summary>What Foyer notes for itself between one start and the next, such as which gateway the homes' yeses were for.</summary>
public sealed class ServerMarkEntity
{
    public required string Id { get; set; }
    public string? Value { get; set; }
}

internal static class SettingLevels
{
    /// <summary>What every level says, a home's from its table and the installation's from its own. To read: a home's are changed in <see cref="SettingValueEntity"/>'s.</summary>
    public static IQueryable<SettingValueEntity> SettingValues(this HomeDbContext db) =>
        db.Set<SettingValueEntity>().Where(v => v.Level >= (short)From.Household).Select(v => new SettingValueEntity
        {
            Setting = v.Setting, Level = v.Level, PersonId = v.PersonId, Subject = v.Subject, Value = v.Value, Least = v.Least, Most = v.Most, Choices = v.Choices, Locked = v.Locked, FixedAt = v.FixedAt, SaidOn = v.SaidOn,
            Version = v.Version, ChangedBy = v.ChangedBy, ChangedAt = v.ChangedAt,
        })
        .Concat(db.Set<ServerSettingValueEntity>().Select(v => new SettingValueEntity
        {
            Setting = v.Setting, Level = v.Level, PersonId = null, Subject = "", Value = v.Value, Least = v.Least, Most = v.Most, Choices = v.Choices, Locked = v.Locked, FixedAt = v.FixedAt, SaidOn = null,
            Version = v.Version, ChangedBy = v.ChangedBy, ChangedAt = v.ChangedAt,
        }));
}
