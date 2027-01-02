using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <summary>
/// Step 6 of keeping homes apart (ADR-0028), for Prospera: the home in each of its tables, and foreign keys with it beside the old. The old go in step 14.
/// <c>household_version</c> is in the model from here on: it was there already, so nothing makes it. Its count is a home's own now, and so is what refuses a save that began before it was cleared.
/// </summary>
[CopiesFit(true, because: "every row that goes back is the home's it's put back for, whatever it says itself")]
public partial class _20270102060036_KeptApart : Migration
{
    internal static readonly string[] Tables =
    [
        "account_csv_mappings", "account_number_keys", "account_numbers", "account_offsets", "account_rate_steps", "account_shares", "account_terms", "accounts", "assistant_agreements",
        "assistant_calls", "assumptions", "bank_categories", "bill_reminders", "budget_accounts", "budgets", "calendar_hidden_categories", "categories", "category_rules", "changed_fields",
        "changes", "envelope_accounts", "envelope_amounts", "envelope_categories", "envelope_moves", "envelopes", "feed_accounts", "feed_banks", "feed_connections", "feed_ids",
        "feed_left_out", "feed_paces", "feed_pending", "feed_turns", "goals", "holding_entries", "household_version", "import_answers", "import_files", "import_given_ids",
        "import_recognised", "imports", "link_lots", "movement_words", "owed_openings", "pay_details", "payment_answers", "people", "person_tax", "reconciliation_ticks", "reconciliations",
        "recorded_values", "recurring_amounts", "recurring_dismissals", "recurring_exceptions", "recurring_items", "rental_details", "rental_flows", "rule_counts", "scenario_change_owners",
        "scenario_changes", "scenarios", "securities", "security_past_codes", "security_prices", "security_splits", "sent_forms", "share_report_numbers", "share_report_recognised",
        "share_reports", "start_agains", "transaction_splits", "transactions", "week_changes",
    ];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // First, as it takes every table it needs at once. What comes after it needs no other.
        migrationBuilder.AddTheHome("prospera", Tables);
        // The index that finds the other side of a transfer is made again by the third, with more in it. Dropping it there would wait for whoever reads, while every table is held.
        migrationBuilder.DropIndex(name: "IX_transactions_amount_cents_date", table: "transactions");
        // The version before counts by it as well: its sum is over the one home there is.
        // Waiting is done where the count is moved, as whoever clears a home holds all of its counts. So what has been cleared meanwhile is looked at after that.
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION household_moved() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                whose uuid;
                own integer;
            BEGIN
                IF TG_OP = 'TRUNCATE' THEN
                    UPDATE household_version SET moves = moves + 1 WHERE slot = 1;
                    RETURN NULL;
                END IF;
                BEGIN
                    IF TG_OP = 'DELETE' THEN whose := OLD.household_id; ELSE whose := NEW.household_id; END IF;
                EXCEPTION WHEN undefined_column THEN
                    -- A table that says no home, which a version to come may have: whatever it is, nobody goes on with what they remember.
                    UPDATE household_version SET moves = moves + 1 WHERE slot = 1;
                    RETURN NULL;
                END;
                IF current_setting('prospera.household_moved', true) = whose::text THEN RETURN NULL; END IF;
                SELECT slot INTO own FROM household_version WHERE household_id = whose ORDER BY slot LIMIT 1 FOR UPDATE SKIP LOCKED;
                IF own IS NULL AND NOT EXISTS (SELECT 1 FROM household_version WHERE household_id = whose) THEN
                    INSERT INTO household_version (household_id, slot, moves) SELECT whose, s, 0 FROM generate_series(1, 32) s ON CONFLICT (household_id, slot) DO NOTHING;
                END IF;
                UPDATE household_version SET moves = moves + 1 WHERE household_id = whose AND slot = coalesce(own, 1);
                IF NOT FOUND THEN RAISE EXCEPTION 'The version of home % could not be moved on.', whose; END IF;
                IF TG_TABLE_NAME <> 'start_agains' AND EXISTS (SELECT 1 FROM start_agains WHERE household_id = whose AND done_at > now() AND done_at <= clock_timestamp()) THEN
                    RAISE EXCEPTION 'This began before Prospera was cleared or put back.' USING ERRCODE = 'ZH001';
                END IF;
                PERFORM set_config('prospera.household_moved', whose::text, true);
                RETURN NULL;
            END
            $$;
            ALTER FUNCTION household_moved() SET search_path = prospera, pg_temp;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.TakeTheHomeAway("prospera", Tables);
        migrationBuilder.Sql(_20261228234603_SavesOfAnotherHousehold.AsItWas);
        migrationBuilder.CreateIndex(name: "IX_transactions_amount_cents_date", table: "transactions", columns: new[] { "amount_cents", "date" }, filter: "transfer_id IS NULL AND transfer_account_id IS NULL");
    }
}
