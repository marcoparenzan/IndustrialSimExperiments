using System.Text;
using System.Buffers;
using System.Threading.Channels;
using ForgeDataGatewayCore.Config;
using ForgeDataGatewayCore.Mqtt;
using ForgeDataGatewayCore.Sampling;
using Microsoft.Extensions.Logging.Abstractions;
using MQTTnet;
using MQTTnet.Server;

namespace ForgeGatewayTests;
public class GatewayReconnectTests
{
    [Fact]
    public async Task PublisherReconnectsAfterBrokerRestartWithoutRestartingGateway()
    {
        var reservation=new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback,0);reservation.Start();
        var port=((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;reservation.Stop();
        var factory=new MqttServerFactory();
        using var broker=factory.CreateMqttServer(factory.CreateServerOptionsBuilder().WithDefaultEndpoint().WithDefaultEndpointPort(port).Build());
        await broker.StartAsync();
        var source=new SourceDefinition{Name="Recovery"};var tag=new TagDefinition{SourceId=source.Id,Alias="Value"};
        var config=new GatewayConfig{Sources=[source],Tags=[tag]};config.Mqtt.Port=port;config.Mqtt.ClientId="Recovery-"+Guid.NewGuid().ToString("N");
        var samples=Channel.CreateUnbounded<SampledValue>();
        await using var publisher=new MqttUnsPublisher(samples.Reader,config,NullLogger<MqttUnsPublisher>.Instance);
        try
        {
            await publisher.StartAsync();Assert.True(publisher.IsConnected);
            await broker.StopAsync();
            var end=DateTime.UtcNow.AddSeconds(5);while(publisher.IsConnected && DateTime.UtcNow<end)await Task.Delay(10);
            Assert.False(publisher.IsConnected);
            await broker.StartAsync();
            using var observer=new MqttClientFactory().CreateMqttClient();
            var received=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            observer.ApplicationMessageReceivedAsync+=e=>{received.TrySetResult(Encoding.UTF8.GetString(e.ApplicationMessage.Payload.ToArray()));return Task.CompletedTask;};
            await observer.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("127.0.0.1",port).WithClientId("Observer-"+Guid.NewGuid().ToString("N")).Build());
            await observer.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter("Forge/#").Build());
            await samples.Writer.WriteAsync(new SampledValue(tag.Id,42.0,DateTimeOffset.UtcNow,ValueQuality.Good));
            var payload=await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var json=System.Text.Json.JsonDocument.Parse(payload);
            Assert.Equal(42.0,json.RootElement.GetProperty("value").GetDouble());Assert.True(publisher.IsConnected);
            await observer.DisconnectAsync();
        }
        finally {await publisher.StopAsync();await broker.StopAsync();}
    }
}
