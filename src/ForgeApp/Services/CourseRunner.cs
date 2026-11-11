using System.Diagnostics;
using OpcUaServerLib;
using UaCourse;
namespace ForgeApp.Services;

public interface ICourseCommandRunner { Task<string> RunAsync(string lab, string simulatorEndpoint, CancellationToken token); }
public sealed class CourseCommandRunner : ICourseCommandRunner
{
    public async Task<string> RunAsync(string lab, string simulatorEndpoint, CancellationToken token)
    {
        if(!CourseCatalog.AllowedLabs.Contains(lab,StringComparer.Ordinal)) throw new ArgumentException("Unknown course lab.",nameof(lab));
        var start=new ProcessStartInfo("dotnet") { UseShellExecute=false, RedirectStandardOutput=true, RedirectStandardError=true, WorkingDirectory=AppContext.BaseDirectory };
        foreach(var argument in new[]{Path.Combine(AppContext.BaseDirectory,"forge.dll"),"course","client",lab}) start.ArgumentList.Add(argument);
        if(lab=="forgesim") start.ArgumentList.Add(simulatorEndpoint);
        using var process=Process.Start(start) ?? throw new IOException("Could not launch the course client.");
        var stdout=process.StandardOutput.ReadToEndAsync(); var stderr=process.StandardError.ReadToEndAsync();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(deadline.Token); }
        catch { if(!process.HasExited)process.Kill(true); await process.WaitForExitAsync(); throw; }
        var text=await stdout+await stderr;
        if(process.ExitCode!=0) throw new InvalidOperationException($"Lab exited {process.ExitCode}:\n{text}");
        return text;
    }
}
public interface ICourseExecution
{
    bool ServerRunning { get; }
    Task<string> RunAsync(string lab, CancellationToken token=default);
    Task StartServerAsync();
    Task StopServerAsync();
}
public sealed class CourseExecution(StudioRuntime runtime, ICourseCommandRunner runner) : ICourseExecution, IAsyncDisposable
{
    private readonly SemaphoreSlim gate=new(1,1);
    private CoursePlantCoordinator? plant; private ModelProviderServer? server;
    public bool ServerRunning => server is not null;
    public async Task<string> RunAsync(string lab,CancellationToken token=default)
    {
        if(!CourseCatalog.AllowedLabs.Contains(lab,StringComparer.Ordinal)) throw new ArgumentException("Unknown course lab.");
        await gate.WaitAsync(token);
        try
        {
            if(lab=="forgesim") { if(!runtime.Connected || !runtime.OpcUa) throw new InvalidOperationException("Start Conveyor and enable OPC UA from Machines first."); }
            else await StartCoreAsync();
            return await runner.RunAsync(lab,runtime.Endpoint,token);
        }
        finally {gate.Release();}
    }
    public async Task StartServerAsync(){await gate.WaitAsync();try{await StartCoreAsync();}finally{gate.Release();}}
    private async Task StartCoreAsync()
    {
        if(server is not null)return;
        var nextPlant=new CoursePlantCoordinator(runtime.OpsRoot);
        var nextServer=new ModelProviderServer([new CourseModelProvider(nextPlant)],CourseModelProvider.Properties);
        try {await (await Configuration.CreateAsync(true)).Start(nextServer);plant=nextPlant;server=nextServer;}
        catch {nextServer.Dispose();nextPlant.Dispose();throw;}
    }
    public async Task StopServerAsync(){await gate.WaitAsync();try{server?.Stop();server?.Dispose();server=null;plant?.Dispose();plant=null;}finally{gate.Release();}}
    public async ValueTask DisposeAsync()=>await StopServerAsync();
}
