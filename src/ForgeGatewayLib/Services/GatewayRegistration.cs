using ForgeDataGatewayCore.Config;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeGatewayLib.Services;

public static class GatewayRegistration
{
    /// <summary>The host supplies Gateway:ConfigPath pointing outside its checkout and initializes the singleton before serving pages.</summary>
    public static IServiceCollection AddForgeGateway(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Gateway");
        var path = section["ConfigPath"];
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Set Gateway:ConfigPath to an absolute path outside the repository.");
        services.AddHttpContextAccessor();
        services.AddScoped<GatewayAccess>();
        services.Configure<GatewayOptions>(section);
        services.AddSingleton<IGatewayConfigStore>(new JsonFileGatewayConfigStore(path));
        services.AddSingleton<GatewayService>();
        return services;
    }
}
