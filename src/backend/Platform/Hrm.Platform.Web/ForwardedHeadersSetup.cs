using Microsoft.AspNetCore.HttpOverrides;

namespace Hrm.Platform.Web;

public static class ForwardedHeadersSetup
{
    /// <summary>
    /// X-Forwarded-For/Proto. Довірені проксі й мережі — з секції ForwardedHeaders (KnownProxies, KnownNetworks у CIDR);
    /// типові довірені значення очищаються лише коли секцію задано.
    /// </summary>
    public static IServiceCollection AddHrmForwardedHeaders(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("ForwardedHeaders");
        var proxies = section.GetSection("KnownProxies").Get<string[]>() ?? [];
        var networks = section.GetSection("KnownNetworks").Get<string[]>() ?? [];
        services.Configure<ForwardedHeadersOptions>(o =>
        {
            o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            if (proxies.Length == 0 && networks.Length == 0) return;
            o.KnownIPNetworks.Clear();
            o.KnownProxies.Clear();
            foreach (var proxy in proxies) o.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
            foreach (var network in networks) o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        });
        return services;
    }
}
