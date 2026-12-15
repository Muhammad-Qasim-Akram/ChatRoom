using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatRoom.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddClientMsgId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "client_msg_id",
                table: "chat_message",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "uq_chat_message_room_sender_client_msg_id",
                table: "chat_message",
                columns: new[] { "room_id", "sender_id", "client_msg_id" },
                unique: true,
                filter: "\"client_msg_id\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_chat_message_room_sender_client_msg_id",
                table: "chat_message");

            migrationBuilder.DropColumn(
                name: "client_msg_id",
                table: "chat_message");
        }
    }
}
