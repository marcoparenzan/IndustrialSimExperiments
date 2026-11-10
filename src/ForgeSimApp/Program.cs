using ForgeSimApp;
using ForgeSimApp.Cli;
using Spectre.Console.Cli;

var app = new CommandApp<SimulationCommand>();
app.Configure(config => config.SetApplicationName("ForgeSimApp"));

return await app.RunAsync(ForgeSimCommandLine.Normalize(args));
