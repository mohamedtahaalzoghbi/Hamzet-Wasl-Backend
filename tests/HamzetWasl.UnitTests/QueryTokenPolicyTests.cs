using HamzetWasl.Api.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HamzetWasl.UnitTests;

public class QueryTokenPolicyTests
{
    [Theory]
    [InlineData("/hubs/notifications", true)]
    [InlineData("/hubs/notifications/negotiate", true)]
    [InlineData("/ws/conversations/3f2504e0-4f89-11d3-9a0c-0305e82c3301", true)]
    [InlineData("/api/v1/auth/me", false)]
    [InlineData("/api/v1/admin/users", false)]
    [InlineData("/", false)]
    public void Query_token_is_allowed_only_on_the_realtime_endpoints(string path, bool expected) =>
        Assert.Equal(expected, QueryTokenPolicy.IsAllowed(new PathString(path)));
}
