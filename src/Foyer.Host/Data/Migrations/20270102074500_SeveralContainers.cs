using System;
using Foyer;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Foyer.Host.Data.Migrations;

/// <summary>What one container has to know of another: which proofs have been used, and how far Lumen has got with an answer (docs/design/homes-apart.md, step 13).</summary>
public partial class _20270102074500_SeveralContainers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "lumen_answering",
            schema: "home",
            columns: table => new
            {
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                holder = table.Column<Guid>(type: "uuid", nullable: false),
                subject = table.Column<string>(type: "text", nullable: true),
                text = table.Column<string>(type: "text", nullable: false),
                looked_at = table.Column<string[]>(type: "text[]", nullable: false),
                said_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                household_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_lumen_answering", x => x.conversation_id);
            });

        migrationBuilder.CreateTable(
            name: "used_proofs",
            schema: "home",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_used_proofs", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_used_proofs_until",
            schema: "home",
            table: "used_proofs",
            column: "until");

        // The other has no home in it: a proof is a random number, and the installation's.
        migrationBuilder.KeepNewTablesApart("home", "lumen_answering");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "lumen_answering",
            schema: "home");

        migrationBuilder.DropTable(
            name: "used_proofs",
            schema: "home");
    }
}
