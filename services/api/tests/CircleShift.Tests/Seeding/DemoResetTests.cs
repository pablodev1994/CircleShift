using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Accounts;
using CircleShift.Domain.Members;
using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CircleShift.Tests.Seeding;

public sealed class DemoResetTests
{
    private const string Password = "local-demo-password-1";
    private static readonly DateTimeOffset Now = new(2026, 12, 17, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reset_removes_demo_activity_and_restores_the_starting_scenario()
    {
        var options = NewDatabase();
        await ResetAsync(options);
        await using (var db = new CircleShiftDbContext(options))
        {
            // Activity made during a demo: a block between two demo members and an extra role grant.
            db.MemberBlocks.Add(MemberBlock.Create(Demo("laura").Id, Demo("tomas").Id, Now));
            db.RoleGrants.Add(RoleGrant.SystemGranted(Guid.NewGuid(), Demo("priya").Id, CommunityRole.Moderator, Now));
            await db.SaveChangesAsync();
        }

        var result = await ResetAsync(options);

        Assert.Equal(new SeedResult(SkillCatalog.Entries.Count, DemoMembers.All.Count, RolesAdded: 3, AccountsAdded: DemoMembers.All.Count, AvailabilityAdded: DemoAvailability.All.Count), result.Seeded);
        await using var check = new CircleShiftDbContext(options);
        Assert.Empty(await check.MemberBlocks.ToListAsync());
        Assert.Equal(3, await check.RoleGrants.CountAsync());
        Assert.Equal(DemoMembers.All.Select(member => member.Id).Order(), (await check.Members.Select(member => member.Id).ToListAsync()).Order());
        Assert.Equal(DemoMembers.All.Count, await check.Accounts.CountAsync());
    }

    [Fact]
    public async Task Two_resets_give_the_same_rows()
    {
        var options = NewDatabase();
        await ResetAsync(options);
        var first = await SnapshotAsync(options);

        await ResetAsync(options);

        Assert.Equal(first, await SnapshotAsync(options));
    }

    [Fact]
    public async Task A_database_with_other_members_is_left_alone()
    {
        var options = NewDatabase();
        await ResetAsync(options);
        var outsider = Member.Register(Guid.NewGuid(), "Real Person", "Europe/Madrid", confirmedAdult: true, Now);
        await using (var db = new CircleShiftDbContext(options))
        {
            db.Members.Add(outsider);
            await db.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAsync<DomainException>(() => ResetAsync(options));

        Assert.Equal("demo_reset.real_members_present", error.Code);
        await using var check = new CircleShiftDbContext(options);
        Assert.Equal(DemoMembers.All.Count + 1, await check.Members.CountAsync());
    }

    [Theory]
    [InlineData(null, "demo_reset.password_missing")]
    [InlineData("", "demo_reset.password_missing")]
    [InlineData("short", "account.password_length")]
    public async Task A_missing_or_weak_password_is_refused_before_anything_is_deleted(string? password, string code)
    {
        var options = NewDatabase();
        await ResetAsync(options);
        await using (var db = new CircleShiftDbContext(options))
        {
            db.MemberBlocks.Add(MemberBlock.Create(Demo("laura").Id, Demo("tomas").Id, Now));
            await db.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAsync<DomainException>(() => ResetAsync(options, password));

        Assert.Equal(code, error.Code);
        await using var check = new CircleShiftDbContext(options);
        Assert.Single(await check.MemberBlocks.ToListAsync());
    }

    private static DemoMember Demo(string handle) => DemoMembers.All.Single(member => member.Handle == handle);

    private static async Task<string> SnapshotAsync(DbContextOptions<CircleShiftDbContext> options)
    {
        await using var db = new CircleShiftDbContext(options);
        var members = await db.Members.OrderBy(member => member.Id).Select(member => $"{member.Id}:{member.DisplayName}:{member.TimeZoneId}").ToListAsync();
        var grants = await db.RoleGrants.OrderBy(grant => grant.Id).Select(grant => $"{grant.Id}:{grant.MemberId}:{grant.Role}").ToListAsync();
        var accounts = await db.Accounts.OrderBy(account => account.MemberId).Select(account => $"{account.MemberId}:{account.Email}").ToListAsync();
        var windows = await db.AvailabilityWindows.CountAsync();
        var skills = await db.Skills.OrderBy(skill => skill.Id).Select(skill => $"{skill.Id}:{skill.Slug}").ToListAsync();
        return string.Join('\n', [.. members, .. grants, .. accounts, $"windows:{windows}", .. skills]);
    }

    private static DbContextOptions<CircleShiftDbContext> NewDatabase() =>
        new DbContextOptionsBuilder<CircleShiftDbContext>()
            .UseInMemoryDatabase($"reset-{Guid.NewGuid()}")
            .Options;

    private static async Task<DemoResetResult> ResetAsync(DbContextOptions<CircleShiftDbContext> options, string? password = Password)
    {
        await using var db = new CircleShiftDbContext(options);
        var seeder = new DemoDataSeeder(db, new FixedClock(Now), new PasswordHasher<MemberAccount>(), NullLogger<DemoDataSeeder>.Instance);
        return await new DemoReset(db, seeder, NullLogger<DemoReset>.Instance).ResetAsync(password);
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
