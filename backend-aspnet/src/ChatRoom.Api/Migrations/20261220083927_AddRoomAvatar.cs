using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatRoom.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddRoomAvatar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "avatar_file_id",
                table: "chat_room",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_chat_room_avatar_file_id",
                table: "chat_room",
                column: "avatar_file_id");

            migrationBuilder.AddForeignKey(
                name: "FK_chat_room_stored_files_avatar_file_id",
                table: "chat_room",
                column: "avatar_file_id",
                principalTable: "stored_files",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chat_room_stored_files_avatar_file_id",
                table: "chat_room");

            migrationBuilder.DropIndex(
                name: "IX_chat_room_avatar_file_id",
                table: "chat_room");

            migrationBuilder.DropColumn(
                name: "avatar_file_id",
                table: "chat_room");
        }
    }
}
