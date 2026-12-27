namespace Feeding.Services.Lumen.Proposals;

/// <summary>
/// Marker + envelope a staging tool returns so <c>ChatService</c> can recognise a
/// proposal (vs a normal read-tool result) and surface it to the caregiver as an
/// approval card instead of feeding it back to the model. ADR-0008 propose-confirm.
/// </summary>
public static class LumenProposalMarker
{
    /// <summary>Property name present in a staging tool's JSON result.</summary>
    public const string Property = "__lumen_proposal__";
    public const string Event = "event";
    public const string Events = "events";   // bulk: many events at once
    public const string Catalog = "catalog";
    public const string Plan = "plan";
}

// ── Event proposal ──────────────────────────────────────────────────────────

/// <summary>A staged <c>BabyEvent</c> the caregiver reviews before it is saved.</summary>
public sealed record EventProposal(
    string Category,
    string Title,
    string? Notes,
    DateTime OccurredAtUtc,
    IReadOnlyList<string> SameDayHints);

// ── Bulk-event proposal (a list pasted into chat, each row confirmed) ──────────

/// <summary>Many staged events the caregiver reviews row-by-row before saving.</summary>
public sealed record BulkEventProposal(IReadOnlyList<ProposedEvent> Events);

/// <summary>One row in a bulk-event proposal. <see cref="DuplicateOf"/> is a short
/// description of an existing (or earlier-in-the-batch) event that looks like the
/// same thing — non-null means "possible duplicate", which the card flags and
/// leaves unchecked by default so nothing is double-logged by accident.</summary>
public sealed record ProposedEvent(
    string Category,
    string Title,
    string? Notes,
    DateTime OccurredAtUtc,
    bool Include = true,
    string? DuplicateOf = null);

// ── Catalog proposal (P1: a meal composed of reuse-or-new ingredients) ────────

public sealed record CatalogProposal(
    string? MealName,
    string? MealNotes,
    IReadOnlyList<ProposedIngredient> Ingredients);

public sealed record ProposedIngredient(
    string Name,
    bool IsNew,
    int? ExistingId,
    IReadOnlyList<ProposedTag> Classifications,
    bool Include = true,
    // A reaction to it, or to what it's named after, is on record.
    bool Reacted = false);

/// <summary>A proposed allergen/nutrient classification — only ever an EXISTING group.</summary>
public sealed record ProposedTag(
    string Name,
    int ExistingId,
    bool Include = true);

// ── Meal-plan proposal (a set of 14-day plan entries) ─────────────────────────

public sealed record PlanProposal(
    bool ReplaceExisting,
    IReadOnlyList<PlanProposalEntry> Entries,
    IReadOnlyList<PlanSlotRef>? ClearSlots = null,
    // What was asked for and isn't in it, as a reaction to it, or to something in it, is on record.
    IReadOnlyList<string>? LeftOut = null);

/// <summary>A (day, meal) slot to clear — for removing planned items via chat.</summary>
public sealed record PlanSlotRef(string Date, string Meal, bool Include = true);

/// <summary>One planned slot. ItemType is "meal", "food", "ingredient" (existing),
/// or "new" (not in the catalog — will be created on confirm). For "new" items,
/// <see cref="Tier"/> + <see cref="Classifications"/> describe what to create.</summary>
public sealed record PlanProposalEntry(
    string Date,          // yyyy-MM-dd (local)
    string Meal,          // Breakfast/Lunch/Dinner/Snack
    string ItemName,
    string ItemType,
    int? FoodId,
    int? MealId,
    bool Include = true,
    string Tier = "Food",
    IReadOnlyList<ProposedTag>? Classifications = null);

/// <summary>Outcome of committing a proposal, surfaced on the card + as a toast.</summary>
public sealed record ProposalCommitResult(bool Ok, string Message);
