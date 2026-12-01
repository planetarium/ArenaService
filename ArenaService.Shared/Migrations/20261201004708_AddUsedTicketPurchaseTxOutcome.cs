using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArenaService.Shared.Migrations
{
    /// <inheritdoc />
    public partial class AddUsedTicketPurchaseTxOutcome : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Rows recorded so far are all purchases that bought tickets: 7 = SUCCESS.
            // Earlier failed purchase logs are not added: before this release the payer of a
            // failed claim was not checked, so such a log may be someone else's claim of the
            // tx, and marking its tx as used would stop the real payer from claiming it.
            migrationBuilder.AddColumn<int>(
                name: "outcome",
                table: "used_ticket_purchase_txs",
                type: "integer",
                nullable: false,
                defaultValue: 7);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "outcome",
                table: "used_ticket_purchase_txs");
        }
    }
}
