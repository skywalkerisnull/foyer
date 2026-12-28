namespace Foyer.Host.Data;

/// <summary>One setting: what's been chosen, if anything has, and what holds when nothing is.</summary>
public sealed class SettingEntity
{
    public required string Id { get; set; }
    public string? Value { get; set; }
    /// <summary>As the container that has the part last said, from its own configuration.</summary>
    public string? Usual { get; set; }
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
}

/// <summary>What was chosen of a feature for one of what its part looks after. The household's own answer is a <see cref="SettingEntity"/>.</summary>
public sealed class FeatureChoiceEntity
{
    public required string Feature { get; set; }
    public required string Subject { get; set; }
    public bool On { get; set; }
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>What one level says of a setting (ADR-0019), for the home, a subject or a person. A row that no longer says anything stays: the other containers are told so by it.</summary>
public sealed class SettingValueEntity
{
    public long Id { get; set; }
    public required string Setting { get; set; }
    /// <summary>As <c>Home.From</c> numbers them.</summary>
    public short Level { get; set; }
    public Guid? PersonId { get; set; }
    /// <summary>Empty when it isn't for one of what a part looks after.</summary>
    public string Subject { get; set; } = "";
    public string? Value { get; set; }
    public int? Least { get; set; }
    public int? Most { get; set; }
    public string[]? Choices { get; set; }
    public bool Locked { get; set; }
    /// <summary>What whoever runs Foyer fixed one at that's the home's to choose, in place of a value and a lock: a version from before there was this would read only the lock.</summary>
    public string? FixedAt { get; set; }
    /// <summary>For a notification someone chose only a time for: whether the old table, which has to say, was given on or off. That isn't a choice, unless it's since been changed there. Goes with the old tables.</summary>
    public bool? SaidOn { get; set; }
    /// <summary>Which change it was last in (<see cref="SettingsVersionEntity"/>).</summary>
    public long Version { get; set; }
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
}

/// <summary>One change to a setting. Only ever added to; a person's own go with them.</summary>
public sealed class SettingChangeEntity
{
    public long Id { get; set; }
    public required string Setting { get; set; }
    public short Level { get; set; }
    public Guid? PersonId { get; set; }
    public string Subject { get; set; } = "";
    public string? ValueBefore { get; set; }
    /// <summary>This and what follows are what was said from then on.</summary>
    public string? Value { get; set; }
    public int? Least { get; set; }
    public int? Most { get; set; }
    public string[]? Choices { get; set; }
    public bool Locked { get; set; }
    public Guid? ChangedBy { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>A change that's being tried (<see cref="Setting.Risky"/>). When its time is over it goes back to what it was, unless it was kept; then its row is gone. Only the platform's, which has a value and nothing else.</summary>
public sealed class SettingTrialEntity
{
    public required string Setting { get; set; }
    /// <summary>What keeping it names, so that it's this change that is kept and not one made since.</summary>
    public Guid Id { get; set; }
    /// <summary>What was said before the first of the changes being tried.</summary>
    public string? ValueBefore { get; set; }
    /// <summary>By the database's clock, as is <see cref="Until"/>: containers' own may differ.</summary>
    public DateTimeOffset Since { get; set; }
    public DateTimeOffset Until { get; set; }
}

/// <summary>Moves with every change, so one number says whether there's anything new. One row.</summary>
public sealed class SettingsVersionEntity
{
    public short Id { get; set; } = 1;
    public long Version { get; set; }
    /// <summary>Made with the row. Versions are only counted against others of the same: tables emptied or made again count from 1, which a container may already have seen.</summary>
    public Guid Began { get; set; }
}
