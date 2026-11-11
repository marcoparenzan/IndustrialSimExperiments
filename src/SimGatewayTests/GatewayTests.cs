using SimGatewayLib.Services;
using SimGatewayLib.Cli;
using SimDataGatewayCore.Config;
using SimApp.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using Xunit.Abstractions;

namespace SimGatewayTests;

public class GatewayTests(ITestOutputHelper output)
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
        var page = ctx.RenderComponent<SimGatewayLib.Components.Pages.Home>();
        page.FindAll("button").Single(b => b.TextContent.Contains("Create local")).Click();
        page.WaitForAssertion(() => Assert.Equal(10, gateway.Config.Tags.Count));
        Assert.False(gateway.IsRunning); Assert.Equal(1, store.Saves);
    }
    [Fact]
    public async Task StudioSourceDeliversActualVfdSamplesToMqtt()
    {
        var clock = Stopwatch.StartNew();
        void Evidence(string message) => output.WriteLine($"{DateTime.UtcNow:O} elapsedMs={clock.Elapsed.TotalMilliseconds:F0} pid={Environment.ProcessId} {message}");
        Evidence("test begin");
        await using var runtime = new StudioRuntime(new ConfigurationBuilder().Build());
        var ports = ReservePorts();
        runtime.Endpoint = $"opc.tcp://127.0.0.1:{ports.OpcUa}/Sim"; runtime.Mqtt = true; runtime.MqttPort = ports.Mqtt;
        await runtime.ApplyAsync("Conveyor"); await runtime.Host.StartAsync();
        Evidence($"host started endpoint={runtime.Endpoint} mqtt={runtime.MqttPort} simulationTime={runtime.Host.Snapshot.SimulationTime}");
        using var logs = LoggerFactory.Create(b => b.AddSimpleConsole(o=>o.TimestampFormat="HH:mm:ss.fff ").AddProvider(new EvidenceProvider(output)));
        var store = new MemoryStore(); store.Config.Mqtt.Host = "127.0.0.1"; store.Config.Mqtt.Port = runtime.MqttPort; store.Config.Mqtt.ClientId = "Gateway-" + Guid.NewGuid().ToString("N");
        var options = new GatewayOptions { AutoStart = false, LocalStudioEndpoint = runtime.Endpoint };
        await using var gateway = new GatewayService(store, logs, logs.CreateLogger<GatewayService>(), Options.Create(options));
        await gateway.InitializeAsync(); var source = await gateway.EnsureLocalStudioSourceAsync();
        var expectedTopic = SimDataGatewayCore.Mqtt.MqttUnsPublisher.BuildTopic(gateway.Config.Namespace, source.Name, "OutputFrequency");
        using var client = new MqttClientFactory().CreateMqttClient();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ApplicationMessageReceivedAsync += e => { if (e.ApplicationMessage.Topic == expectedTopic) received.TrySetResult(e.ApplicationMessage.Topic); return Task.CompletedTask; };
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1", runtime.MqttPort).WithClientId("Observer-" + Guid.NewGuid().ToString("N")).Build());
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(expectedTopic).Build());
        Evidence("observer connected/subscribed; gateway starting");
        await gateway.StartAsync();
        Evidence($"gateway start returned samples={gateway.LatestValues.Count} sim={runtime.Host.Snapshot.SimulationTime}");
        string topic;
        try { topic = await received.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        catch { Evidence($"delivery failed: samples={gateway.LatestValues.Count} sim={runtime.Host.Snapshot.SimulationTime} host={runtime.Host.State} hostError={runtime.Host.LastError} gatewayError={gateway.LastError}"); throw; }
        Evidence($"received topic={topic} samples={gateway.LatestValues.Count} sim={runtime.Host.Snapshot.SimulationTime}");
        Assert.Contains("OutputFrequency", topic);
        Assert.NotEmpty(gateway.LatestValues);
        var frequencyTag = gateway.Config.Tags.Single(t=>t.Alias=="OutputFrequency");
        Assert.True(gateway.LatestValues.TryGetValue(frequencyTag.Id,out var frequencySample));
        Assert.Equal(SimDataGatewayCore.Sampling.ValueQuality.Good,frequencySample!.Quality);
        Assert.True(double.IsFinite(Assert.IsType<double>(frequencySample.Value)));
        Console.WriteLine($"S8 MQTT received actual VFD sample: {topic}");
        await gateway.StopAsync(); Assert.False(gateway.IsRunning);
        await client.DisconnectAsync(); await runtime.Host.StopAsync();
    }
    private static (int OpcUa,int Mqtt) ReservePorts()
    {
        var first=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        var second=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);
        first.Start();second.Start();
        try {return (((System.Net.IPEndPoint)first.LocalEndpoint).Port,((System.Net.IPEndPoint)second.LocalEndpoint).Port);}
        finally {first.Stop();second.Stop();}
    }
    private sealed class EvidenceProvider(ITestOutputHelper output) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new EvidenceLogger(output, categoryName);
        public void Dispose() { }
        private sealed class EvidenceLogger(ITestOutputHelper output,string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState:notnull => null;
            public bool IsEnabled(LogLevel level) => true;
            public void Log<TState>(LogLevel level,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
                => output.WriteLine($"{DateTime.UtcNow:O} {level} {category}: {formatter(state,exception)} {exception}");
        }
    }
    private sealed class MemoryStore : IGatewayConfigStore
    {
        public GatewayConfig Config { get; } = new(); public int Saves;
        public Task<GatewayConfig> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Config);
        public Task SaveAsync(GatewayConfig config, CancellationToken cancellationToken = default) { Saves++; return Task.CompletedTask; }
    }
}
