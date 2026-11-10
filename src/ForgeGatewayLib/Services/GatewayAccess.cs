using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace ForgeGatewayLib.Services;

/// <summary>Snapshot request permissions for an interactive circuit, like the Files editor.</summary>
public sealed class GatewayAccess
{
    public bool Allowed { get; }
    public GatewayAccess(IHttpContextAccessor accessor, IConfiguration configuration)
        => Allowed = IsAllowed(accessor.HttpContext, configuration);
    public static bool IsAllowed(HttpContext? context, IConfiguration configuration)
    {
        if (context is null || !Loopback(context.Connection.RemoteIpAddress) || !Loopback(context.Connection.LocalIpAddress)) return false;
        var urls = configuration["urls"] ?? configuration["ASPNETCORE_URLS"];
        return string.IsNullOrWhiteSpace(urls) || urls.Split(';', StringSplitOptions.RemoveEmptyEntries).All(url =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && Loopback(ip)));
    }
    private static bool Loopback(IPAddress? address) => address is not null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
}
