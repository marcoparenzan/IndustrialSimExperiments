using ForgeGatewayLib.Services;
using ForgeGatewayLib.Cli;
using ForgeDataGatewayCore.Config;
using ForgeApp.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using Bunit;
using Microsoft.Extensions.DependencyInjection;

namespace ForgeGatewayTests;

public class GatewayTests
{
    [Fact]
    public void LocalSourceIsIdempotentAndRepairsMissingTags()
    {
        var config = new GatewayConfig(); var options = new GatewayOptions();
        var first = LocalStudioSource.Ensure(config, options);
        var id = config.Tags[0].Id; config.Tags[0].Alias = "User label";
        Assert.Same(first, LocalStudioSource.Ensure(config, options));
        Assert.Single(config.Sources); Assert.Equal(10, config.Tags.Count);
        Assert.Equal(id, config.Tags[0].Id); Assert.Equal("User label", config.Tags[0].Alias);
        config.Tags.RemoveAt(1); LocalStudioSource.Ensure(config, options); Assert.Equal(10, config.Tags.Count);
    }
    [Theory]
    [InlineData("--mqtt-port", "0")]
    [InlineData("--duration", "NaN")]
    [InlineData("--duration", "-1")]
    [InlineData("--unknown", "x")]
    public void CliRejectsInvalidOptions(string key, string value) => Assert.Throws<ArgumentException>(() => GatewayCommandOptions.Parse([key, value]));
    [Fact] public void CliPreservesDocumentedSwitches()
    {
        var o = GatewayCommandOptions.Parse(["-c", "config.json", "--mqtt-host", "localhost", "--mqtt-port", "1884", "-d", "2", "--dashboard"]);
        Assert.Equal("config.json", o.ConfigPath); Assert.Equal(1884, o.MqttPort); Assert.Equal(2, o.DurationSeconds); Assert.True(o.Dashboard);
    }
    [Fact]
    public async Task OverviewCreatesSourceWithoutStartingStoppedGateway()
    {
        using var logs = LoggerFactory.Create(_ => { });
        var store = new MemoryStore();
        await using var gateway = new GatewayService(store, logs, logs.CreateLogger<GatewayService>(), Options.Create(new GatewayOptions { AutoStart = false }));
        await gateway.InitializeAsync();
        using var ctx = new TestContext(); ctx.Services.AddSingleton(gateway);
        var page = ctx.RenderComponent<ForgeGatewayLib.Components.Pages.Home>();
        page.FindAll("button").Single(b => b.TextContent.Contains("Create local")).Click();
        page.WaitForAssertion(() => Assert.Equal(10, gateway.Config.Tags.Count));
        Assert.False(gateway.IsRunning); Assert.Equal(1, store.Saves);
    }
    [Fact]
    public async Task StudioSourceDeliversActualVfdSamplesToMqtt()
    {
        await using var runtime = new StudioRuntime(new ConfigurationBuilder().Build());
        runtime.Endpoint = "opc.tcp://localhost:14884/ForgeSim"; runtime.Mqtt = true; runtime.MqttPort = 14886;
        await runtime.ApplyAsync("Conveyor"); await runtime.Host.StartAsync();
        using var logs = LoggerFactory.Create(b => b.AddConsole());
        var store = new MemoryStore(); store.Config.Mqtt.Port = 14886; store.Config.Mqtt.ClientId = "S8Gateway";
        var options = new GatewayOptions { AutoStart = false, LocalStudioEndpoint = runtime.Endpoint };
        await using var gateway = new GatewayService(store, logs, logs.CreateLogger<GatewayService>(), Options.Create(options));
        await gateway.InitializeAsync(); await gateway.EnsureLocalStudioSourceAsync();
        using var client = new MqttClientFactory().CreateMqttClient();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ApplicationMessageReceivedAsync += e => { if (e.ApplicationMessage.Topic.Contains("OutputFrequency")) received.TrySetResult(e.ApplicationMessage.Topic); return Task.CompletedTask; };
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("localhost", 14886).WithClientId("S8Observer").Build());
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter("Forge/#").Build());
        await gateway.StartAsync();
        var topic = await received.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Contains("OutputFrequency", topic);
        Assert.NotEmpty(gateway.LatestValues);
        Console.WriteLine($"S8 MQTT received actual VFD sample: {topic}");
        await gateway.StopAsync(); Assert.False(gateway.IsRunning);
        await client.DisconnectAsync(); await runtime.Host.StopAsync();
    }
    private sealed class MemoryStore : IGatewayConfigStore
    {
        public GatewayConfig Config { get; } = new(); public int Saves;
        public Task<GatewayConfig> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Config);
        public Task SaveAsync(GatewayConfig config, CancellationToken cancellationToken = default) { Saves++; return Task.CompletedTask; }
    }
}
