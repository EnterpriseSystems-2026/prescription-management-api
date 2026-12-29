using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MedicationHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // MySQL provider omits column collation annotations in SQL. Match KAN-53 binary keys explicitly.
            migrationBuilder.CreateTable(
                name: "completions",
                columns: table => new
                {
                    request_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    receipt_ref = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    confirmed_by = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    completed_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_completions", x => x.request_id);
                    table.CheckConstraint("ck_completion_receipt", "CHAR_LENGTH(TRIM(receipt_ref)) > 0");
                    table.ForeignKey(
                        name: "fk_completions_prescription_requests",
                        column: x => x.request_id,
                        principalTable: "prescription_requests",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_completions_staff_assignments",
                        column: x => x.confirmed_by,
                        principalTable: "staff_assignments",
                        principalColumn: "assignment_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "medicines",
                columns: table => new
                {
                    medicine_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    display_name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    dob_check = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_medicines", x => x.medicine_id);
                    table.CheckConstraint("ck_medicine_dob", "dob_check IN (0,1)");
                    table.CheckConstraint("ck_medicine_name", "CHAR_LENGTH(TRIM(display_name)) > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "prior_medications",
                columns: table => new
                {
                    prior_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    customer_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    medicine_name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    source_ref = table.Column<string>(type: "varchar(150) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 150, nullable: false, collation: "utf8mb4_0900_bin"),
                    taken_on = table.Column<DateTime>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prior_medications", x => x.prior_id);
                    table.CheckConstraint("ck_prior_name", "CHAR_LENGTH(TRIM(medicine_name)) > 0");
                    table.CheckConstraint("ck_prior_source", "CHAR_LENGTH(TRIM(source_ref)) > 0");
                    table.ForeignKey(
                        name: "fk_prior_medications_customers",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "customer_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "request_items",
                columns: table => new
                {
                    item_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    request_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    medicine_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    units = table.Column<int>(type: "int", nullable: false),
                    usable_after = table.Column<int>(type: "int", nullable: true),
                    medicine_name_snapshot = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request_items", x => x.item_id);
                    table.CheckConstraint("ck_item_snapshot", "(usable_after IS NULL AND medicine_name_snapshot IS NULL) OR (usable_after IS NOT NULL AND usable_after >= 0 AND medicine_name_snapshot IS NOT NULL AND CHAR_LENGTH(TRIM(medicine_name_snapshot)) > 0)");
                    table.CheckConstraint("ck_item_units", "units > 0");
                    table.ForeignKey(
                        name: "fk_request_items_medicines",
                        column: x => x.medicine_id,
                        principalTable: "medicines",
                        principalColumn: "medicine_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_prescription_requests",
                        column: x => x.request_id,
                        principalTable: "prescription_requests",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_completions_completed_at_request_id",
                table: "completions",
                columns: new[] { "completed_at", "request_id" });

            migrationBuilder.CreateIndex(
                name: "ix_completions_confirmed_by",
                table: "completions",
                column: "confirmed_by");

            migrationBuilder.CreateIndex(
                name: "uq_completions_receipt_ref",
                table: "completions",
                column: "receipt_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_prior_medications_customer_id_taken_on_prior_id",
                table: "prior_medications",
                columns: new[] { "customer_id", "taken_on", "prior_id" });

            migrationBuilder.CreateIndex(
                name: "uq_prior_medications_source_ref",
                table: "prior_medications",
                column: "source_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_request_items_medicine_id_request_id",
                table: "request_items",
                columns: new[] { "medicine_id", "request_id" });

            migrationBuilder.CreateIndex(
                name: "uq_request_items_request_id_medicine_id",
                table: "request_items",
                columns: new[] { "request_id", "medicine_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "completions");

            migrationBuilder.DropTable(
                name: "prior_medications");

            migrationBuilder.DropTable(
                name: "request_items");

            migrationBuilder.DropTable(
                name: "medicines");
        }
    }
}
