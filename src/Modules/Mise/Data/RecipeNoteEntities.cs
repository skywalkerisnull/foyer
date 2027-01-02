namespace Mise.Server.Data;

/// <summary>Something somebody wrote about a recipe for the next time it's cooked. Family words: never in a log or a trace.</summary>
public sealed class RecipeNoteEntity
{
    public Guid Id { get; set; }
    public Guid RecipeId { get; set; }
    public required string Text { get; set; }
    public Guid? PersonId { get; set; }
    public Guid? SessionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    /// <summary>The changes that were made from it, and cleared it; null while it's there to see.</summary>
    public Guid? ChangesId { get; set; }
}

/// <summary>Changes to a recipe, suggested or made together.</summary>
public sealed class RecipeChangesEntity
{
    public const short FromCook = 1, FromLumen = 2;
    /// <summary>A dropped one of a cook's is kept, so it isn't suggested again.</summary>
    public const short Waiting = 1, Made = 2, PutBack = 3, Dropped = 4;

    public Guid Id { get; set; }
    public Guid RecipeId { get; set; }
    public short Source { get; set; }
    public short State { get; set; } = Waiting;
    public string SentTo { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? MadeAt { get; set; }
    public Guid? MadeBy { get; set; }
    public List<RecipeChangeEntity> Changes { get; set; } = [];
}

/// <summary>One of them: what's there, and what it would be.</summary>
public sealed class RecipeChangeEntity
{
    public Guid ChangesId { get; set; }
    public short Number { get; set; }
    /// <summary>RecipeChangeKind.</summary>
    public short Kind { get; set; }
    /// <summary>The line or the step it's to, from 1; 0 for a new line and for picks.</summary>
    public short Line { get; set; }
    public string PickGroup { get; set; } = "";
    public string Before { get; set; } = "";
    public string After { get; set; } = "";
    public int BeforeMinutes { get; set; }
    public int AfterMinutes { get; set; }
    public Guid? NoteId { get; set; }
    /// <summary>The note's words, as they were then. Emptied when it's cleared.</summary>
    public string FromNote { get; set; } = "";
    public bool Made { get; set; }
}
