using System.Net;
using Bunit;
using ForgeApp.Services;
using ForgeApp.Components.Pages;
using ForgeGatewayLib.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace ForgeAppTests;

public class CourseTests
{
    [Fact]
    public async Task CatalogListsAllLessonsAndRestrictsSources()
    {
        await using var runtime=StudioTests.Runtime();
        var catalog=new CourseCatalog(runtime,new ConfigurationBuilder().Build());
        Assert.Equal(21,catalog.Lessons.Count); Assert.Equal(Enumerable.Range(1,21),catalog.Lessons.Select(l=>l.Number));
        Assert.Contains("Conveyor",catalog.Lessons.Single(l=>l.Number==19).Title);
        Assert.Throws<UnauthorizedAccessException>(()=>catalog.ReadSource("../outside.cs"));
        Assert.Throws<UnauthorizedAccessException>(()=>catalog.ReadSource(".ralfai/secret.md"));
        Assert.Throws<UnauthorizedAccessException>(()=>catalog.ReadSource("src/ForgeApp/appsettings.json"));
        Assert.Contains("ScriptedMachine",catalog.ReadSource("src/ForgeScriptingLib/ScriptedMachine.cs"));
    }
    [Fact]
    public async Task LessonRunButtonCapturesOutputWithoutBrowserShellCommands()
    {
        await using var runtime=StudioTests.Runtime(); using var context=new TestContext();
        var runner=new FakeExecution(); var config=new ConfigurationBuilder().Build();
        var request=new DefaultHttpContext();request.Connection.RemoteIpAddress=IPAddress.Loopback;request.Connection.LocalIpAddress=IPAddress.Loopback;
        context.Services.AddSingleton(new CourseCatalog(runtime,config));context.Services.AddSingleton<ICourseExecution>(runner);
        context.Services.AddSingleton(new GatewayAccess(new HttpContextAccessor{HttpContext=request},config));
        var page=context.RenderComponent<Course>(p=>p.Add(c=>c.Number,19));
        await page.FindAll("button").Single(b=>b.TextContent=="Run forgesim").ClickAsync(new());
        page.WaitForAssertion(()=>Assert.Contains("Completed successfully",page.Markup));
        Assert.Equal("forgesim",runner.LastLab);Assert.Contains("OK: fake output",page.Markup);
    }
    [Fact]
    public async Task ExecutionRejectsUnknownLabBeforeStartingServer()
    {
        await using var runtime=StudioTests.Runtime(); await using var execution=new CourseExecution(runtime,new FakeCommandRunner());
        await Assert.ThrowsAsync<ArgumentException>(()=>execution.RunAsync("read; arbitrary-command"));Assert.False(execution.ServerRunning);
    }
    private sealed class FakeCommandRunner : ICourseCommandRunner { public Task<string> RunAsync(string lab,string endpoint,CancellationToken token)=>Task.FromResult("OK"); }
    private sealed class FakeExecution : ICourseExecution
    {
        public string? LastLab;public bool ServerRunning=>false;
        public Task<string> RunAsync(string lab,CancellationToken token=default){LastLab=lab;return Task.FromResult("OK: fake output");}
        public Task StartServerAsync()=>Task.CompletedTask;public Task StopServerAsync()=>Task.CompletedTask;
    }
}
