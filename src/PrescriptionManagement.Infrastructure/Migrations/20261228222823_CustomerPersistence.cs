using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class CustomerPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // As in SessionPersistence, MySQL needs explicit type clauses to emit binary collations.
            migrationBuilder.CreateTable(
                name: "customers",
                columns: table => new
                {
                    customer_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    full_name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    address = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false),
                    birth_date = table.Column<DateTime>(type: "date", nullable: false),
                    registration = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    allergy_reviewed_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    condition_reviewed_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    history_reviewed_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    identity_version = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customers", x => x.customer_id);
                    table.CheckConstraint("ck_customer_name", "CHAR_LENGTH(TRIM(full_name)) > 0");
                    table.CheckConstraint("ck_customer_registration", "registration IN ('active','inactive')");
                    table.CheckConstraint("ck_customer_version", "identity_version > 0");
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "allergies",
                columns: table => new
                {
                    allergy_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    customer_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    substance = table.Column<string>(type: "varchar(160)", maxLength: 160, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_allergies", x => x.allergy_id);
                    table.ForeignKey(
                        name: "fk_allergies_customers",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "customer_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "customer_conditions",
                columns: table => new
                {
                    condition_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    customer_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    description = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_customer_conditions", x => x.condition_id);
                    table.ForeignKey(
                        name: "fk_customer_conditions_customers",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "customer_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "prescription_requests",
                columns: table => new
                {
                    request_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    customer_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    opened_by = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    state = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    revision = table.Column<int>(type: "int", nullable: false),
                    opened_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    updated_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prescription_requests", x => x.request_id);
                    table.CheckConstraint("ck_request_dates", "updated_at >= opened_at");
                    table.CheckConstraint("ck_request_revision", "revision > 0");
                    table.CheckConstraint("ck_request_state", "state IN ('draft','pendingId','ready','refused','cancelled','completed')");
                    table.ForeignKey(
                        name: "fk_prescription_requests_customers",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "customer_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_prescription_requests_staff_assignments",
                        column: x => x.opened_by,
                        principalTable: "staff_assignments",
                        principalColumn: "assignment_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "verifications",
                columns: table => new
                {
                    event_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    request_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    checked_by = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    revision = table.Column<int>(type: "int", nullable: false),
                    check_type = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    outcome = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    checked_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_verifications", x => x.event_id);
                    table.UniqueConstraint("uq_owner_verifications", x => new { x.event_id, x.request_id, x.revision, x.checked_by });
                    table.CheckConstraint("ck_verification_outcome", "outcome IN ('pass','fail','unavailable')");
                    table.CheckConstraint("ck_verification_revision", "revision > 0");
                    table.CheckConstraint("ck_verification_type", "check_type IN ('customerMatch','productDob')");
                    table.ForeignKey(
                        name: "fk_verifications_prescription_requests",
                        column: x => x.request_id,
                        principalTable: "prescription_requests",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_verifications_staff_assignments",
                        column: x => x.checked_by,
                        principalTable: "staff_assignments",
                        principalColumn: "assignment_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "session_encounters",
                columns: table => new
                {
                    session_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    lookup_generation = table.Column<long>(type: "bigint", nullable: false),
                    context_version = table.Column<long>(type: "bigint", nullable: false),
                    request_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    verification_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    assignment_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    request_revision = table.Column<int>(type: "int", nullable: true),
                    identity_version = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_session_encounters", x => x.session_id);
                    table.CheckConstraint("ck_encounter_binding", "(request_id IS NULL AND verification_id IS NULL AND assignment_id IS NULL AND request_revision IS NULL AND identity_version IS NULL) OR (request_id IS NOT NULL AND verification_id IS NOT NULL AND assignment_id IS NOT NULL AND request_revision IS NOT NULL AND request_revision > 0 AND identity_version IS NOT NULL AND identity_version > 0)");
                    table.CheckConstraint("ck_encounter_versions", "lookup_generation > 0 AND context_version > 0");
                    table.ForeignKey(
                        name: "fk_session_encounters_prescription_requests",
                        column: x => x.request_id,
                        principalTable: "prescription_requests",
                        principalColumn: "request_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_session_encounters_staff_assignments",
                        column: x => x.assignment_id,
                        principalTable: "staff_assignments",
                        principalColumn: "assignment_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_session_encounters_staff_sessions",
                        column: x => x.session_id,
                        principalTable: "staff_sessions",
                        principalColumn: "session_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_session_encounters_verifications",
                        columns: x => new { x.verification_id, x.request_id, x.request_revision, x.assignment_id },
                        principalTable: "verifications",
                        principalColumns: new[] { "event_id", "request_id", "revision", "checked_by" },
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_allergies_customer_id",
                table: "allergies",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_conditions_customer_id",
                table: "customer_conditions",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_prescription_requests_customer_id_state_request_id",
                table: "prescription_requests",
                columns: new[] { "customer_id", "state", "request_id" });

            migrationBuilder.CreateIndex(
                name: "ix_prescription_requests_opened_by_state",
                table: "prescription_requests",
                columns: new[] { "opened_by", "state" });

            migrationBuilder.CreateIndex(
                name: "ix_session_encounters_assignment_id",
                table: "session_encounters",
                column: "assignment_id");

            migrationBuilder.CreateIndex(
                name: "ix_session_encounters_evidence",
                table: "session_encounters",
                columns: new[] { "verification_id", "request_id", "request_revision", "assignment_id" });

            migrationBuilder.CreateIndex(
                name: "ix_session_encounters_request_id",
                table: "session_encounters",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_verifications_checked_by",
                table: "verifications",
                column: "checked_by");

            migrationBuilder.CreateIndex(
                name: "ix_verifications_request_evidence",
                table: "verifications",
                columns: new[] { "request_id", "revision", "check_type", "checked_at", "event_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "allergies");

            migrationBuilder.DropTable(
                name: "customer_conditions");

            migrationBuilder.DropTable(
                name: "session_encounters");

            migrationBuilder.DropTable(
                name: "verifications");

            migrationBuilder.DropTable(
                name: "prescription_requests");

            migrationBuilder.DropTable(
                name: "customers");
        }
    }
}
