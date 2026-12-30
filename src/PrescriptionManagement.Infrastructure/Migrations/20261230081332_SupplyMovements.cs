using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SupplyMovements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_movements",
                columns: table => new
                {
                    item_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    batch_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    units = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movements", x => new { x.item_id, x.batch_id });
                    table.CheckConstraint("ck_movement_units", "units > 0");
                    table.ForeignKey(
                        name: "fk_stock_movements_request_items",
                        column: x => x.item_id,
                        principalTable: "request_items",
                        principalColumn: "item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_movements_stock_batches",
                        column: x => x.batch_id,
                        principalTable: "stock_batches",
                        principalColumn: "batch_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_batch_id",
                table: "stock_movements",
                column: "batch_id");

            migrationBuilder.Sql("""
                CREATE TRIGGER freeze_supplied_item BEFORE UPDATE ON request_items
                FOR EACH ROW BEGIN
                    IF OLD.usable_after IS NOT NULL THEN
                        SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Supplied item is immutable';
                    END IF;
                END;
                """, suppressTransaction: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The positive units check makes this rollback safe only on an empty ledger.
            migrationBuilder.Sql("ALTER TABLE stock_movements ADD CONSTRAINT ck_empty_movements CHECK (units <= 0);",
                suppressTransaction: true);
            migrationBuilder.Sql("DROP TRIGGER freeze_supplied_item;", suppressTransaction: true);
            migrationBuilder.DropTable(
                name: "stock_movements");
        }
    }
}
