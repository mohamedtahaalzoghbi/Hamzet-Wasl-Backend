using System.Security.Claims;
using HamzetWasl.Api.Security;
using HamzetWasl.Infrastructure.Configuration;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HamzetWasl.UnitTests;

public sealed class GlobalRateLimitingTests
{
    private static DefaultHttpContext Ctx(string method, string path, Guid? user = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.Path = path;
        if (user is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.Value.ToString())], "t"));
        return http;
    }

    [Fact]
    public void Write_paths_are_detected_and_reads_are_not()
    {
        Assert.True(GlobalRateLimiting.IsLimitedWrite(Ctx("POST", "/api/v1/chat/messages")));
        Assert.True(GlobalRateLimiting.IsLimitedWrite(Ctx("PATCH", "/api/v1/admin/safety-reports/x/resolve")));
        Assert.False(GlobalRateLimiting.IsLimitedWrite(Ctx("GET", "/api/v1/jobs")));
        Assert.False(GlobalRateLimiting.IsLimitedWrite(Ctx("POST", "/api/v1/auth/login")));
    }

    [Fact]
    public void The_global_bucket_limits_each_user_separately_and_skips_health()
    {
        using var limiter = GlobalRateLimiting.Create(new RateLimitingOptions { GlobalPermitPerMinute = 3, WritePermitPerMinute = 2 });
        var a = Guid.NewGuid();
        for (var i = 0; i < 3; i++) Assert.True(limiter.AttemptAcquire(Ctx("GET", "/api/v1/jobs", a)).IsAcquired);
        Assert.False(limiter.AttemptAcquire(Ctx("GET", "/api/v1/jobs", a)).IsAcquired);
        Assert.True(limiter.AttemptAcquire(Ctx("GET", "/api/v1/jobs", Guid.NewGuid())).IsAcquired);
        for (var i = 0; i < 10; i++) Assert.True(limiter.AttemptAcquire(Ctx("GET", "/health")).IsAcquired);
    }

    [Fact]
    public void Writes_have_their_own_stricter_bucket()
    {
        using var limiter = GlobalRateLimiting.Create(new RateLimitingOptions { GlobalPermitPerMinute = 50, WritePermitPerMinute = 2 });
        var u = Guid.NewGuid();
        Assert.True(limiter.AttemptAcquire(Ctx("POST", "/api/v1/jobs", u)).IsAcquired);
        Assert.True(limiter.AttemptAcquire(Ctx("POST", "/api/v1/jobs", u)).IsAcquired);
        Assert.False(limiter.AttemptAcquire(Ctx("POST", "/api/v1/jobs", u)).IsAcquired);
        Assert.True(limiter.AttemptAcquire(Ctx("GET", "/api/v1/jobs", u)).IsAcquired);
    }
}
