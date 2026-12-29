using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations;

public partial class OneLinePerRequest : Migration
{
    // See README for the conflict count. One atomic InnoDB ALTER keeps the
    // request FK covered even if a concurrent insert defeats the preflight.
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE request_items
                ADD UNIQUE INDEX uq_request_items_request_id (request_id),
                DROP INDEX uq_request_items_request_id_medicine_id;
            """, suppressTransaction: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE request_items
                ADD UNIQUE INDEX uq_request_items_request_id_medicine_id (request_id, medicine_id),
                DROP INDEX uq_request_items_request_id;
            """, suppressTransaction: true);
}
