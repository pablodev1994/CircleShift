using CircleShift.Domain.Accounts;
using CircleShift.Domain.Availability;
using CircleShift.Domain.Exchanges;
using CircleShift.Domain.Members;
using CircleShift.Domain.Posts;
using CircleShift.Domain.Skills;
using Microsoft.EntityFrameworkCore;

namespace CircleShift.Infrastructure.Persistence;

public sealed class CircleShiftDbContext(DbContextOptions<CircleShiftDbContext> options) : DbContext(options)
{
    public DbSet<Member> Members => Set<Member>();

    public DbSet<Skill> Skills => Set<Skill>();

    public DbSet<MemberAccount> Accounts => Set<MemberAccount>();

    public DbSet<RoleGrant> RoleGrants => Set<RoleGrant>();

    public DbSet<MemberBlock> MemberBlocks => Set<MemberBlock>();

    public DbSet<Post> Posts => Set<Post>();

    public DbSet<AvailabilityWindow> AvailabilityWindows => Set<AvailabilityWindow>();

    public DbSet<Exchange> Exchanges => Set<Exchange>();

    public DbSet<ExchangeEvent> ExchangeEvents => Set<ExchangeEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CircleShiftDbContext).Assembly);
}
