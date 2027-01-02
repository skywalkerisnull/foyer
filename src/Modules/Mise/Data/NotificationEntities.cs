namespace Mise.Server.Data;

/// <summary>Someone named as cooking a planned meal: start-by and thaw reminders go to them.</summary>
public sealed class MealEntryCookEntity
{
    public Guid EntryId { get; set; }
    public Guid PersonId { get; set; }
}

/// <summary>One reminder, and when each way of working them out first found it due. Only while both run (<c>Notifications.ReminderTrial</c>).</summary>
public sealed class ReminderTrialEntity
{
    public const short Same = 1, NewLate = 2, OnlyOld = 3, OnlyNew = 4;
    public required string Subject { get; set; }
    public required string Kind { get; set; }
    /// <summary>What it's about, by id: never words.</summary>
    public required string About { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset SeenAt { get; set; }
    public DateTimeOffset? OldAt { get; set; }
    public DateTimeOffset? NewAt { get; set; }
    /// <summary>Null until they've been compared.</summary>
    public short? Outcome { get; set; }
}

/// <summary>Something someone did to the plan that the others are still to be told of: saved with the change itself, and gone once it's told, too late, or the meal is.</summary>
public sealed class PlanNewsEntity
{
    public Guid Id { get; set; }
    public Notifications.PlanActivityKind What { get; set; }
    public Guid EntryId { get; set; }
    /// <summary>Whoever did it, by their sign-in: they aren't told.</summary>
    public required string ActorSubject { get; set; }
    public required string ActorName { get; set; }
    public DateTimeOffset At { get; set; }
}
