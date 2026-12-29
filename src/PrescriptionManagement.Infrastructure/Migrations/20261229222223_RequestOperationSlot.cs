using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations;

public partial class RequestOperationSlot : Migration
{
    // One atomic InnoDB change, including the case-sensitive status and ID.
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE prescription_requests
                ADD COLUMN operation_generation BIGINT NOT NULL DEFAULT 0,
                ADD COLUMN operation_id VARCHAR(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NULL,
                ADD COLUMN operation_status VARCHAR(9) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin NULL,
                ADD UNIQUE INDEX uq_prescription_requests_operation_id (operation_id),
                ADD CONSTRAINT ck_request_operation CHECK (
                    (operation_generation = 0 AND operation_id IS NULL AND operation_status IS NULL) OR
                    (operation_generation > 0 AND operation_id IS NOT NULL AND CHAR_LENGTH(operation_id) = 32
                     AND operation_status IS NOT NULL AND (
                        (MOD(operation_generation,2) = 1 AND operation_status = 'pending') OR
                        (MOD(operation_generation,2) = 0 AND operation_status IN ('committed','aborted'))
                     ))
                );
            """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Never reset a used fence. This check also blocks new reservations
        // between the precondition check and removal of the unused columns.
        migrationBuilder.Sql("""
            ALTER TABLE prescription_requests ADD CONSTRAINT ck_unused_operation
                CHECK (operation_generation = 0);
            """, suppressTransaction: true);
        migrationBuilder.Sql("""
            ALTER TABLE prescription_requests
                DROP CHECK ck_unused_operation,
                DROP CHECK ck_request_operation,
                DROP INDEX uq_prescription_requests_operation_id,
                DROP COLUMN operation_status,
                DROP COLUMN operation_id,
                DROP COLUMN operation_generation;
            """, suppressTransaction: true);
    }
}
