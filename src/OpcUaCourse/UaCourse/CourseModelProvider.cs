using Opc.Ua;
using Opc.Ua.Server;
using OpcUaServerLib;

namespace UaCourse;

public sealed class CourseModelProvider : IOpcUaModelProvider
{
    private readonly CoursePlantCoordinator coordinator;
    public CourseModelProvider(CoursePlantCoordinator coordinator)
    {
        this.coordinator = coordinator;
        // Register before StandardServer captures its factory, for Studio as well as the CLI.
        EncodeableFactory.GlobalFactory.AddEncodeableType(typeof(UaCourse.Models.RecipeData));
    }
    public string NamespaceUri => PlantNodeManager.NamespaceUri;
    public CustomNodeManager2 CreateNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        => new PlantNodeManager(server, configuration, coordinator);
    public static ServerProperties Properties => new()
    {
        ManufacturerName = "UaCourse", ProductName = "Training Plant", ProductUri = "urn:uacourse",
        SoftwareVersion = "1.0.0", BuildNumber = "1", BuildDate = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc)
    };
}
