using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SessionsAndCreditLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_exchanges_open_per_post_requester",
                table: "exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events");

            migrationBuilder.CreateTable(
                name: "exchange_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    exchange_id = table.Column<Guid>(type: "uuid", nullable: false),
                    provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                    learner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    minutes = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    scheduled_by_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_exchange_sessions", x => x.id);
                    table.CheckConstraint("ck_exchange_sessions_cancelled_at", "(status = 'cancelled') = (cancelled_at IS NOT NULL)");
                    table.CheckConstraint("ck_exchange_sessions_completed_at", "(status = 'completed') = (completed_at IS NOT NULL)");
                    table.CheckConstraint("ck_exchange_sessions_length", "end_at = start_at + make_interval(mins => minutes)");
                    table.CheckConstraint("ck_exchange_sessions_minutes", "minutes BETWEEN 15 AND 180");
                    table.CheckConstraint("ck_exchange_sessions_not_self", "provider_id <> learner_id");
                    table.CheckConstraint("ck_exchange_sessions_revision", "revision >= 1");
                    table.CheckConstraint("ck_exchange_sessions_scheduled_by", "scheduled_by_id = provider_id OR scheduled_by_id = learner_id");
                    table.CheckConstraint("ck_exchange_sessions_status", "status IN ('scheduled', 'completed', 'cancelled')");
                    table.ForeignKey(
                        name: "fk_exchange_sessions_exchange",
                        column: x => x.exchange_id,
                        principalTable: "exchanges",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_exchange_sessions_learner",
                        column: x => x.learner_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_exchange_sessions_provider",
                        column: x => x.provider_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "completion_confirmations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_completion_confirmations", x => x.id);
                    table.ForeignKey(
                        name: "fk_completion_confirmations_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_completion_confirmations_session",
                        column: x => x.session_id,
                        principalTable: "exchange_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "credit_journals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    grantee_id = table.Column<Guid>(type: "uuid", nullable: true),
                    memo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_credit_journals", x => x.id);
                    table.CheckConstraint("ck_credit_journals_kind", "kind IN ('bootstrap_grant', 'session_settlement')");
                    table.CheckConstraint("ck_credit_journals_memo_length", "char_length(memo) BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_credit_journals_subject", "(kind = 'session_settlement' AND session_id IS NOT NULL AND grantee_id IS NULL) OR (kind = 'bootstrap_grant' AND grantee_id IS NOT NULL AND session_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_credit_journals_grantee",
                        column: x => x.grantee_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_credit_journals_session",
                        column: x => x.session_id,
                        principalTable: "exchange_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "session_bookings",
                columns: table => new
                {
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_session_bookings", x => new { x.session_id, x.member_id });
                    table.CheckConstraint("ck_session_bookings_period", "end_at > start_at");
                    table.ForeignKey(
                        name: "fk_session_bookings_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_session_bookings_session",
                        column: x => x.session_id,
                        principalTable: "exchange_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "credit_entries",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    journal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    member_id = table.Column<Guid>(type: "uuid", nullable: true),
                    posting_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    delta_minutes = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_credit_entries", x => x.id);
                    table.CheckConstraint("ck_credit_entries_member", "(posting_type = 'issue') = (member_id IS NULL)");
                    table.CheckConstraint("ck_credit_entries_posting_type", "posting_type IN ('issue', 'grant', 'spend', 'earn')");
                    table.CheckConstraint("ck_credit_entries_sign", "(posting_type IN ('issue', 'spend') AND delta_minutes < 0) OR (posting_type IN ('grant', 'earn') AND delta_minutes > 0)");
                    table.ForeignKey(
                        name: "fk_credit_entries_journal",
                        column: x => x.journal_id,
                        principalTable: "credit_journals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_credit_entries_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ux_exchanges_open_per_post_requester",
                table: "exchanges",
                columns: new[] { "post_id", "requester_id" },
                unique: true,
                filter: "status IN ('proposed', 'accepted', 'scheduled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges",
                sql: "status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events",
                sql: "from_status IS NULL OR from_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events",
                sql: "to_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled')");

            migrationBuilder.CreateIndex(
                name: "IX_completion_confirmations_member_id",
                table: "completion_confirmations",
                column: "member_id");

            migrationBuilder.CreateIndex(
                name: "ux_completion_confirmations_session_member",
                table: "completion_confirmations",
                columns: new[] { "session_id", "member_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_credit_entries_member",
                table: "credit_entries",
                column: "member_id",
                filter: "member_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_credit_entries_journal_posting_type",
                table: "credit_entries",
                columns: new[] { "journal_id", "posting_type" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_credit_journals_grantee",
                table: "credit_journals",
                column: "grantee_id",
                unique: true,
                filter: "grantee_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_credit_journals_session",
                table: "credit_journals",
                column: "session_id",
                unique: true,
                filter: "session_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_exchange_sessions_learner_start",
                table: "exchange_sessions",
                columns: new[] { "learner_id", "start_at" });

            migrationBuilder.CreateIndex(
                name: "ix_exchange_sessions_provider_start",
                table: "exchange_sessions",
                columns: new[] { "provider_id", "start_at" });

            migrationBuilder.CreateIndex(
                name: "ux_exchange_sessions_live_per_exchange",
                table: "exchange_sessions",
                column: "exchange_id",
                unique: true,
                filter: "status <> 'cancelled'");

            migrationBuilder.CreateIndex(
                name: "ix_session_bookings_active_member_start",
                table: "session_bookings",
                columns: new[] { "member_id", "start_at" },
                filter: "released_at IS NULL");

            // A member's unreleased bookings never overlap (half-open periods, so back-to-back sessions are fine).
            migrationBuilder.Sql("""
                CREATE EXTENSION IF NOT EXISTS btree_gist;

                ALTER TABLE session_bookings
                    ADD CONSTRAINT ex_session_bookings_no_overlap
                    EXCLUDE USING gist (member_id WITH =, tstzrange(start_at, end_at, '[)') WITH &&)
                    WHERE (released_at IS NULL);
                """);

            // Bookings belong to one of the session's participants and copy its times; later only the release can be set.
            migrationBuilder.Sql("""
                CREATE FUNCTION session_bookings_match_session() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        IF NEW.session_id <> OLD.session_id OR NEW.member_id <> OLD.member_id
                            OR NEW.start_at <> OLD.start_at OR NEW.end_at <> OLD.end_at
                            OR OLD.released_at IS NOT NULL THEN
                            RAISE EXCEPTION 'session_bookings rows can only be released, once'
                                USING ERRCODE = 'restrict_violation';
                        END IF;
                        RETURN NEW;
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM exchange_sessions s
                        WHERE s.id = NEW.session_id
                          AND NEW.member_id IN (s.provider_id, s.learner_id)
                          AND s.start_at = NEW.start_at
                          AND s.end_at = NEW.end_at) THEN
                        RAISE EXCEPTION 'a booking must match its session and one of its participants'
                            USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER trg_session_bookings_match_session
                    BEFORE INSERT OR UPDATE ON session_bookings
                    FOR EACH ROW EXECUTE FUNCTION session_bookings_match_session();
                """);

            // Only the two participants confirm, and a confirmation is never changed.
            migrationBuilder.Sql("""
                CREATE FUNCTION completion_confirmations_guard() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'UPDATE' THEN
                        RAISE EXCEPTION 'completion_confirmations rows cannot be changed'
                            USING ERRCODE = 'restrict_violation';
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM exchange_sessions s
                        WHERE s.id = NEW.session_id AND NEW.member_id IN (s.provider_id, s.learner_id)) THEN
                        RAISE EXCEPTION 'only a session participant can confirm it'
                            USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END;
                $$;

                CREATE TRIGGER trg_completion_confirmations_guard
                    BEFORE INSERT OR UPDATE ON completion_confirmations
                    FOR EACH ROW EXECUTE FUNCTION completion_confirmations_guard();
                """);

            // The ledger is append-only: journals and entries are never updated or deleted.
            migrationBuilder.Sql("""
                CREATE FUNCTION credit_ledger_reject_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION '% rows cannot be changed or deleted', TG_TABLE_NAME
                        USING ERRCODE = 'restrict_violation';
                END;
                $$;

                CREATE TRIGGER trg_credit_journals_append_only
                    BEFORE UPDATE OR DELETE ON credit_journals
                    FOR EACH ROW EXECUTE FUNCTION credit_ledger_reject_change();

                CREATE TRIGGER trg_credit_entries_append_only
                    BEFORE UPDATE OR DELETE ON credit_entries
                    FOR EACH ROW EXECUTE FUNCTION credit_ledger_reject_change();
                """);

            // Checked at commit, once all of a journal's entries are in: at least two entries adding up to zero;
            // a settlement moves exactly the completed session's minutes from the learner to the provider;
            // a bootstrap grant credits its grantee.
            migrationBuilder.Sql("""
                CREATE FUNCTION credit_journal_check(journal uuid) RETURNS void
                LANGUAGE plpgsql AS $$
                DECLARE
                    j credit_journals%ROWTYPE;
                    entry_count integer;
                    total bigint;
                BEGIN
                    SELECT * INTO j FROM credit_journals WHERE id = journal;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'credit entry without journal %', journal USING ERRCODE = 'foreign_key_violation';
                    END IF;

                    SELECT count(*), coalesce(sum(delta_minutes), 0) INTO entry_count, total
                    FROM credit_entries WHERE journal_id = journal;
                    IF entry_count < 2 OR total <> 0 THEN
                        RAISE EXCEPTION 'credit journal % is not balanced (% entries, total %)', journal, entry_count, total
                            USING ERRCODE = 'check_violation';
                    END IF;

                    IF j.kind = 'session_settlement' THEN
                        IF entry_count <> 2 OR NOT EXISTS (
                            SELECT 1 FROM exchange_sessions s
                            WHERE s.id = j.session_id
                              AND s.status = 'completed'
                              AND EXISTS (SELECT 1 FROM credit_entries e WHERE e.journal_id = journal
                                          AND e.posting_type = 'spend' AND e.member_id = s.learner_id AND e.delta_minutes = -s.minutes)
                              AND EXISTS (SELECT 1 FROM credit_entries e WHERE e.journal_id = journal
                                          AND e.posting_type = 'earn' AND e.member_id = s.provider_id AND e.delta_minutes = s.minutes)) THEN
                            RAISE EXCEPTION 'settlement % does not match its completed session', journal
                                USING ERRCODE = 'check_violation';
                        END IF;
                    ELSIF j.kind = 'bootstrap_grant' THEN
                        IF entry_count <> 2 OR NOT EXISTS (
                            SELECT 1 FROM credit_entries e WHERE e.journal_id = journal
                              AND e.posting_type = 'grant' AND e.member_id = j.grantee_id) THEN
                            RAISE EXCEPTION 'bootstrap grant % must credit its grantee', journal
                                USING ERRCODE = 'check_violation';
                        END IF;
                    END IF;
                END;
                $$;

                CREATE FUNCTION credit_journals_check_balanced() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM credit_journal_check(NEW.id);
                    RETURN NULL;
                END;
                $$;

                CREATE FUNCTION credit_entries_check_balanced() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    PERFORM credit_journal_check(NEW.journal_id);
                    RETURN NULL;
                END;
                $$;

                CREATE CONSTRAINT TRIGGER trg_credit_journals_balanced
                    AFTER INSERT ON credit_journals
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION credit_journals_check_balanced();

                CREATE CONSTRAINT TRIGGER trg_credit_entries_balanced
                    AFTER INSERT ON credit_entries
                    DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION credit_entries_check_balanced();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The old status checks have no 'scheduled' and the audit trail is append-only, so refuse
            // rather than drop booked sessions or their history.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM exchange_events WHERE to_status = 'scheduled') THEN
                        RAISE EXCEPTION 'exchanges have been scheduled; SessionsAndCreditLedger cannot be reverted on this database';
                    END IF;
                END;
                $$;
                """);

            migrationBuilder.DropTable(
                name: "completion_confirmations");

            migrationBuilder.DropTable(
                name: "credit_entries");

            migrationBuilder.DropTable(
                name: "session_bookings");

            migrationBuilder.DropTable(
                name: "credit_journals");

            migrationBuilder.DropTable(
                name: "exchange_sessions");

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS credit_journals_check_balanced();
                DROP FUNCTION IF EXISTS credit_entries_check_balanced();
                DROP FUNCTION IF EXISTS credit_journal_check(uuid);
                DROP FUNCTION IF EXISTS credit_ledger_reject_change();
                DROP FUNCTION IF EXISTS completion_confirmations_guard();
                DROP FUNCTION IF EXISTS session_bookings_match_session();
                """);

            migrationBuilder.DropIndex(
                name: "ux_exchanges_open_per_post_requester",
                table: "exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events");

            migrationBuilder.CreateIndex(
                name: "ux_exchanges_open_per_post_requester",
                table: "exchanges",
                columns: new[] { "post_id", "requester_id" },
                unique: true,
                filter: "status IN ('proposed', 'accepted')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges",
                sql: "status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events",
                sql: "from_status IS NULL OR from_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events",
                sql: "to_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled')");
        }
    }
}
