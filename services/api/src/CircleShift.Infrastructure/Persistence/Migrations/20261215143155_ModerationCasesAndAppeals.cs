using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModerationCasesAndAppeals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_posts_status",
                table: "posts");

            migrationBuilder.CreateTable(
                name: "moderation_cases",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    evidence = table.Column<string>(type: "text", nullable: false),
                    policy_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    report_count = table.Column<int>(type: "integer", nullable: false),
                    classifier_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    classifier_model = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_reported_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    disposition = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    decision_reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    decision_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    decided_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_policy_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_moderation_cases", x => x.id);
                    table.CheckConstraint("ck_moderation_cases_classifier_status", "classifier_status IN ('ok', 'unavailable', 'off')");
                    table.CheckConstraint("ck_moderation_cases_decision", "(status = 'open') = (decided_at IS NULL) AND (decided_at IS NULL) = (disposition IS NULL) AND (decided_at IS NULL) = (decided_by_id IS NULL) AND (decided_at IS NULL) = (decision_reason IS NULL) AND (decided_at IS NULL) = (decision_policy_version IS NULL)");
                    table.CheckConstraint("ck_moderation_cases_disposition", "disposition IS NULL OR disposition IN ('no_action', 'warning', 'content_hidden')");
                    table.CheckConstraint("ck_moderation_cases_evidence_length", "char_length(evidence) <= 4000");
                    table.CheckConstraint("ck_moderation_cases_hidden_posts_only", "disposition IS DISTINCT FROM 'content_hidden' OR target_kind = 'post'");
                    table.CheckConstraint("ck_moderation_cases_no_action_reason", "disposition IS NULL OR ((disposition = 'no_action') = (decision_reason = 'no_violation'))");
                    table.CheckConstraint("ck_moderation_cases_not_own_case", "decided_by_id IS NULL OR decided_by_id <> subject_id");
                    table.CheckConstraint("ck_moderation_cases_reason", "decision_reason IS NULL OR decision_reason IN ('no_violation', 'harassment', 'hate_speech', 'sexual_content', 'contact_sharing', 'paid_service', 'spam', 'minor_safety', 'other')");
                    table.CheckConstraint("ck_moderation_cases_report_count", "report_count >= 0");
                    table.CheckConstraint("ck_moderation_cases_status", "status IN ('open', 'decided', 'appealed', 'closed')");
                    table.CheckConstraint("ck_moderation_cases_target_kind", "target_kind IN ('post', 'message', 'profile')");
                    table.ForeignKey(
                        name: "fk_moderation_cases_decided_by",
                        column: x => x.decided_by_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_moderation_cases_subject",
                        column: x => x.subject_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "moderation_appeals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    appellant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    statement = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_moderation_appeals", x => x.id);
                    table.CheckConstraint("ck_moderation_appeals_decision", "(status = 'pending') = (decided_at IS NULL) AND (decided_at IS NULL) = (decided_by_id IS NULL) AND (decided_at IS NULL) = (decision_note IS NULL)");
                    table.CheckConstraint("ck_moderation_appeals_statement", "char_length(statement) BETWEEN 10 AND 1000");
                    table.CheckConstraint("ck_moderation_appeals_status", "status IN ('pending', 'upheld', 'overturned')");
                    table.ForeignKey(
                        name: "fk_moderation_appeals_appellant",
                        column: x => x.appellant_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_moderation_appeals_case",
                        column: x => x.case_id,
                        principalTable: "moderation_cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_moderation_appeals_decided_by",
                        column: x => x.decided_by_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "moderation_reports",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reporter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    policy_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_moderation_reports", x => x.id);
                    table.CheckConstraint("ck_moderation_reports_other_note", "reason <> 'other' OR note IS NOT NULL");
                    table.CheckConstraint("ck_moderation_reports_reason", "reason IN ('harassment', 'hate_speech', 'sexual_content', 'contact_sharing', 'paid_service', 'spam', 'minor_safety', 'other')");
                    table.ForeignKey(
                        name: "fk_moderation_reports_case",
                        column: x => x.case_id,
                        principalTable: "moderation_cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_moderation_reports_reporter",
                        column: x => x.reporter_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "moderation_suggestions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    source = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    label = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    confidence = table.Column<double>(type: "double precision", nullable: true),
                    span_start = table.Column<int>(type: "integer", nullable: false),
                    span_length = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_moderation_suggestions", x => x.id);
                    table.CheckConstraint("ck_moderation_suggestions_confidence", "confidence IS NULL OR (confidence >= 0 AND confidence <= 1)");
                    table.CheckConstraint("ck_moderation_suggestions_label", "label IN ('harassment', 'hate_speech', 'sexual_content', 'contact_sharing', 'paid_service', 'spam', 'minor_safety')");
                    table.CheckConstraint("ck_moderation_suggestions_span", "span_start >= 0 AND span_length > 0");
                    table.ForeignKey(
                        name: "fk_moderation_suggestions_case",
                        column: x => x.case_id,
                        principalTable: "moderation_cases",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_posts_status",
                table: "posts",
                sql: "status IN ('draft', 'published', 'archived', 'hidden')");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_appeals_appellant_id",
                table: "moderation_appeals",
                column: "appellant_id");

            migrationBuilder.CreateIndex(
                name: "IX_moderation_appeals_decided_by_id",
                table: "moderation_appeals",
                column: "decided_by_id");

            migrationBuilder.CreateIndex(
                name: "ux_moderation_appeals_case_id",
                table: "moderation_appeals",
                column: "case_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_moderation_cases_decided_by_id",
                table: "moderation_cases",
                column: "decided_by_id");

            migrationBuilder.CreateIndex(
                name: "ix_moderation_cases_status_opened_at",
                table: "moderation_cases",
                columns: new[] { "status", "opened_at" });

            migrationBuilder.CreateIndex(
                name: "ix_moderation_cases_subject_id",
                table: "moderation_cases",
                column: "subject_id");

            migrationBuilder.CreateIndex(
                name: "ux_moderation_cases_open_target",
                table: "moderation_cases",
                columns: new[] { "target_kind", "target_id" },
                unique: true,
                filter: "status = 'open'");

            migrationBuilder.CreateIndex(
                name: "ix_moderation_reports_reporter_created_at",
                table: "moderation_reports",
                columns: new[] { "reporter_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ux_moderation_reports_case_reporter",
                table: "moderation_reports",
                columns: new[] { "case_id", "reporter_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_moderation_suggestions_case_id",
                table: "moderation_suggestions",
                column: "case_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "moderation_appeals");

            migrationBuilder.DropTable(
                name: "moderation_reports");

            migrationBuilder.DropTable(
                name: "moderation_suggestions");

            migrationBuilder.DropTable(
                name: "moderation_cases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_posts_status",
                table: "posts");

            // Without moderation there is no "hidden" status: hidden posts go back on the board.
            migrationBuilder.Sql("UPDATE posts SET status = 'published', version = version + 1 WHERE status = 'hidden';");

            migrationBuilder.AddCheckConstraint(
                name: "ck_posts_status",
                table: "posts",
                sql: "status IN ('draft', 'published', 'archived')");
        }
    }
}
