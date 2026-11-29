using Microsoft.AspNetCore.Http;

namespace HamzetWasl.Api.Security;

/// <summary>F-14: response headers for an API that serves JSON and files, never pages.</summary>
public static class SecurityHeaders
{
    public const string ApiContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    public const string PermissionsPolicy = "camera=(), microphone=(), geolocation=(), payment=()";

    public static void Apply(PathString path, IHeaderDictionary headers)
    {
        headers["Permissions-Policy"] = PermissionsPolicy;
        // Swagger UI needs its own scripts and styles, so it is left without the strict policy.
        if (!path.StartsWithSegments("/swagger"))
        {
            headers["Content-Security-Policy"] = ApiContentSecurityPolicy;
        }
    }
}
