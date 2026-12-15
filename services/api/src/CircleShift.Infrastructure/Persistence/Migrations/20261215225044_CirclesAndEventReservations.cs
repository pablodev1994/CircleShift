using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CirclesAndEventReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "circles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    organizer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    name_key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    topic = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_circles", x => x.id);
                    table.CheckConstraint("ck_circles_description", "char_length(description) <= 1000");
                    table.CheckConstraint("ck_circles_name", "char_length(name) BETWEEN 3 AND 80 AND name = btrim(name)");
                    table.CheckConstraint("ck_circles_name_key", "name_key = lower(name)");
                    table.ForeignKey(
                        name: "fk_circles_organizer",
                        column: x => x.organizer_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "circle_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    circle_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    capacity = table.Column<int>(type: "integer", nullable: false),
                    reserved_count = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_circle_events", x => x.id);
                    table.CheckConstraint("ck_circle_events_cancelled_at", "(status = 'cancelled') = (cancelled_at IS NOT NULL)");
                    table.CheckConstraint("ck_circle_events_capacity", "capacity BETWEEN 2 AND 50");
                    table.CheckConstraint("ck_circle_events_length", "end_at - start_at BETWEEN make_interval(mins => 30) AND make_interval(mins => 240)");
                    table.CheckConstraint("ck_circle_events_reserved", "reserved_count BETWEEN 0 AND capacity");
                    table.CheckConstraint("ck_circle_events_status", "status IN ('scheduled', 'cancelled')");
                    table.CheckConstraint("ck_circle_events_title", "char_length(title) BETWEEN 3 AND 80");
                    table.CheckConstraint("ck_circle_events_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_circle_events_circle",
                        column: x => x.circle_id,
                        principalTable: "circles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_circle_events_created_by",
                        column: x => x.created_by_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "circle_memberships",
                columns: table => new
                {
                    circle_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    joined_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    left_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_circle_memberships", x => new { x.circle_id, x.member_id });
                    table.CheckConstraint("ck_circle_memberships_left_at", "left_at IS NULL OR left_at >= joined_at");
                    table.CheckConstraint("ck_circle_memberships_role", "role IN ('organizer', 'member')");
                    table.ForeignKey(
                        name: "fk_circle_memberships_circle",
                        column: x => x.circle_id,
                        principalTable: "circles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_circle_memberships_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "event_reservations",
                columns: table => new
                {
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reserved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_event_reservations", x => new { x.event_id, x.member_id });
                    table.CheckConstraint("ck_event_reservations_cancelled_at", "cancelled_at IS NULL OR cancelled_at >= reserved_at");
                    table.ForeignKey(
                        name: "fk_event_reservations_event",
                        column: x => x.event_id,
                        principalTable: "circle_events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_event_reservations_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_circle_events_circle_start",
                table: "circle_events",
                columns: new[] { "circle_id", "start_at" });

            migrationBuilder.CreateIndex(
                name: "IX_circle_events_created_by_id",
                table: "circle_events",
                column: "created_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_circle_events_start",
                table: "circle_events",
                column: "start_at");

            migrationBuilder.CreateIndex(
                name: "ix_circle_memberships_member",
                table: "circle_memberships",
                columns: new[] { "member_id", "circle_id" });

            migrationBuilder.CreateIndex(
                name: "ix_circles_organizer",
                table: "circles",
                column: "organizer_id");

            migrationBuilder.CreateIndex(
                name: "ux_circles_name_key",
                table: "circles",
                column: "name_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_event_reservations_member",
                table: "event_reservations",
                columns: new[] { "member_id", "event_id" });

            migrationBuilder.CreateIndex(
                name: "ix_event_reservations_reserved_at",
                table: "event_reservations",
                column: "reserved_at");

            // The organizer row belongs to the circle's organizer and stays active; nobody else is an organizer.
            migrationBuilder.Sql("""
                CREATE FUNCTION circle_memberships_guard() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' AND (NEW.circle_id <> OLD.circle_id OR NEW.member_id <> OLD.member_id OR NEW.role <> OLD.role) THEN
                        RAISE EXCEPTION 'a circle membership keeps its circle, member and role'
                            USING ERRCODE = 'restrict_violation';
                    END IF;

                    IF (NEW.role = 'organizer') IS DISTINCT FROM EXISTS (
                        SELECT 1 FROM circles c WHERE c.id = NEW.circle_id AND c.organizer_id = NEW.member_id) THEN
                        RAISE EXCEPTION 'only the circle''s organizer has the organizer role'
                            USING ERRCODE = 'check_violation';
                    END IF;

                    IF NEW.role = 'organizer' AND NEW.left_at IS NOT NULL THEN
                        RAISE EXCEPTION 'the organizer cannot leave their circle'
                            USING ERRCODE = 'check_violation';
                    END IF;

                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER trg_circle_memberships_guard
                    BEFORE INSERT OR UPDATE ON circle_memberships
                    FOR EACH ROW EXECUTE FUNCTION circle_memberships_guard();
                """);

            // Only active members of the event's circle take a seat, and only at a scheduled event.
            migrationBuilder.Sql("""
                CREATE FUNCTION event_reservations_guard() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' AND (NEW.event_id <> OLD.event_id OR NEW.member_id <> OLD.member_id) THEN
                        RAISE EXCEPTION 'a reservation keeps its event and member'
                            USING ERRCODE = 'restrict_violation';
                    END IF;

                    IF NEW.cancelled_at IS NULL AND (TG_OP = 'INSERT' OR OLD.cancelled_at IS NOT NULL) AND NOT EXISTS (
                        SELECT 1
                        FROM circle_events e
                        JOIN circle_memberships m ON m.circle_id = e.circle_id
                        WHERE e.id = NEW.event_id AND e.status = 'scheduled'
                            AND m.member_id = NEW.member_id AND m.left_at IS NULL) THEN
                        RAISE EXCEPTION 'only active circle members reserve seats at scheduled events'
                            USING ERRCODE = 'check_violation';
                    END IF;

                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER trg_event_reservations_guard
                    BEFORE INSERT OR UPDATE ON event_reservations
                    FOR EACH ROW EXECUTE FUNCTION event_reservations_guard();
                """);

            // At commit, an event's reserved_count equals its active reservations; with
            // ck_circle_events_reserved this keeps every event within its capacity.
            migrationBuilder.Sql("""
                CREATE FUNCTION circle_events_check_seats() RETURNS trigger
                LANGUAGE plpgsql AS $$
                DECLARE
                    target uuid;
                    expected integer;
                    actual integer;
                BEGIN
                    IF TG_TABLE_NAME = 'circle_events' THEN
                        target := NEW.id;
                    ELSE
                        target := NEW.event_id;
                    END IF;

                    SELECT reserved_count INTO expected FROM circle_events WHERE id = target;
                    SELECT count(*) INTO actual FROM event_reservations WHERE event_id = target AND cancelled_at IS NULL;
                    IF expected IS DISTINCT FROM actual THEN
                        RAISE EXCEPTION 'event % counts % seats but has % active reservations', target, expected, actual
                            USING ERRCODE = 'check_violation';
                    END IF;

                    RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER trg_circle_events_seats
                    AFTER INSERT OR UPDATE ON circle_events
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION circle_events_check_seats();

                CREATE CONSTRAINT TRIGGER trg_event_reservations_seats
                    AFTER INSERT OR UPDATE ON event_reservations
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION circle_events_check_seats();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_event_reservations_seats ON event_reservations;
                DROP TRIGGER trg_circle_events_seats ON circle_events;
                DROP TRIGGER trg_event_reservations_guard ON event_reservations;
                DROP TRIGGER trg_circle_memberships_guard ON circle_memberships;
                DROP FUNCTION circle_events_check_seats();
                DROP FUNCTION event_reservations_guard();
                DROP FUNCTION circle_memberships_guard();
                """);

            migrationBuilder.DropTable(
                name: "circle_memberships");

            migrationBuilder.DropTable(
                name: "event_reservations");

            migrationBuilder.DropTable(
                name: "circle_events");

            migrationBuilder.DropTable(
                name: "circles");
        }
    }
}
