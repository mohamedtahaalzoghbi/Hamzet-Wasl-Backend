using HamzetWasl.Api.Realtime;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class SocketLimitsTests
{
    [Fact]
    public void A_user_gets_at_most_two_sockets_and_a_closed_one_frees_a_slot()
    {
        var limits = new SocketLimits();
        var user = Guid.NewGuid();
        Assert.True(limits.TryOpen(user));
        Assert.True(limits.TryOpen(user));
        Assert.False(limits.TryOpen(user));
        Assert.True(limits.TryOpen(Guid.NewGuid()));
        limits.Close(user);
        Assert.True(limits.TryOpen(user));
    }

    [Fact]
    public void Messages_are_capped_per_minute_and_the_window_slides()
    {
        var limits = new SocketLimits(2, 3);
        var user = Guid.NewGuid();
        var t = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(limits.AllowMessage(user, t));
        Assert.True(limits.AllowMessage(user, t.AddSeconds(1)));
        Assert.True(limits.AllowMessage(user, t.AddSeconds(2)));
        Assert.False(limits.AllowMessage(user, t.AddSeconds(30)));
        Assert.True(limits.AllowMessage(user, t.AddSeconds(61)));
    }

    [Fact]
    public void The_message_size_limit_is_8_KB() => Assert.Equal(8192, SocketLimits.MaxMessageBytes);
}
