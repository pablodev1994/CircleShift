using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CircleShift.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompletedExchanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges",
                sql: "status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled', 'completed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events",
                sql: "from_status IS NULL OR from_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled', 'completed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events",
                sql: "to_status IN ('proposed', 'accepted', 'declined', 'expired', 'cancelled', 'scheduled', 'completed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Completed exchanges have settled credits behind them; they cannot be squeezed back into the older statuses.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM exchanges WHERE status = 'completed') THEN
                        RAISE EXCEPTION 'exchanges have been completed; CompletedExchanges cannot be reverted on this database';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchanges_status",
                table: "exchanges");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_from_status",
                table: "exchange_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_exchange_events_to_status",
                table: "exchange_events");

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
        }
    }
}
