using CircleShift.Application.Abstractions;
using CircleShift.Domain;
using CircleShift.Domain.Accounts;
using CircleShift.Domain.Availability;
using CircleShift.Domain.Members;
using CircleShift.Domain.Skills;
using CircleShift.Infrastructure.Persistence;
using CircleShift.Infrastructure.Seeding;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CircleShift.Tests.Seeding;

public sealed class DemoDataSeederTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task First_run_adds_catalog_and_demo_members()
    {
        var options = NewDatabase();

        var result = await SeedAsync(options, includeDemoMembers: true);

        Assert.Equal(new SeedResult(SkillCatalog.Entries.Count, DemoMembers.All.Count, RolesAdded: 3, AccountsAdded: 0, AvailabilityAdded: DemoAvailability.All.Count), result);
        await using var db = new CircleShiftDbContext(options);
        Assert.Equal(SkillCatalog.Entries.Count, await db.Skills.CountAsync());
        Assert.Equal(DemoMembers.All.Count, await db.Members.CountAsync());
    }

    [Fact]
    public async Task Running_again_adds_nothing()
    {
        var options = NewDatabase();
        await SeedAsync(options, includeDemoMembers: true);

        var second = await SeedAsync(options, includeDemoMembers: true);

        Assert.Equal(new SeedResult(0, 0, 0, 0, 0), second);
        await using var db = new CircleShiftDbContext(options);
        Assert.Equal(SkillCatalog.Entries.Count, await db.Skills.CountAsync());
    }

    [Fact]
    public async Task Catalog_only_run_skips_demo_members()
    {
        var options = NewDatabase();

        var result = await SeedAsync(options, includeDemoMembers: false);

        Assert.Equal(0, result.MembersAdded);
        await using var db = new CircleShiftDbContext(options);
        Assert.Empty(await db.Members.ToListAsync());
    }

    [Fact]
    public async Task Fills_in_missing_catalog_entries_only()
    {
        var options = NewDatabase();
        await using (var db = new CircleShiftDbContext(options))
        {
            db.Skills.Add(SkillCatalog.Get("gardening"));
            await db.SaveChangesAsync();
        }

        var result = await SeedAsync(options, includeDemoMembers: false);

        Assert.Equal(SkillCatalog.Entries.Count - 1, result.SkillsAdded);
    }

    [Fact]
    public async Task Slug_owned_by_another_id_stops_the_run()
    {
        var options = NewDatabase();
        await using (var db = new CircleShiftDbContext(options))
        {
            db.Skills.Add(Skill.Create(Guid.NewGuid(), "gardening", "Gardening", SkillCategory.Home));
            await db.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAsync<SeedConflictException>(() => SeedAsync(options, includeDemoMembers: true));

        Assert.Contains("gardening", error.Message, StringComparison.Ordinal);
        await using var check = new CircleShiftDbContext(options);
        Assert.Equal(1, await check.Skills.CountAsync());
        Assert.Empty(await check.Members.ToListAsync());
    }

    [Fact]
    public async Task Persona_roles_are_seeded_as_verified_grants()
    {
        var options = NewDatabase();

        await SeedAsync(options, includeDemoMembers: true);

        await using var db = new CircleShiftDbContext(options);
        var grants = await db.RoleGrants.ToListAsync();
        Assert.All(grants, grant => Assert.True(grant.IsEffective));
        Assert.Equal(
            [
                (DemoMembers.All.Single(member => member.Handle == "marisol").Id, CommunityRole.Coordinator),
                (DemoMembers.All.Single(member => member.Handle == "andres").Id, CommunityRole.Moderator),
                (DemoMembers.All.Single(member => member.Handle == "camila").Id, CommunityRole.Admin),
            ],
            grants.OrderBy(grant => grant.Role).Select(grant => (grant.MemberId, grant.Role)).ToList());
    }

    [Fact]
    public async Task Demo_accounts_are_added_only_with_a_password_and_only_once()
    {
        var options = NewDatabase();
        await SeedAsync(options, includeDemoMembers: true);

        var withPassword = await SeedAsync(options, includeDemoMembers: true, "local-demo-password-1");
        var again = await SeedAsync(options, includeDemoMembers: true, "local-demo-password-1");

        Assert.Equal(DemoMembers.All.Count, withPassword.AccountsAdded);
        Assert.Equal(0, again.AccountsAdded);
        await using var db = new CircleShiftDbContext(options);
        var laura = await db.Accounts.SingleAsync(account => account.Email == "laura@demo.circleshift.example");
        Assert.NotEqual(
            PasswordVerificationResult.Failed,
            new PasswordHasher<MemberAccount>().VerifyHashedPassword(laura, laura.PasswordHash, "local-demo-password-1"));
    }

    [Fact]
    public async Task Short_demo_password_is_refused_before_anything_is_written()
    {
        var options = NewDatabase();

        var error = await Assert.ThrowsAsync<DomainException>(() => SeedAsync(options, includeDemoMembers: true, "short"));

        Assert.Equal("account.password_length", error.Code);
        await using var db = new CircleShiftDbContext(options);
        Assert.Empty(await db.Members.ToListAsync());
    }

    [Fact]
    public async Task Demo_availability_is_added_once_and_an_edited_week_is_kept()
    {
        var options = NewDatabase();
        await SeedAsync(options, includeDemoMembers: true);
        var laura = Demo("laura");
        await using (var db = new CircleShiftDbContext(options))
        {
            Assert.Equal(
                DemoAvailability.All.Sum(week => week.Windows.Count),
                await db.AvailabilityWindows.CountAsync());
            Assert.All(
                await db.AvailabilityWindows.Where(window => window.MemberId == laura.Id).ToListAsync(),
                window => Assert.Equal("America/Bogota", window.TimeZoneId));

            // Laura replaces her week with a single window.
            db.AvailabilityWindows.RemoveRange(db.AvailabilityWindows.Where(window => window.MemberId == laura.Id));
            db.AvailabilityWindows.AddRange(AvailabilityWindow.WeeklySet(laura.Id, "America/Bogota", [new WindowTimes(DayOfWeek.Sunday, 600, 660)]));
            await db.SaveChangesAsync();
        }

        var again = await SeedAsync(options, includeDemoMembers: true);

        Assert.Equal(0, again.AvailabilityAdded);
        await using var check = new CircleShiftDbContext(options);
        Assert.Equal(
            [new WindowTimes(DayOfWeek.Sunday, 600, 660)],
            (await check.AvailabilityWindows.Where(window => window.MemberId == laura.Id).ToListAsync()).Select(window => window.Times));
    }

    [Fact]
    public void Demo_weeks_follow_the_rules_and_use_the_members_zones()
    {
        foreach (var week in DemoAvailability.All)
        {
            var member = Demo(week.Handle);
            var windows = AvailabilityWindow.WeeklySet(member.Id, member.TimeZoneId, week.Windows);
            Assert.Equal(week.Windows.Count, windows.Count);
        }
    }

    [Fact]
    public void Laura_and_Tomas_share_Saturdays_that_move_with_the_european_clock_change()
    {
        // Europe moves to summer time on Sunday 28 March 2027; Bogotá keeps UTC-5.
        var laura = Week("laura");
        var tomas = Week("tomas");

        DateTimeOffset[] SharedSaturday(int month, int day)
        {
            var from = new DateTimeOffset(2027, month, day, 0, 0, 0, TimeSpan.Zero);
            var shared = AvailabilityCalendar.Intersect(
                AvailabilityCalendar.Expand(laura, from, from.AddDays(1)),
                AvailabilityCalendar.Expand(tomas, from, from.AddDays(1)));
            return [.. shared.SelectMany(interval => new[] { interval.Start, interval.End })];
        }

        // Winter: Madrid 15:00-18:00 = Bogotá 09:00-12:00, the whole window.
        Assert.Equal(
            [new DateTimeOffset(2027, 3, 20, 14, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 3, 20, 17, 0, 0, TimeSpan.Zero)],
            SharedSaturday(3, 20));

        // Summer: Tomás's 15:00-18:00 is now 13:00-16:00 UTC, so only Madrid 16:00-18:00 (Bogotá 09:00-11:00) is shared.
        Assert.Equal(
            [new DateTimeOffset(2027, 4, 3, 14, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 4, 3, 16, 0, 0, TimeSpan.Zero)],
            SharedSaturday(4, 3));
    }

    private static DemoMember Demo(string handle) => DemoMembers.All.Single(member => member.Handle == handle);

    private static IReadOnlyList<AvailabilityWindow> Week(string handle)
    {
        var member = Demo(handle);
        return AvailabilityWindow.WeeklySet(member.Id, member.TimeZoneId, DemoAvailability.All.Single(week => week.Handle == handle).Windows);
    }

    private static DbContextOptions<CircleShiftDbContext> NewDatabase() =>
        new DbContextOptionsBuilder<CircleShiftDbContext>()
            .UseInMemoryDatabase($"seed-{Guid.NewGuid()}")
            .Options;

    private static async Task<SeedResult> SeedAsync(DbContextOptions<CircleShiftDbContext> options, bool includeDemoMembers, string? demoPassword = null)
    {
        await using var db = new CircleShiftDbContext(options);
        var seeder = new DemoDataSeeder(db, new FixedClock(Now), new PasswordHasher<MemberAccount>(), NullLogger<DemoDataSeeder>.Instance);
        return await seeder.SeedAsync(includeDemoMembers, demoPassword);
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
