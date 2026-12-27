namespace Mise.Server.Data;

/// <summary>Someone named as cooking a planned meal: start-by and thaw reminders go to them.</summary>
public sealed class MealEntryCookEntity
{
    public Guid EntryId { get; set; }
    public Guid PersonId { get; set; }
}
