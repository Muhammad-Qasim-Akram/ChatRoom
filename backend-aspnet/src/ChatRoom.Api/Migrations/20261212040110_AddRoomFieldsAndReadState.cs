using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatRoom.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddRoomFieldsAndReadState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chat_room_members_auth_user_MembersId",
                table: "chat_room_members");

            migrationBuilder.DropForeignKey(
                name: "FK_chat_room_members_chat_room_RoomsId",
                table: "chat_room_members");

            migrationBuilder.DropIndex(
                name: "IX_chat_message_room_id",
                table: "chat_message");

            migrationBuilder.RenameColumn(
                name: "RoomsId",
                table: "chat_room_members",
                newName: "user_id");

            migrationBuilder.RenameColumn(
                name: "MembersId",
                table: "chat_room_members",
                newName: "room_id");

            migrationBuilder.RenameIndex(
                name: "IX_chat_room_members_RoomsId",
                table: "chat_room_members",
                newName: "IX_chat_room_members_user_id");

            migrationBuilder.AddColumn<DateTime>(
                name: "joined_at",
                table: "chat_room_members",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<long>(
                name: "last_read_message_id",
                table: "chat_room_members",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "role",
                table: "chat_room_members",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "member");

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "chat_room",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "last_message_at",
                table: "chat_room",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "last_message_id",
                table: "chat_room",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "tags",
                table: "chat_room",
                type: "text",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_chat_room_last_message_at",
                table: "chat_room",
                column: "last_message_at");

            migrationBuilder.CreateIndex(
                name: "IX_chat_message_room_id_id",
                table: "chat_message",
                columns: new[] { "room_id", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_message_room_id_timestamp",
                table: "chat_message",
                columns: new[] { "room_id", "timestamp" });

            migrationBuilder.AddForeignKey(
                name: "FK_chat_room_members_auth_user_user_id",
                table: "chat_room_members",
                column: "user_id",
                principalTable: "auth_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_chat_room_members_chat_room_room_id",
                table: "chat_room_members",
                column: "room_id",
                principalTable: "chat_room",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            // Step 3 Backfill: Populate last_message_id/at from existing messages
            migrationBuilder.Sql(@"
                UPDATE chat_room r
                SET last_message_id = (
                    SELECT id FROM chat_message 
                    WHERE room_id = r.id 
                    ORDER BY timestamp DESC, id DESC 
                    LIMIT 1
                ),
                last_message_at = (
                    SELECT timestamp FROM chat_message 
                    WHERE room_id = r.id 
                    ORDER BY timestamp DESC, id DESC 
                    LIMIT 1
                )
                WHERE EXISTS (SELECT 1 FROM chat_message WHERE room_id = r.id);
            ");

            // Step 3 Backfill: Set role='owner' for room creators
            migrationBuilder.Sql(@"
                UPDATE chat_room_members rm
                SET role = 'owner'
                FROM chat_room r
                WHERE rm.room_id = r.id AND rm.user_id = r.created_by;
            ");

            // Step 3 Backfill: Set joined_at to room creation time (best approximation)
            migrationBuilder.Sql(@"
                UPDATE chat_room_members rm
                SET joined_at = r.created_at
                FROM chat_room r
                WHERE rm.room_id = r.id;
            ");

            // Step 3 Backfill: Set last_read_message_id to room's current last_message_id
            // So nobody starts with a huge unread count
            migrationBuilder.Sql(@"
                UPDATE chat_room_members rm
                SET last_read_message_id = r.last_message_id
                FROM chat_room r
                WHERE rm.room_id = r.id AND r.last_message_id IS NOT NULL;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chat_room_members_auth_user_user_id",
                table: "chat_room_members");

            migrationBuilder.DropForeignKey(
                name: "FK_chat_room_members_chat_room_room_id",
                table: "chat_room_members");

            migrationBuilder.DropIndex(
                name: "IX_chat_room_last_message_at",
                table: "chat_room");

            migrationBuilder.DropIndex(
                name: "IX_chat_message_room_id_id",
                table: "chat_message");

            migrationBuilder.DropIndex(
                name: "IX_chat_message_room_id_timestamp",
                table: "chat_message");

            migrationBuilder.DropColumn(
                name: "joined_at",
                table: "chat_room_members");

            migrationBuilder.DropColumn(
                name: "last_read_message_id",
                table: "chat_room_members");

            migrationBuilder.DropColumn(
                name: "role",
                table: "chat_room_members");

            migrationBuilder.DropColumn(
                name: "description",
                table: "chat_room");

            migrationBuilder.DropColumn(
                name: "last_message_at",
                table: "chat_room");

            migrationBuilder.DropColumn(
                name: "last_message_id",
                table: "chat_room");

            migrationBuilder.DropColumn(
                name: "tags",
                table: "chat_room");

            migrationBuilder.RenameColumn(
                name: "user_id",
                table: "chat_room_members",
                newName: "RoomsId");

            migrationBuilder.RenameColumn(
                name: "room_id",
                table: "chat_room_members",
                newName: "MembersId");

            migrationBuilder.RenameIndex(
                name: "IX_chat_room_members_user_id",
                table: "chat_room_members",
                newName: "IX_chat_room_members_RoomsId");

            migrationBuilder.CreateIndex(
                name: "IX_chat_message_room_id",
                table: "chat_message",
                column: "room_id");

            migrationBuilder.AddForeignKey(
                name: "FK_chat_room_members_auth_user_MembersId",
                table: "chat_room_members",
                column: "MembersId",
                principalTable: "auth_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_chat_room_members_chat_room_RoomsId",
                table: "chat_room_members",
                column: "RoomsId",
                principalTable: "chat_room",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
