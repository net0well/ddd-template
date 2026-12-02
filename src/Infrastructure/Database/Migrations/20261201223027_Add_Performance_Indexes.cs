using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class Add_Performance_Indexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_todo_items_user_id",
                schema: "public",
                table: "todo_items");

            migrationBuilder.CreateIndex(
                name: "ix_todo_items_user_id_created_on_utc_id",
                schema: "public",
                table: "todo_items",
                columns: new[] { "user_id", "created_on_utc", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_refresh_tokens_expires_on_utc",
                schema: "public",
                table: "refresh_tokens",
                column: "expires_on_utc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_todo_items_user_id_created_on_utc_id",
                schema: "public",
                table: "todo_items");

            migrationBuilder.DropIndex(
                name: "ix_refresh_tokens_expires_on_utc",
                schema: "public",
                table: "refresh_tokens");

            migrationBuilder.CreateIndex(
                name: "ix_todo_items_user_id",
                schema: "public",
                table: "todo_items",
                column: "user_id");
        }
    }
}
