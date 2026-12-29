using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SessionPersistence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Oracle 10.0.12 omits the collation annotation in SQL. Keep it explicit on identifiers.
            migrationBuilder.AlterDatabase()
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "staff",
                columns: table => new
                {
                    staff_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    identity_ref = table.Column<string>(type: "varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 255, nullable: false, collation: "utf8mb4_0900_bin"),
                    display_name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff", x => x.staff_id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "stores",
                columns: table => new
                {
                    store_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    store_name = table.Column<string>(type: "varchar(150)", maxLength: 150, nullable: false),
                    time_zone = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stores", x => x.store_id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "audit_events",
                columns: table => new
                {
                    event_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    at_utc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    actor_staff_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    effective_role = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    scope_snapshot = table.Column<string>(type: "json", nullable: true),
                    action = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    outcome = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    reason = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    target_ref = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    correlation_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_events", x => x.event_id);
                    table.ForeignKey(
                        name: "fk_audit_events_staff",
                        column: x => x.actor_staff_id,
                        principalTable: "staff",
                        principalColumn: "staff_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "organisation_grants",
                columns: table => new
                {
                    grant_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    staff_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    active_from = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    active_until = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_organisation_grants", x => x.grant_id);
                    table.UniqueConstraint("uq_owner_organisation_grants", x => new { x.grant_id, x.staff_id });
                    table.CheckConstraint("ck_grant_dates", "active_until IS NULL OR active_until > active_from");
                    table.ForeignKey(
                        name: "fk_organisation_grants_staff",
                        column: x => x.staff_id,
                        principalTable: "staff",
                        principalColumn: "staff_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "staff_assignments",
                columns: table => new
                {
                    assignment_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    staff_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    store_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    role = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    active_from = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    active_until = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_assignments", x => x.assignment_id);
                    table.UniqueConstraint("uq_owner_staff_assignments", x => new { x.assignment_id, x.staff_id, x.role });
                    table.CheckConstraint("ck_assignment_dates", "active_until IS NULL OR active_until > active_from");
                    table.CheckConstraint("ck_assignment_role", "role IN ('counter','inventory','manager')");
                    table.ForeignKey(
                        name: "fk_staff_assignments_staff",
                        column: x => x.staff_id,
                        principalTable: "staff",
                        principalColumn: "staff_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_staff_assignments_stores",
                        column: x => x.store_id,
                        principalTable: "stores",
                        principalColumn: "store_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "staff_sessions",
                columns: table => new
                {
                    session_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    staff_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    grant_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: true, collation: "utf8mb4_0900_bin"),
                    selected_role = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    ticket_digest = table.Column<byte[]>(type: "varbinary(32)", nullable: false),
                    last_seen = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    expires_at = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    revoked_at = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    context_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_sessions", x => x.session_id);
                    table.UniqueConstraint("uq_owner_staff_sessions", x => new { x.session_id, x.staff_id });
                    table.CheckConstraint("ck_session_scope", "(grant_id IS NULL AND selected_role IN ('none','counter','inventory','manager')) OR (grant_id IS NOT NULL AND selected_role = 'administrator')");
                    table.CheckConstraint("ck_session_time", "last_seen < expires_at");
                    table.CheckConstraint("ck_session_version", "context_version >= 1");
                    table.CheckConstraint("ck_ticket_length", "OCTET_LENGTH(ticket_digest) = 32");
                    table.ForeignKey(
                        name: "fk_staff_sessions_organisation_grants",
                        columns: x => new { x.grant_id, x.staff_id },
                        principalTable: "organisation_grants",
                        principalColumns: new[] { "grant_id", "staff_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_staff_sessions_staff",
                        column: x => x.staff_id,
                        principalTable: "staff",
                        principalColumn: "staff_id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "session_assignments",
                columns: table => new
                {
                    session_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    assignment_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    staff_id = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    role = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_session_assignments", x => new { x.session_id, x.assignment_id });
                    table.ForeignKey(
                        name: "fk_session_assignments_staff_assignments",
                        columns: x => new { x.assignment_id, x.staff_id, x.role },
                        principalTable: "staff_assignments",
                        principalColumns: new[] { "assignment_id", "staff_id", "role" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_session_assignments_staff_sessions",
                        columns: x => new { x.session_id, x.staff_id },
                        principalTable: "staff_sessions",
                        principalColumns: new[] { "session_id", "staff_id" },
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_action_at_utc_event_id",
                table: "audit_events",
                columns: new[] { "action", "at_utc", "event_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_actor_staff_id",
                table: "audit_events",
                column: "actor_staff_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_at_utc_event_id",
                table: "audit_events",
                columns: new[] { "at_utc", "event_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_events_correlation_id",
                table: "audit_events",
                column: "correlation_id");

            migrationBuilder.CreateIndex(
                name: "uq_organisation_grants_staff_id_active_from",
                table: "organisation_grants",
                columns: new[] { "staff_id", "active_from" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_session_assignments_assignment_id_staff_id_role",
                table: "session_assignments",
                columns: new[] { "assignment_id", "staff_id", "role" });

            migrationBuilder.CreateIndex(
                name: "ix_session_assignments_session_id_staff_id",
                table: "session_assignments",
                columns: new[] { "session_id", "staff_id" });

            migrationBuilder.CreateIndex(
                name: "uq_staff_identity_ref",
                table: "staff",
                column: "identity_ref",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_assignments_store_id",
                table: "staff_assignments",
                column: "store_id");

            migrationBuilder.CreateIndex(
                name: "uq_staff_assignments_staff_id_role_store_id_active_from",
                table: "staff_assignments",
                columns: new[] { "staff_id", "role", "store_id", "active_from" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_sessions_expires_at",
                table: "staff_sessions",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_staff_sessions_grant_id_staff_id",
                table: "staff_sessions",
                columns: new[] { "grant_id", "staff_id" });

            migrationBuilder.CreateIndex(
                name: "ix_staff_sessions_staff_id_revoked_at",
                table: "staff_sessions",
                columns: new[] { "staff_id", "revoked_at" });

            migrationBuilder.CreateIndex(
                name: "uq_staff_sessions_session_id_staff_id_selected_role",
                table: "staff_sessions",
                columns: new[] { "session_id", "staff_id", "selected_role" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_staff_sessions_ticket_digest",
                table: "staff_sessions",
                column: "ticket_digest",
                unique: true);
            // Keep the session role mutable in EF, while enforcing the current role in MySQL.
            migrationBuilder.Sql("""
                ALTER TABLE session_assignments
                  ADD CONSTRAINT fk_selection_scope FOREIGN KEY (session_id, staff_id, role)
                    REFERENCES staff_sessions (session_id, staff_id, selected_role) ON DELETE CASCADE,
                  ADD single_store_session VARCHAR(64) COLLATE utf8mb4_0900_bin
                    GENERATED ALWAYS AS (IF(role = 'manager', NULL, session_id)) VIRTUAL,
                  ADD UNIQUE INDEX uq_single_store_session (single_store_session);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_events");

            migrationBuilder.DropTable(
                name: "session_assignments");

            migrationBuilder.DropTable(
                name: "staff_assignments");

            migrationBuilder.DropTable(
                name: "staff_sessions");

            migrationBuilder.DropTable(
                name: "stores");

            migrationBuilder.DropTable(
                name: "organisation_grants");

            migrationBuilder.DropTable(
                name: "staff");
        }
    }
}
