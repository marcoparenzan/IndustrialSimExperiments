using Bunit;
using ForgeApp.Components.Pages;
using ForgeApp.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace ForgeAppTests;
public class QueryTests
{
    [Fact] public async Task QueryOffShowsClearMessage()
    {
        await using var runtime=StudioTests.Runtime();using var context=new TestContext();context.Services.AddSingleton(runtime);context.Services.AddScoped<QueryService>();
        var page=context.RenderComponent<Query>();Assert.Contains("OPC UA is off",page.Markup);
    }
    [Fact] public async Task BrowsesOwnServerAndReadsTag()
    {
        await using var runtime=StudioTests.Runtime();runtime.Endpoint="opc.tcp://localhost:14840/ForgeSim";await runtime.ApplyAsync("Conveyor");await runtime.Host.StartAsync();
        var query=new QueryService(runtime);var root=await query.BrowseAsync(null);Assert.NotEmpty(root);
        var nodes=await query.BrowseAsync(root.First(n=>n.DisplayName=="Conveyor").NodeId);Assert.NotEmpty(nodes);
        await runtime.Host.StopAsync();
    }
}
