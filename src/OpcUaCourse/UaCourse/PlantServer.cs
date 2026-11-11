using Opc.Ua;
using Opc.Ua.Server;
namespace UaCourse;

internal sealed class PlantServer : StandardServer
{
    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        => new(server, configuration, null, new PlantNodeManager(server, configuration));
    protected override ServerProperties LoadServerProperties() => new()
    {
        ManufacturerName = "UaCourse", ProductName = "Training Plant", ProductUri = "urn:uacourse",
        SoftwareVersion = "1.0.0", BuildNumber = "1", BuildDate = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc)
    };
}
