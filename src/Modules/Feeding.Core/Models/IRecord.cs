namespace Feeding.Models;

/// <summary>What everything people record has in common.</summary>
public interface IRecord
{
    int Id { get; }
    DateTime CreatedAt { get; }
    DateTime? UpdatedAt { get; set; }
    bool IsDeleted { get; }
}

/// <summary>A record that's made only once, however often it's sent.</summary>
public interface IMadeOnce : IRecord
{
    /// <summary>Made by whoever records it, before sending. Null for anything today's app recorded.</summary>
    Guid? ClientId { get; }
}
