using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Prospera.Server.StartAgain;

#nullable disable

namespace Prospera.Server.Data.Migrations;

/// <inheritdoc />
[CopiesFit(true, because: "an older copy has no answers, and a payment without one is one that the forecast's rules decide about")]
public partial class _20261229054951_PaymentAnswers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "payment_answers",
            columns: table => new
            {
                transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                answer = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_answers", x => x.transaction_id);
                table.CheckConstraint("ck_payment_answers_answer", "answer IN ('OneOff', 'Again')");
                table.ForeignKey(
                    name: "FK_payment_answers_transactions_transaction_id",
                    column: x => x.transaction_id,
                    principalTable: "transactions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "payment_answers");
    }
}
