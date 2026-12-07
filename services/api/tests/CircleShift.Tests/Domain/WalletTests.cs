using CircleShift.Domain;
using CircleShift.Domain.Credits;

namespace CircleShift.Tests.Domain;

public sealed class WalletTests
{
    [Theory]
    [InlineData(120, 0, 60)]
    [InlineData(120, 60, 60)]
    [InlineData(60, 0, 60)]
    public void Bookings_the_free_credits_cover_are_allowed(int balance, int held, int minutes) =>
        Wallet.RequireAffordable(balance, held, minutes);

    [Theory]
    [InlineData(0, 0, 15)]
    [InlineData(120, 120, 60)]
    [InlineData(120, 90, 45)]
    [InlineData(59, 0, 60)]
    public void Bookings_beyond_the_free_credits_are_refused_without_showing_the_balance(int balance, int held, int minutes)
    {
        var error = Assert.Throws<DomainException>(() => Wallet.RequireAffordable(balance, held, minutes));
        Assert.Equal("credits.insufficient", error.Code);
        // Either participant may book, so the message must not reveal the learner's numbers.
        Assert.DoesNotContain(balance.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Available_is_balance_minus_held_and_the_grant_fits_the_bootstrap_limit()
    {
        Assert.Equal(30, Wallet.Available(90, 60));
        Assert.InRange(Wallet.BootstrapMinutes, 1, CreditJournal.BootstrapMaxMinutes);
    }
}
