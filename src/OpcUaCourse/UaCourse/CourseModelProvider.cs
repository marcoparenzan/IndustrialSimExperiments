using Opc.Ua;
using Opc.Ua.Server;
using OpcUaServerLib;

namespace UaCourse;

public sealed class CourseModelProvider(CoursePlantCoordinator coordinator) : IOpcUaModelProvider
{
    public string NamespaceUri => PlantNodeManager.NamespaceUri;
    public CustomNodeManager2 CreateNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        => new PlantNodeManager(server, configuration, coordinator);
    public static ServerProperties Properties => new()
    {
        ManufacturerName = "UaCourse", ProductName = "Training Plant", ProductUri = "urn:uacourse",
        SoftwareVersion = "1.0.0", BuildNumber = "1", BuildDate = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc)
    };
}
