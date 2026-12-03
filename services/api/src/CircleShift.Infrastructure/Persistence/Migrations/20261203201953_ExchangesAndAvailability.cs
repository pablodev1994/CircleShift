using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ExchangesAndAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "availability_windows",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    iso_day = table.Column<short>(type: "smallint", nullable: false),
                    start_minute = table.Column<int>(type: "integer", nullable: false),
                    end_minute = table.Column<int>(type: "integer", nullable: false),
                    time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_availability_windows", x => x.id);
                    table.CheckConstraint("ck_availability_windows_iso_day", "iso_day BETWEEN 1 AND 7");
                    table.CheckConstraint("ck_availability_windows_minutes", "start_minute >= 0 AND end_minute <= 1440 AND start_minute < end_minute AND start_minute % 15 = 0 AND end_minute % 15 = 0");
                    table.ForeignKey(
                        name: "fk_availability_windows_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "exchanges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requester_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_minutes = table.Column<int>(type: "integer", nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    responded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exchanges", x => x.id);
                    table.CheckConstraint("ck_exchanges_expires_after_created", "expires_at > created_at");
                    table.CheckConstraint("ck_exchanges_message_length", "char_length(message) <= 500");
                    table.CheckConstraint("ck_exchanges_not_self", "requester_id <> recipient_id");
                    table.CheckConstraint("ck_exchanges_provider", "provider_id = requester_id OR provider_id = recipient_id");
                    table.CheckConstraint("ck_exchanges_responded_at", "status NOT IN ('accepted', 'declined') OR responded_at IS NOT NULL");
                    table.CheckConstraint("ck_exchanges_session_minutes", "session_minutes BETWEEN 15 AND 180");
                    table.CheckConstraint("ck_exchanges_status", "status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled')");
                    table.CheckConstraint("ck_exchanges_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_exchanges_post",
                        column: x => x.post_id,
                        principalTable: "posts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_exchanges_recipient",
                        column: x => x.recipient_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_exchanges_requester",
                        column: x => x.requester_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "exchange_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    exchange_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    from_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    to_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exchange_events", x => x.id);
                    table.CheckConstraint("ck_exchange_events_first", "(version = 1) = (from_status IS NULL)");
                    table.CheckConstraint("ck_exchange_events_from_status", "from_status IS NULL OR from_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled')");
                    table.CheckConstraint("ck_exchange_events_reason_length", "char_length(reason) <= 300");
                    table.CheckConstraint("ck_exchange_events_to_status", "to_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled')");
                    table.ForeignKey(
                        name: "fk_exchange_events_exchange",
                        column: x => x.exchange_id,
                        principalTable: "exchanges",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_availability_windows_member_day_start",
                table: "availability_windows",
                columns: new[] { "member_id", "iso_day", "start_minute" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_exchange_events_exchange_version",
                table: "exchange_events",
                columns: new[] { "exchange_id", "version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_exchanges_proposed_expires_at",
                table: "exchanges",
                column: "expires_at",
                filter: "status = 'proposed'");

            migrationBuilder.CreateIndex(
                name: "ix_exchanges_recipient_updated",
                table: "exchanges",
                columns: new[] { "recipient_id", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ix_exchanges_requester_updated",
                table: "exchanges",
                columns: new[] { "requester_id", "updated_at" });

            migrationBuilder.CreateIndex(
                name: "ux_exchanges_open_per_post_requester",
                table: "exchanges",
                columns: new[] { "post_id", "requester_id" },
                unique: true,
                filter: "status IN ('proposed', 'accepted')");

            // The audit trail is append-only: rows can be added (and go away with
            // their exchange), but never rewritten.
            migrationBuilder.Sql("""
                CREATE FUNCTION exchange_events_reject_update() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'exchange_events rows cannot be changed'
                        USING ERRCODE = 'restrict_violation';
                END;
                $$;

                CREATE TRIGGER trg_exchange_events_no_update
                    BEFORE UPDATE ON exchange_events
                    FOR EACH ROW EXECUTE FUNCTION exchange_events_reject_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_exchange_events_no_update ON exchange_events;
                DROP FUNCTION IF EXISTS exchange_events_reject_update();
                """);

            migrationBuilder.DropTable(
                name: "availability_windows");

            migrationBuilder.DropTable(
                name: "exchange_events");

            migrationBuilder.DropTable(
                name: "exchanges");
        }
    }
}
