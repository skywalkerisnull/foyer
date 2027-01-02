namespace Mise.Server.Data;

/// <summary>Someone named as cooking a planned meal: start-by and thaw reminders go to them.</summary>
public sealed class MealEntryCookEntity
{
    public Guid EntryId { get; set; }
    public Guid PersonId { get; set; }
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
