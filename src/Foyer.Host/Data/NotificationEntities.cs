namespace Foyer.Host.Data;

/// <summary>A browser that can be sent notifications: one of a person's devices.</summary>
public sealed class PushDeviceEntity
{
    public Guid Id { get; set; }
    public Guid PersonId { get; set; }
    /// <summary>Whether their last sign-in was an adult's: a part for adults only sends nothing to a child's phone.</summary>
    public bool IsAdult { get; set; }
    /// <summary>Where its push service takes messages for it.</summary>
    public required string Endpoint { get; set; }
    /// <summary>The browser's public key, base64url.</summary>
    public required string P256dh { get; set; }
    /// <summary>The browser's auth secret, base64url.</summary>
    public required string Auth { get; set; }
    public string Label { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSentAt { get; set; }
    /// <summary>Failures in a row, cleared by one that works.</summary>
    public int Failures { get; set; }
}

/// <summary>What a person said about one kind of notification. A kind with no row follows its default.</summary>
public sealed class NotificationChoiceEntity
{
    public Guid PersonId { get; set; }
    /// <summary>"mise.start_by".</summary>
    public required string Kind { get; set; }
    public bool Enabled { get; set; }
    /// <summary>For one that comes ahead of time; null for its default.</summary>
    public short? LeadDays { get; set; }
    public TimeOnly? LeadTime { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One sent, or about to be: whoever gets the row in sends it, so it goes once.</summary>
public sealed class NotificationSentEntity
{
    public Guid PersonId { get; set; }
    public required string Kind { get; set; }
    public required string About { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset SentAt { get; set; }
    /// <summary>Kept from their phone by quiet hours, and they haven't been told so yet.</summary>
    public bool Held { get; set; }
    /// <summary>Since when a container has been sending it to their phone; null once it's there, or there's nothing to send. One that stopped leaves it, and after a while it's sent by the next (<c>Notifier</c>).
    /// Empty is "sent", so what an earlier version writes is never sent again.</summary>
    public DateTimeOffset? PushSince { get; set; }
    /// <summary>Which it is on their list, as <c>NoticeEntity.Item</c>; null when it isn't listed.</summary>
    public string? Item { get; set; }
}

/// <summary>The key pair Foyer signs with, made on first use when none is configured. One row.</summary>
public sealed class VapidKeyEntity
{
    public short Id { get; set; } = 1;
    public required string PublicKey { get; set; }
    public required string PrivateKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
