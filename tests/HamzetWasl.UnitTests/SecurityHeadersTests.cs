using HamzetWasl.Api.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HamzetWasl.UnitTests;

public class SecurityHeadersTests
{
    [Fact]
    public void Api_responses_get_a_strict_csp_and_a_permissions_policy()
    {
        var headers = new HeaderDictionary();
        SecurityHeaders.Apply(new PathString("/api/v1/auth/me"), headers);
        Assert.Equal(SecurityHeaders.ApiContentSecurityPolicy, headers["Content-Security-Policy"]);
        Assert.Equal(SecurityHeaders.PermissionsPolicy, headers["Permissions-Policy"]);
    }

    [Fact]
    public void Swagger_pages_do_not_get_the_strict_csp()
    {
        var headers = new HeaderDictionary();
        SecurityHeaders.Apply(new PathString("/swagger/index.html"), headers);
        Assert.False(headers.ContainsKey("Content-Security-Policy"));
        Assert.True(headers.ContainsKey("Permissions-Policy"));
    }
}
