using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
public partial class _20261226101334_AddOffsetDates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_account_offsets",
            table: "account_offsets");

        migrationBuilder.DropIndex(
            name: "IX_account_offsets_offset_id",
            table: "account_offsets");

        // A link that is there keeps no days. The default is only for those rows: the server gives each new one its id.
        migrationBuilder.Sql("ALTER TABLE account_offsets ADD COLUMN id uuid NOT NULL DEFAULT gen_random_uuid();");
        migrationBuilder.Sql("ALTER TABLE account_offsets ALTER COLUMN id DROP DEFAULT;");

        migrationBuilder.AddColumn<DateOnly>(
            name: "from_date",
            table: "account_offsets",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<DateOnly>(
            name: "to_date",
            table: "account_offsets",
            type: "date",
            nullable: true);

        migrationBuilder.AddPrimaryKey(
            name: "PK_account_offsets",
            table: "account_offsets",
            column: "id");

        migrationBuilder.CreateIndex(
            name: "IX_account_offsets_loan_id",
            table: "account_offsets",
            column: "loan_id");

        migrationBuilder.CreateIndex(
            name: "IX_account_offsets_offset_id",
            table: "account_offsets",
            column: "offset_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_account_offsets_days",
            table: "account_offsets",
            sql: "to_date >= from_date");

        // On any night an account is one loan's offset. It is looked at when the transaction ends, because moving one takes two changes.
        migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");
        migrationBuilder.Sql("ALTER TABLE account_offsets ADD CONSTRAINT ex_account_offsets_days EXCLUDE USING gist (offset_id WITH =, daterange(from_date, to_date, '[]') WITH &&) DEFERRABLE INITIALLY DEFERRED;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_account_offsets",
            table: "account_offsets");

        migrationBuilder.DropIndex(
            name: "IX_account_offsets_loan_id",
            table: "account_offsets");

        migrationBuilder.DropIndex(
            name: "IX_account_offsets_offset_id",
            table: "account_offsets");

        migrationBuilder.DropCheckConstraint(
            name: "ck_account_offsets_days",
            table: "account_offsets");

        migrationBuilder.DropColumn(
            name: "id",
            table: "account_offsets");

        migrationBuilder.DropColumn(
            name: "from_date",
            table: "account_offsets");

        migrationBuilder.DropColumn(
            name: "to_date",
            table: "account_offsets");

        migrationBuilder.AddPrimaryKey(
            name: "PK_account_offsets",
            table: "account_offsets",
            columns: new[] { "loan_id", "offset_id" });

        migrationBuilder.CreateIndex(
            name: "IX_account_offsets_offset_id",
            table: "account_offsets",
            column: "offset_id",
            unique: true);
    }
}
