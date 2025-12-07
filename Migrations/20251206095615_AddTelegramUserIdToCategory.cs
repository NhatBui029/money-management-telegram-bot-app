using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MoneyManagementBotApp.Migrations
{
    /// <inheritdoc />
    public partial class AddTelegramUserIdToCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "TelegramUserId",
                table: "Categories",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TelegramUserId",
                table: "Categories");
        }
    }
}
