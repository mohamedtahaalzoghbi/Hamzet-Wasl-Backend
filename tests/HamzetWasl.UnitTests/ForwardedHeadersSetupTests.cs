using HamzetWasl.Api.Security;
using Microsoft.AspNetCore.HttpOverrides;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class ForwardedHeadersSetupTests
{
    [Fact]
    public void The_proxy_lists_are_cleared_and_one_hop_is_trusted()
    {
        var options = ForwardedHeadersSetup.Create();

        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
        Assert.Equal(1, options.ForwardLimit);
        Assert.True(options.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedFor));
        Assert.True(options.ForwardedHeaders.HasFlag(ForwardedHeaders.XForwardedProto));
    }
}

public sealed class FixedOtpGuardTests
{
    [Fact]
    public void No_fixed_code_is_always_fine() => Assert.False(HamzetWasl.Api.Security.FixedOtpGuard.Check(null, false, true));

    [Fact]
    public void Fixed_code_in_production_without_the_flag_fails_startup()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => HamzetWasl.Api.Security.FixedOtpGuard.Check("000000", false, true));
        Assert.Contains("AllowFixedCodeInProduction", ex.Message);
        Assert.DoesNotContain("000000", ex.Message);
    }

    [Fact]
    public void Fixed_code_with_the_flag_or_outside_production_is_allowed_and_reported_active()
    {
        Assert.True(HamzetWasl.Api.Security.FixedOtpGuard.Check("000000", true, true));
        Assert.True(HamzetWasl.Api.Security.FixedOtpGuard.Check("000000", false, false));
    }
}
