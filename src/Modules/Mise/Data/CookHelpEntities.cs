namespace Mise.Server.Data;

/// <summary>
/// Something somebody asked Lumen while cooking, and what came back (ADR-0012). It's theirs alone. Words are kept encrypted (<see cref="Cooking.Help.CookHelpSecrets"/>), and what's here beside them says nothing of what they are.
/// </summary>
public sealed class CookHelpMessageEntity
{
    public const short Asking = 1, Answered = 2, Failed = 3;

    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid PersonId { get; set; }
    public short StepNumber { get; set; }
    public required byte[] Question { get; set; }
    public byte[]? Answer { get; set; }
    /// <summary>1 asking, 2 answered, 3 failed. A person has one being asked at most.</summary>
    public short State { get; set; }
    /// <summary>Why there's no answer, in Foyer's own words.</summary>
    public string Problem { get; set; } = "";
    public bool HadPhoto { get; set; }
    /// <summary>Who received it; empty when nothing was sent.</summary>
    public string SentTo { get; set; } = "";
    public DateTimeOffset AskedAt { get; set; }
    public List<CookHelpDraftEntity> Drafts { get; set; } = [];
}

/// <summary>A photo as it was made again here, encrypted. One not sent yet has no message, and a person has one of those in a cook at most.</summary>
public sealed class CookHelpPhotoEntity
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid PersonId { get; set; }
    public Guid? MessageId { get; set; }
    public required byte[] Content { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int SizeBytes { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>Something Lumen suggested. It's done once at most, by whoever asked pressing it.</summary>
public sealed class CookHelpDraftEntity
{
    public const short Timer = 1, RecipeNote = 2;
    public const short Waiting = 1, Done = 2, Failed = 3, PutAside = 4, Running = 5;

    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public short Position { get; set; }
    /// <summary>CookDraftKind.</summary>
    public short Kind { get; set; }
    /// <summary>The label or the note, encrypted.</summary>
    public required byte[] Text { get; set; }
    public int Minutes { get; set; }
    /// <summary>CookDraftState.</summary>
    public short State { get; set; } = Waiting;
    public string Problem { get; set; } = "";
    /// <summary>When it was last pressed.</summary>
    public DateTimeOffset? PressedAt { get; set; }
}

/// <summary>How many a person has asked in a day.</summary>
public sealed class CookHelpUseEntity
{
    public Guid PersonId { get; set; }
    public DateOnly Day { get; set; }
    public int Asked { get; set; }
}
