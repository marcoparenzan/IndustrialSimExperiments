using System.Diagnostics;
using ForgeApp.Services;
using Xunit;

namespace ForgeAppTests;
public class SimulationEntryTests
{
    [Fact]
    public async Task ForgeEntryNormalizesDocumentedCommandEnableSwitch()
    {
        var root=Directory.GetParent(StudioRuntime.ResolveRoot(null))!.FullName;
#if DEBUG
        const string configuration="Debug";
#else
        const string configuration="Release";
#endif
        var start=new ProcessStartInfo("dotnet") { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true, WorkingDirectory=root };
        foreach(var arg in new[]{"run","--no-build","-c",configuration,"--project","src/ForgeApp","--","sim","--protocols","Console","--duration","0.03","--Commands:Enabled=true"}) start.ArgumentList.Add(arg);
        using var process=Process.Start(start)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        try {await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));}
        finally {if(!process.HasExited){process.Kill(true);await process.WaitForExitAsync();}}
        var text=await stdout+await stderr;
        Assert.True(process.ExitCode==0,text);
        Assert.Contains("REMOTE COMMANDS ENABLED",text);
    }
}
