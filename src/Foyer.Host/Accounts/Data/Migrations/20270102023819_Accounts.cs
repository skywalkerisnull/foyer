using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Accounts.Data.Migrations;

/// <inheritdoc />
public partial class _20270102023819_Accounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "accounts");

        migrationBuilder.CreateTable(
            name: "accounts",
            schema: "accounts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                username = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                username_key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                password_hash = table.Column<string>(type: "text", nullable: true),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                version = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_accounts", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "one_time_codes",
            schema: "accounts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                purpose = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                hash = table.Column<byte[]>(type: "bytea", nullable: false),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_one_time_codes", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "spent",
            schema: "accounts",
            columns: table => new
            {
                hash = table.Column<byte[]>(type: "bytea", nullable: false),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_spent", x => x.hash);
            });

        migrationBuilder.CreateTable(
            name: "authenticator_keys",
            schema: "accounts",
            columns: table => new
            {
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                secret = table.Column<string>(type: "text", nullable: false),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_authenticator_keys", x => x.account_id);
                table.ForeignKey(
                    name: "FK_authenticator_keys_accounts_account_id",
                    column: x => x.account_id,
                    principalSchema: "accounts",
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "passkeys",
            schema: "accounts",
            columns: table => new
            {
                id = table.Column<byte[]>(type: "bytea", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                public_key = table.Column<byte[]>(type: "bytea", nullable: false),
                name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                aaguid = table.Column<byte[]>(type: "bytea", nullable: true),
                sign_count = table.Column<long>(type: "bigint", nullable: false),
                transports = table.Column<string[]>(type: "text[]", nullable: true),
                user_verified = table.Column<bool>(type: "boolean", nullable: false),
                backup_eligible = table.Column<bool>(type: "boolean", nullable: false),
                backed_up = table.Column<bool>(type: "boolean", nullable: false),
                attestation_object = table.Column<byte[]>(type: "bytea", nullable: false),
                client_data = table.Column<byte[]>(type: "bytea", nullable: false),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_passkeys", x => x.id);
                table.ForeignKey(
                    name: "FK_passkeys_accounts_account_id",
                    column: x => x.account_id,
                    principalSchema: "accounts",
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "recovery_codes",
            schema: "accounts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                hash = table.Column<string>(type: "text", nullable: false),
                made_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_recovery_codes", x => x.id);
                table.ForeignKey(
                    name: "FK_recovery_codes_accounts_account_id",
                    column: x => x.account_id,
                    principalSchema: "accounts",
                    principalTable: "accounts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_accounts_subject",
            schema: "accounts",
            table: "accounts",
            column: "subject",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_accounts_username_key",
            schema: "accounts",
            table: "accounts",
            column: "username_key",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_one_time_codes_hash",
            schema: "accounts",
            table: "one_time_codes",
            column: "hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_passkeys_account_id",
            schema: "accounts",
            table: "passkeys",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_recovery_codes_account_id",
            schema: "accounts",
            table: "recovery_codes",
            column: "account_id");

        migrationBuilder.CreateIndex(
            name: "IX_spent_ends_at",
            schema: "accounts",
            table: "spent",
            column: "ends_at");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "authenticator_keys",
            schema: "accounts");

        migrationBuilder.DropTable(
            name: "one_time_codes",
            schema: "accounts");

        migrationBuilder.DropTable(
            name: "passkeys",
            schema: "accounts");

        migrationBuilder.DropTable(
            name: "recovery_codes",
            schema: "accounts");

        migrationBuilder.DropTable(
            name: "spent",
            schema: "accounts");

        migrationBuilder.DropTable(
            name: "accounts",
            schema: "accounts");
    }
}
