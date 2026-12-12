using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ChatRoom.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddNotificationFieldsAndMute : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_chat_notification_recipient_id",
                table: "chat_notification");

            migrationBuilder.AddColumn<DateTime>(
                name: "muted_until",
                table: "chat_room_members",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "notif_type",
                table: "chat_notification",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.AddColumn<long>(
                name: "actor_id",
                table: "chat_notification",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "payload",
                table: "chat_notification",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "read_at",
                table: "chat_notification",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "type",
                table: "chat_notification",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "message");

            migrationBuilder.CreateIndex(
                name: "IX_chat_notification_actor_id",
                table: "chat_notification",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "IX_chat_notification_recipient_id_created_at",
                table: "chat_notification",
                columns: new[] { "recipient_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "IX_chat_notification_recipient_id_type_is_read",
                table: "chat_notification",
                columns: new[] { "recipient_id", "type", "is_read" });

            migrationBuilder.AddForeignKey(
                name: "FK_chat_notification_auth_user_actor_id",
                table: "chat_notification",
                column: "actor_id",
                principalTable: "auth_user",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // Phase 3C backfill: type mirrors the legacy notif_type, actor is the
            // original sender, read_at mirrors is_read (created_at as the best
            // available approximation), and message rows get payload {"count":1}.
            migrationBuilder.Sql("""
                UPDATE chat_notification
                SET type = notif_type,
                    actor_id = sender_id,
                    read_at = CASE WHEN is_read THEN created_at ELSE NULL END;
                """);
            migrationBuilder.Sql("""
                UPDATE chat_notification
                SET payload = '{"count":1}'::jsonb
                WHERE type = 'message' AND payload IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_chat_notification_auth_user_actor_id",
                table: "chat_notification");

            migrationBuilder.DropIndex(
                name: "IX_chat_notification_actor_id",
                table: "chat_notification");

            migrationBuilder.DropIndex(
                name: "IX_chat_notification_recipient_id_created_at",
                table: "chat_notification");

            migrationBuilder.DropIndex(
                name: "IX_chat_notification_recipient_id_type_is_read",
                table: "chat_notification");

            migrationBuilder.DropColumn(
                name: "muted_until",
                table: "chat_room_members");

            migrationBuilder.DropColumn(
                name: "actor_id",
                table: "chat_notification");

            migrationBuilder.DropColumn(
                name: "payload",
                table: "chat_notification");

            migrationBuilder.DropColumn(
                name: "read_at",
                table: "chat_notification");

            migrationBuilder.DropColumn(
                name: "type",
                table: "chat_notification");

            migrationBuilder.AlterColumn<string>(
                name: "notif_type",
                table: "chat_notification",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30);

            migrationBuilder.CreateIndex(
                name: "IX_chat_notification_recipient_id",
                table: "chat_notification",
                column: "recipient_id");
        }
    }
}
