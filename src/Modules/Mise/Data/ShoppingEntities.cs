namespace Mise.Server.Data;

// What's kept of shopping (ADR-0018). A row counts while the start that made it stands, and not while one that cleared it does: a start is undone by its own row alone.

/// <summary>What was got of an ingredient for a meal; or, with <see cref="Needed"/>, that what an old record says was got wasn't.</summary>
public sealed class ShoppingGotEntity
{
    public long Id { get; set; }
    /// <summary>The same for all that was ticked at once: bought together, so its packs were for all of it.</summary>
    public Guid Press { get; set; }
    public Guid EntryId { get; set; }
    public MealEntryEntity? Entry { get; set; }
    /// <summary>The ingredient's key.</summary>
    public required string Ingredient { get; set; }
    /// <summary>Used by an early part of the meal, which can be on another list than the rest.</summary>
    public bool Early { get; set; }
    /// <summary>"?" for one with no amount.</summary>
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
    public bool Needed { get; set; }
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? ByPersonId { get; set; }
    /// <summary>The start that made it, and the last that cleared it.</summary>
    public int? FromStart { get; set; }
    public int? ClearedBy { get; set; }
}

/// <summary>What somebody said of an ingredient at home, for the days of the list they said it on. The last for a day counts.</summary>
public sealed class ShoppingHomeEntity
{
    public long Id { get; set; }
    public required string Ingredient { get; set; }
    public DateOnly FromDate { get; set; }
    public DateOnly UntilDate { get; set; }
    /// <summary>A <c>HomeAnswer</c>: 0 ask again, 1 have it, 2 need to buy.</summary>
    public short Answer { get; set; }
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? ByPersonId { get; set; }
    public int? FromStart { get; set; }
    public int? ClearedBy { get; set; }
}

/// <summary>When these records began: one row, written as their tables were made. The ticks there were then held for every meal planned by then.</summary>
public sealed class ShoppingBeganEntity
{
    public int Id { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>One time a list was started again or finished.</summary>
public sealed class ShoppingStartEntity
{
    /// <summary>Not done yet: a week's mark taken off again.</summary>
    public const short Untick = 1, Fresh = 2, Done = 3, NotDone = 4;

    public int Number { get; set; }
    public short Kind { get; set; }
    /// <summary>The week a mark is for; null for a list for some days, and for the other kinds.</summary>
    public DateOnly? WeekStart { get; set; }
    /// <summary>For a mark, the <c>ShoppedVia</c>.</summary>
    public short? Via { get; set; }
    /// <summary>How many things it changed.</summary>
    public int Count { get; set; }
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? ByPersonId { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
    public string UndoneBy { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? UndoneByPersonId { get; set; }
}

/// <summary>Packs of a product sent to the Coles trolley, one row for each time.</summary>
public sealed class ShoppingSendEntity
{
    /// <summary>Coles' trolley: the only place there is to send to so far.</summary>
    public const short Trolley = 1;

    public long Id { get; set; }
    /// <summary>The same for all that was sent at once.</summary>
    public Guid Press { get; set; }
    /// <summary>Where it went. What's in one place says nothing about what's in another, so each is read by itself.</summary>
    public short SentTo { get; set; }
    /// <summary>The ones before it, for any of the same meals, never arrived.</summary>
    public bool Again { get; set; }
    public string Stockcode { get; set; } = "";
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public DateTimeOffset At { get; set; }
    public string By { get; set; } = "";
    /// <summary>The same, as Foyer's id for them. Null for a sign-in that's nobody's.</summary>
    public Guid? ByPersonId { get; set; }
    public List<ShoppingSendShareEntity> Shares { get; set; } = [];
}

/// <summary>What a send was for: how much each meal needed then. The meal may be gone since.</summary>
public sealed class ShoppingSendShareEntity
{
    public long SendId { get; set; }
    public Guid EntryId { get; set; }
    public string Ingredient { get; set; } = "";
    public bool Early { get; set; }
    public string Unit { get; set; } = "";
    public decimal Quantity { get; set; }
}
