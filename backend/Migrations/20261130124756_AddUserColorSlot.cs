using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TimeManagementBackend.Migrations
{
    /// <inheritdoc />
    public partial class AddUserColorSlot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ColorSlot",
                table: "AspNetUsers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Give existing users distinct slots: active users first, alphabetical.
            // 12 must match EmployeeColorSlots.Count.
            migrationBuilder.Sql("""
                UPDATE "AspNetUsers" AS u
                SET "ColorSlot" = s.slot
                FROM (
                    SELECT "Id", (ROW_NUMBER() OVER (ORDER BY "IsDisabled", "FullName", "Id") - 1) % 12 AS slot
                    FROM "AspNetUsers"
                ) AS s
                WHERE u."Id" = s."Id";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ColorSlot",
                table: "AspNetUsers");
        }
    }
}
