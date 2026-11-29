using Microsoft.AspNetCore.HttpOverrides;

namespace HamzetWasl.Api.Security;

public static class ForwardedHeadersSetup
{
    /// <summary>
    /// The API is reachable only behind the hosting proxy (Render), whose address is not fixed. The default
    /// trusted-proxy list only holds loopback, so the forwarded client address was ignored and every
    /// anonymous caller shared the proxy's IP in the rate limiter. The lists are cleared so the one proxy
    /// hop (ForwardLimit = 1) is trusted and the limiter partitions by the real client address.
    /// </summary>
    public static ForwardedHeadersOptions Create()
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 1
        };
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        return options;
    }
}
