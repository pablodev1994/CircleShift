using CircleShift.Domain;
using CircleShift.Domain.Accounts;
using CircleShift.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CircleShift.Infrastructure.Seeding;

/// <summary>
/// Puts a demo database back to the deterministic starting scenario: every
/// table emptied, then the skill catalog, the fictional demo members, their
/// persona roles, weekly availabilities and sign-in accounts seeded again.
/// Every refusal happens before anything is deleted, and a database that
/// holds any member who is not one of the fixed demo members is never reset.
/// </summary>
public sealed class DemoReset(CircleShiftDbContext db, DemoDataSeeder seeder, ILogger<DemoReset> logger)
{
    public async Task<DemoResetResult> ResetAsync(string? demoPassword, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(demoPassword))
        {
            throw new DomainException("demo_reset.password_missing", "Set CIRCLESHIFT_DEMO_PASSWORD so the demo members can sign in after the reset.");
        }

        MemberAccount.RequireAcceptablePassword(demoPassword);

        var demoIds = DemoMembers.All.Select(member => member.Id).ToList();
        var otherMembers = await db.Members.AsNoTracking().CountAsync(member => !demoIds.Contains(member.Id), cancellationToken);
        if (otherMembers > 0)
        {
            throw new DomainException("demo_reset.real_members_present", "The database holds members who are not demo members; it is not a demo database.");
        }

        var tables = await EmptyAllTablesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        var seeded = await seeder.SeedAsync(includeDemoMembers: true, demoPassword, cancellationToken);

        logger.LogInformation("Demo reset: {Tables} tables emptied, {Members} demo members and {Accounts} accounts seeded", tables, seeded.MembersAdded, seeded.AccountsAdded);
        return new DemoResetResult(tables, seeded);
    }

    private async Task<int> EmptyAllTablesAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            // The in-memory provider used by tests has no TRUNCATE; recreating the store is the same outcome.
            await db.Database.EnsureDeletedAsync(cancellationToken);
            await db.Database.EnsureCreatedAsync(cancellationToken);
            return db.Model.GetEntityTypes().Count(type => type.GetTableName() is not null);
        }

        // One TRUNCATE over every mapped table: append-only row triggers don't fire for it, and the
        // migration history table is not mapped, so the schema version stays as it is.
        var tables = db.Model.GetEntityTypes()
            .Where(type => type.GetTableName() is not null && type.GetViewName() is null)
            .Select(type => $"\"{type.GetSchema() ?? "public"}\".\"{type.GetTableName()}\"")
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Deferred constraint checks still pending in this transaction would make TRUNCATE fail.
        await db.Database.ExecuteSqlRawAsync("SET CONSTRAINTS ALL IMMEDIATE", cancellationToken);
#pragma warning disable EF1002 // table names come from the EF model, not from input
        await db.Database.ExecuteSqlRawAsync($"TRUNCATE TABLE {string.Join(", ", tables)} RESTART IDENTITY CASCADE", cancellationToken);
#pragma warning restore EF1002
        await transaction.CommitAsync(cancellationToken);
        return tables.Count;
    }
}

public sealed record DemoResetResult(int TablesEmptied, SeedResult Seeded);
