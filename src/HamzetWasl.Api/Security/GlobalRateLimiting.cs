using System.Security.Claims;
using System.Threading.RateLimiting;
using HamzetWasl.Infrastructure.Configuration;

namespace HamzetWasl.Api.Security;

/// <summary>
/// Safety net for every endpoint: a token bucket per user (per IP when anonymous), plus a stricter bucket
/// for write requests on chat, help, jobs, directory, shops, SOS, places and admin. Named policies
/// ("auth", "otp", "uploads") still apply on top.
/// </summary>
public static class GlobalRateLimiting
{
    private static readonly string[] WritePrefixes =
    [
        "/api/v1/chat", "/api/v1/help", "/api/v1/conversations", "/api/v1/safety-reports", "/api/v1/jobs",
        "/api/v1/directory", "/api/v1/shops", "/api/v1/sos", "/api/v1/places", "/api/v1/admin", "/api/v1/company"
    ];

    public static bool IsLimitedWrite(HttpContext http) =>
        HttpMethods.IsPost(http.Request.Method) || HttpMethods.IsPut(http.Request.Method)
        || HttpMethods.IsPatch(http.Request.Method) || HttpMethods.IsDelete(http.Request.Method)
            ? WritePrefixes.Any(p => http.Request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase))
            : false;

    public static string PartitionKey(HttpContext http) =>
        http.User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? http.User.FindFirstValue("sub")
        ?? http.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";

    public static PartitionedRateLimiter<HttpContext> Create(RateLimitingOptions limits)
    {
        var overall = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        {
            if (http.Request.Path.StartsWithSegments("/health")) return RateLimitPartition.GetNoLimiter("health");
            return RateLimitPartition.GetTokenBucketLimiter("all:" + PartitionKey(http), _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = limits.GlobalPermitPerMinute,
                TokensPerPeriod = limits.GlobalPermitPerMinute,
                ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        var writes = PartitionedRateLimiter.Create<HttpContext, string>(http =>
        {
            if (!IsLimitedWrite(http)) return RateLimitPartition.GetNoLimiter("no-write");
            return RateLimitPartition.GetTokenBucketLimiter("write:" + PartitionKey(http), _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = limits.WritePermitPerMinute,
                TokensPerPeriod = limits.WritePermitPerMinute,
                ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });

        return PartitionedRateLimiter.CreateChained(overall, writes);
    }
}
