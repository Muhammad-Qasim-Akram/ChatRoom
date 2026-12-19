using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatRoom.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddReplyToMessage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "reply_to_id",
                table: "chat_message",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_chat_message_reply_to_id",
                table: "chat_message",
                column: "reply_to_id");

            migrationBuilder.AddForeignKey(
                name: "FK_chat_message_chat_message_reply_to_id",
                table: "chat_message",
                column: "reply_to_id",
                principalTable: "chat_message",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chat_message_chat_message_reply_to_id",
                table: "chat_message");

            migrationBuilder.DropIndex(
                name: "IX_chat_message_reply_to_id",
                table: "chat_message");

            migrationBuilder.DropColumn(
                name: "reply_to_id",
                table: "chat_message");
        }
    }
}
