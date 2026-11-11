using System.Diagnostics;
using ForgeApp.Services;
using Xunit;

namespace ForgeAppTests;
public class SimulationEntryTests
{
    [Fact]
    public async Task SimRunAcceptsDocumentedSwitchesAndEnablesCommands()
    {
        Assert.Equal("sim",typeof(StudioRuntime).Assembly.GetName().Name);
        var text=await Execute("run","--machine","Conveyor","--protocols","Console","--step-seconds","0.01","--speed-factor","1","--duration","0.03","--opcua-endpoint","opc.tcp://localhost:14901/Sim","--mqtt-port","14902","--mqtt-topic-root","Smoke","--console-refresh-ms","100","--Commands:Enabled=true");
        Assert.Contains("REMOTE COMMANDS ENABLED",text);
    }
    [Fact]
    public async Task HelpListsAllFiveSimCommands()
    {
        var text=await Execute("--help");
        foreach(var command in new[]{"studio","run","course","gateway","scripts"})Assert.Contains("sim "+command,text);
        Assert.DoesNotContain("sim sim",text,StringComparison.OrdinalIgnoreCase);
    }
    private static async Task<string> Execute(params string[] arguments)
    {
        var root=Directory.GetParent(StudioRuntime.ResolveRoot(null))!.FullName;
#if DEBUG
        const string configuration="Debug";
#else
        const string configuration="Release";
#endif
        var start=new ProcessStartInfo("dotnet") { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true, WorkingDirectory=root };
        foreach(var arg in new[]{"run","--no-build","-c",configuration,"--project","src/ForgeApp","--"}.Concat(arguments))start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));}
        finally {if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();}}
        var text=await stdout+await stderr;
        Assert.True(process.ExitCode==0,text);
        return text;
    }
}
