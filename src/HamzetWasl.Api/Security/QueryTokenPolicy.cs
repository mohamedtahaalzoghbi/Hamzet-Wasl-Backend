using Microsoft.AspNetCore.Http;

namespace HamzetWasl.Api.Security;

/// <summary>F-17: where a bearer token may travel in the query string (browsers cannot set headers on a WebSocket).</summary>
public static class QueryTokenPolicy
{
    public static bool IsAllowed(PathString path) =>
        path.StartsWithSegments("/hubs/notifications") || path.StartsWithSegments("/ws");
}
