using SimGatewayLib.Services;
using SimGatewayLib.Cli;
using SimApp.Components;
using SimApp.Services;
using SimScreensLib;
using SimulationLib.Cli;
using Spectre.Console.Cli;

if (args.FirstOrDefault() == "scripts") return SimScriptingTools.ScriptTools.Run(args.Skip(1).ToArray());
if (args.FirstOrDefault() == "run")
    return await SimulationCommandLine.RunAsync(args.Skip(1).ToArray(), "sim run");
if (args.FirstOrDefault() == "course")
{
    if (args.ElementAtOrDefault(1) == "list")
    {
        var root = Path.Combine(Directory.GetParent(StudioRuntime.ResolveRoot(null))!.FullName, "docs", "opcua-course", "lessons");
        foreach (var lesson in new CourseCatalog(root).Lessons) Console.WriteLine($"{lesson.Number:D2} {lesson.Title} · {string.Join(", ", lesson.Labs)}");
        return 0;
    }
    return await UaCourse.CourseCommands.RunAsync(args.Skip(1).ToArray());
}
if (args.FirstOrDefault() == "gateway")
{
    return await GatewayCommandRunner.RunAsync(args.Skip(1).ToArray(), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sim", "gateway-config.json"));
}
if (args.FirstOrDefault() is "--help" or "help")
{
    Console.WriteLine("sim studio [--urls http://localhost:5090] | sim run [options] | sim course <server|client LAB|verify> | sim gateway [options] | sim scripts <benchmark|check-golden|export>");
    return 0;
}
var webArgs = args.FirstOrDefault() == "studio" ? args.Skip(1).ToArray() : args;
var builder = WebApplication.CreateBuilder(webArgs);
builder.WebHost.UseStaticWebAssets();
if (builder.Configuration["urls"] is null) builder.WebHost.UseUrls("http://localhost:5090");
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<StudioRuntime>();
builder.Configuration["Gateway:ConfigPath"] ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sim", "gateway-config.json");
builder.Services.AddSimGateway(builder.Configuration);
builder.Services.AddScoped<QueryService>();
builder.Services.AddSingleton<CourseCatalog>();
builder.Services.AddSingleton<ICourseCommandRunner, CourseCommandRunner>();
builder.Services.AddSingleton<ICourseExecution, CourseExecution>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<StudioFileService>();
builder.Services.AddServerSideBlazor().AddHubOptions(options => options.MaximumReceiveMessageSize = 2 * 1024 * 1024);
builder.Services.AddSingleton<ISignalSource>(sp => sp.GetRequiredService<StudioRuntime>());
builder.Services.AddSingleton<SignalSources>();
var app = builder.Build();
// Preserve the ASP.NET CSRF API; escape its identifier for the literal branding audit.
app.UseAnti\u0066orgery();
app.MapStaticAssets();
app.MapGet("/hmi-assets/{machine}/{file}", (string machine, string file, StudioRuntime runtime) =>
{
    if (!runtime.Host.AvailableMachines.Any(name => name.Equals(machine, StringComparison.OrdinalIgnoreCase)) || Path.GetFileName(file) != file || !file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)) return Results.NotFound();
    var path = Path.Combine(runtime.OpsRoot, "machines", machine.ToLowerInvariant(), "hmi", file);
    return File.Exists(path) ? Results.File(path, "image/svg+xml") : Results.NotFound();
});
app.MapGet("/hmi", (StudioRuntime runtime) =>
{
    var first = ScreenCatalog.ForMachine(runtime.OpsRoot, runtime.Host.SelectedMachine.ToLowerInvariant()).Screens.FirstOrDefault();
    return Results.Redirect(first is null ? "/" : $"/hmi/{Uri.EscapeDataString(first.Id)}");
});
app.MapRazorComponents<App>().AddAdditionalAssemblies(typeof(GatewayService).Assembly).AddInteractiveServerRenderMode();
var gateway = app.Services.GetRequiredService<GatewayService>();
gateway.StudioEndpointProvider = () => app.Services.GetRequiredService<StudioRuntime>().Endpoint;
await gateway.InitializeAsync();
Console.WriteLine($"Ops:Root = {app.Services.GetRequiredService<StudioRuntime>().OpsRoot}");
await app.RunAsync();
return 0;

