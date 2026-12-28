using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "It adds only the record of clearing, which is in no copy.")]
public partial class _20261227204455_StartAgain : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "start_agains",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                order_no = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                act = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                by_name = table.Column<string>(type: "text", nullable: false),
                by_issuer = table.Column<string>(type: "text", nullable: false),
                by_subject = table.Column<string>(type: "text", nullable: false),
                copy_of = table.Column<Guid>(type: "uuid", nullable: true),
                kept_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                gone_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                accounts = table.Column<int>(type: "integer", nullable: false),
                transactions = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_start_agains", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_start_agains_order_no",
            table: "start_agains",
            column: "order_no",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "start_agains");
    }
}
