using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PrescriptionManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class StaffCredentials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "staff_accounts",
                columns: table => new
                {
                    identity_ref = table.Column<string>(type: "varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 255, nullable: false, collation: "utf8mb4_0900_bin"),
                    normalized_user_name = table.Column<string>(type: "varchar(128) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 128, nullable: false, collation: "utf8mb4_0900_bin"),
                    password_hash = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false),
                    security_stamp = table.Column<string>(type: "varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_bin", maxLength: 64, nullable: false, collation: "utf8mb4_0900_bin"),
                    enabled = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_accounts", x => x.identity_ref);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "uq_staff_accounts_normalized_user_name",
                table: "staff_accounts",
                column: "normalized_user_name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "staff_accounts");
        }
    }
}
