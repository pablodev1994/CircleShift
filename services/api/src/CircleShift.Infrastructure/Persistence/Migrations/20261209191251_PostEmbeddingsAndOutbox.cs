using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PostEmbeddingsAndOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "embedding_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_embedding_jobs", x => x.id);
                    table.CheckConstraint("ck_embedding_jobs_attempts", "attempts >= 0");
                    table.CheckConstraint("ck_embedding_jobs_completed_at", "(status = 'pending') = (completed_at IS NULL)");
                    table.CheckConstraint("ck_embedding_jobs_content_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_embedding_jobs_failed_error", "status <> 'failed' OR last_error IS NOT NULL");
                    table.CheckConstraint("ck_embedding_jobs_status", "status IN ('pending', 'done', 'skipped', 'failed')");
                    table.ForeignKey(
                        name: "fk_embedding_jobs_post",
                        column: x => x.post_id,
                        principalTable: "posts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "post_embeddings",
                columns: table => new
                {
                    post_id = table.Column<Guid>(type: "uuid", nullable: false),
                    model_version = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    vector = table.Column<float[]>(type: "real[]", nullable: false),
                    embedded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_post_embeddings", x => new { x.post_id, x.model_version });
                    table.CheckConstraint("ck_post_embeddings_content_hash", "content_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_post_embeddings_dimensions", "cardinality(vector) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_post_embeddings_model_version", "char_length(model_version) > 0");
                    table.ForeignKey(
                        name: "fk_post_embeddings_post",
                        column: x => x.post_id,
                        principalTable: "posts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_embedding_jobs_pending_due",
                table: "embedding_jobs",
                columns: new[] { "next_attempt_at", "id" },
                filter: "status = 'pending'");

            migrationBuilder.CreateIndex(
                name: "ux_embedding_jobs_pending_post_hash",
                table: "embedding_jobs",
                columns: new[] { "post_id", "content_hash" },
                unique: true,
                filter: "status = 'pending'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "embedding_jobs");

            migrationBuilder.DropTable(
                name: "post_embeddings");
        }
    }
}
