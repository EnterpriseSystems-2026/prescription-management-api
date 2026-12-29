using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StockBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Match the parent key collations explicitly, as in MedicationHistory.
            migrationBuilder.CreateTable(
                name: "stock_batches",
                columns: table => new
                {
                    batch_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    store_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    medicine_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    lot_code = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    expires_on = table.Column<DateTime>(type: "date", nullable: false),
                    on_hand = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_batches", x => x.batch_id);
                    table.CheckConstraint("ck_stock_lot", "REGEXP_LIKE(lot_code, '[^[:space:]]')");
                    table.CheckConstraint("ck_stock_on_hand", "on_hand >= 0");
                    table.ForeignKey(
                        name: "fk_stock_batches_medicines",
                        column: x => x.medicine_id,
                        principalTable: "medicines",
                        principalColumn: "medicine_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_stock_batches_stores",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "store_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_stock_batches_medicine_id",
                table: "stock_batches",
                column: "medicine_id");

            migrationBuilder.CreateIndex(
                name: "ix_stock_batches_store_id_medicine_id_expires_on_batch_id",
                table: "stock_batches",
                columns: new[] { "store_id", "medicine_id", "expires_on", "batch_id" });

            migrationBuilder.CreateIndex(
                name: "uq_stock_batches_store_id_medicine_id_lot_code",
                table: "stock_batches",
                columns: new[] { "store_id", "medicine_id", "lot_code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_batches");
        }
    }
}
