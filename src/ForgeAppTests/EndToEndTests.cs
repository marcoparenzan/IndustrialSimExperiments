using ForgeApp.Services;
using Microsoft.Extensions.Configuration;
using Opc.Ua;
using Opc.Ua.Client;
using Xunit;

namespace ForgeAppTests;

public class EndToEndTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StudioOpcUaStopIsAcceptedOnlyWhenEnabled(bool enabled)
    {
        await using var runtime = StudioTests.Runtime();
        runtime.Endpoint = "opc.tcp://localhost:14845/ForgeSim";
        runtime.OpcUa = true;
        runtime.OpcUaAllowCommands = enabled;
        await runtime.ApplyAsync("Conveyor");
        await runtime.Host.StartAsync();
        await TestWait.UntilAsync(() => Convert.ToDouble(runtime.Host.Snapshot.Values.GetValueOrDefault("Segments.Segment0.Vfd.OutputFrequency")) >= 29, "drive reaches operating frequency", TimeSpan.FromSeconds(15));
        var config = new ApplicationConfiguration
        {
            ApplicationName = "Forge.S7e.Client", ApplicationUri = "urn:Forge:S7e:Client", ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier { StoreType = "Directory", StorePath = Path.Combine(AppContext.BaseDirectory, "pki", "s7e"), SubjectName = "CN=Forge.S7e.Client" },
                AutoAcceptUntrustedCertificates = true,
                TrustedPeerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(AppContext.BaseDirectory, "pki", "trusted") },
                TrustedIssuerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(AppContext.BaseDirectory, "pki", "issuers") },
                RejectedCertificateStore = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(AppContext.BaseDirectory, "pki", "rejected") }
            },
            TransportQuotas = new TransportQuotas { OperationTimeout = 10000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 30000 }
        };
        await config.Validate(ApplicationType.Client);
        var description = CoreClientUtils.SelectEndpoint(config, runtime.Endpoint, false, 10000);
        using var session = await Session.Create(config, new ConfiguredEndpoint(null, description, EndpointConfiguration.Create(config)), false, "S7e", 30000, new UserIdentity(new AnonymousIdentityToken()), null);
        var ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:Conveyor");
        var commands = new NodeId("Conveyor.Commands", ns);
        var stop = new NodeId("Conveyor.Commands.Stop", ns);
        if (enabled)
        {
            session.Call(commands, stop);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (Convert.ToDouble(runtime.Host.Snapshot.Values["Segments.Segment0.Vfd.OutputFrequency"]) > 0 && DateTime.UtcNow < deadline)
                await Task.Delay(100);
            Assert.Equal(0.0, Convert.ToDouble(runtime.Host.Snapshot.Values["Segments.Segment0.Vfd.OutputFrequency"]));
            Assert.False(Convert.ToBoolean(runtime.Host.Snapshot.Values["Segments.Segment0.Vfd.RunningRelay"]));
            Console.WriteLine("S7e OPC UA Stop commands ON: Good; frequency=0; RunningRelay=OFF");
        }
        else
        {
            var error = Assert.Throws<ServiceResultException>(() => session.Call(commands, stop));
            Assert.Equal(StatusCodes.BadNodeIdUnknown, error.StatusCode);
            Console.WriteLine("S7e OPC UA Stop commands OFF: refused BadNodeIdUnknown (method not exposed)");
            Assert.True(Convert.ToDouble(runtime.Host.Snapshot.Values["Segments.Segment0.Vfd.OutputFrequency"]) > 0);
        }
        await runtime.Host.StopAsync();
    }
}
