using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mise.Server.Data.Migrations;

/// <summary>
/// Step 6 of keeping homes apart (ADR-0028), for Mise: the home in each table, and foreign keys with it beside the old. The old go in step 14.
/// <c>files_to_remove</c> is here with the tables that name files, so that its key has the home when they do.
/// </summary>
public partial class _20270102092128_MiseKeptApart : Migration
{
    internal static readonly string[] Tables =
    [
        "absences", "coles_sends", "cook_help_drafts", "cook_help_messages", "cook_help_photos", "cook_help_uses", "cook_once", "cook_session_cooks", "cook_session_dishes",
        "cook_session_steps", "cook_session_ticks", "cook_session_timers", "cook_sessions", "files_to_remove", "freezer_batches", "kitchen_timers", "meal_entries", "meal_entry_cooks",
        "meal_entry_eaters", "meal_entry_parts", "meal_lines", "meal_votes", "moved", "moving_answers", "pantry_items", "people", "pizza_made", "pizza_toppings", "pizzas", "plan_news", "product_links",
        "product_search_results", "product_searches", "products_not_same", "recipe_change_lines", "recipe_changes", "recipe_ingredients", "recipe_notes", "recipe_photos", "recipe_steps",
        "recipes", "reminder_trial", "roast_profiles", "roast_timings", "saved_meal_choices", "saved_meal_dishes", "saved_meal_parts", "saved_meals", "sent_changes", "shop_products", "shopped_weeks",
        "shopping_began", "shopping_checks", "shopping_got", "shopping_home", "shopping_send_shares", "shopping_sends", "shopping_starts", "takeaway_places", "week_change_meals",
        "week_changes",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddTheHome("mise", Tables);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.TakeTheHomeAway("mise", Tables);
}
