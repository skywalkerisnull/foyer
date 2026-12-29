namespace Feeding.Data;

/// <summary>The child a new record is about was deleted meanwhile. It isn't kept: it would be on no page.</summary>
public sealed class ChildGoneException() : Exception("The child has been deleted.");
