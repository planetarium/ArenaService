using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ArenaService.Shared.Migrations
{
    /// <inheritdoc />
    public partial class AddUsedTicketPurchaseTxs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "used_ticket_purchase_txs",
                columns: table => new
                {
                    tx_id = table.Column<string>(type: "text", nullable: false),
                    ticket_type = table.Column<int>(type: "integer", nullable: false),
                    purchase_log_id = table.Column<int>(type: "integer", nullable: false),
                    avatar_address = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_used_ticket_purchase_txs", x => x.tx_id);
                });

            // Mark every tx that already bought tickets as used, so it cannot be redeemed
            // again. ticket_type: 0 = BATTLE, 1 = REFRESH. purchase_status 7 = SUCCESS.
            // If a tx bought tickets more than once, the earliest purchase is recorded,
            // battle tickets first.
            migrationBuilder.Sql(
                @"INSERT INTO used_ticket_purchase_txs
                      (tx_id, ticket_type, purchase_log_id, avatar_address, created_at)
                  SELECT DISTINCT ON (tx_id) tx_id, 0, id, avatar_address, updated_at
                  FROM battle_ticket_purchase_logs
                  WHERE purchase_status = 7
                  ORDER BY tx_id, updated_at, id
                  ON CONFLICT (tx_id) DO NOTHING;"
            );
            migrationBuilder.Sql(
                @"INSERT INTO used_ticket_purchase_txs
                      (tx_id, ticket_type, purchase_log_id, avatar_address, created_at)
                  SELECT DISTINCT ON (tx_id) tx_id, 1, id, avatar_address, updated_at
                  FROM refresh_ticket_purchase_logs
                  WHERE purchase_status = 7
                  ORDER BY tx_id, updated_at, id
                  ON CONFLICT (tx_id) DO NOTHING;"
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "used_ticket_purchase_txs");
        }
    }
}
