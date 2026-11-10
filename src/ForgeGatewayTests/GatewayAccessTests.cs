using System.Net;
using Bunit;
using ForgeGatewayLib.Services;
using ForgeGatewayLib.Components.Layout;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeGatewayTests;
public class GatewayAccessTests
{
    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1", "http://localhost:5090", true)]
    [InlineData("::1", "::1", "http://[::1]:5090", true)]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1", "http://localhost:5090", true)]
    [InlineData("192.168.1.2", "127.0.0.1", "http://localhost:5090", false)]
    [InlineData("127.0.0.1", "192.168.1.2", "http://localhost:5090", false)]
    [InlineData("127.0.0.1", "127.0.0.1", "http://0.0.0.0:5090", false)]
    public void RequestAndListenerMustBothBeLoopback(string remote, string local, string urls, bool expected)
    {
        var context = new DefaultHttpContext(); context.Connection.RemoteIpAddress = IPAddress.Parse(remote); context.Connection.LocalIpAddress = IPAddress.Parse(local);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["urls"] = urls }).Build();
        Assert.Equal(expected, GatewayAccess.IsAllowed(context, config));
    }
    [Fact]
    public void RemoteLayoutShowsWarningAndDoesNotRenderNetworkControls()
    {
        using var ctx = new TestContext();
        var request = new DefaultHttpContext(); request.Connection.RemoteIpAddress = IPAddress.Parse("192.168.1.10"); request.Connection.LocalIpAddress = IPAddress.Loopback;
        ctx.Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = request });
        ctx.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()); ctx.Services.AddScoped<GatewayAccess>();
        var page = ctx.RenderComponent<GatewayLayout>(p => p.Add(c => c.Body, builder => builder.AddContent(0, "Forbidden network controls")));
        Assert.Contains("disabled for non-loopback", page.Markup); Assert.DoesNotContain("Forbidden network controls", page.Markup);
    }
}
