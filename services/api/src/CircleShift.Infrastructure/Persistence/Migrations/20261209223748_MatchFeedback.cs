using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MatchFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "match_feedback",
                columns: table => new
                {
                    member_id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verdict = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    model_version = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    score = table.Column<double>(type: "double precision", nullable: false),
                    rank = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_match_feedback", x => new { x.member_id, x.post_id, x.candidate_post_id });
                    table.CheckConstraint("ck_match_feedback_model_version", "char_length(model_version) > 0");
                    table.CheckConstraint("ck_match_feedback_other_post", "post_id <> candidate_post_id");
                    table.CheckConstraint("ck_match_feedback_rank", "rank >= 1");
                    table.CheckConstraint("ck_match_feedback_reason", "reason IS NULL OR (verdict = 'not_relevant' AND reason IN ('wrong_skill', 'wrong_level', 'times_dont_fit', 'already_in_touch', 'other'))");
                    table.CheckConstraint("ck_match_feedback_score", "score >= 0 AND score <= 1");
                    table.CheckConstraint("ck_match_feedback_verdict", "verdict IN ('helpful', 'not_relevant')");
                    table.ForeignKey(
                        name: "fk_match_feedback_candidate_post",
                        column: x => x.candidate_post_id,
                        principalTable: "posts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_match_feedback_member",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_match_feedback_post",
                        column: x => x.post_id,
                        principalTable: "posts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_match_feedback_candidate_post_id",
                table: "match_feedback",
                column: "candidate_post_id");

            migrationBuilder.CreateIndex(
                name: "ix_match_feedback_post_id",
                table: "match_feedback",
                column: "post_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "match_feedback");
        }
    }
}
