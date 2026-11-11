using ForgeScriptingLib;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaServerLib;
using UaCourse;
using UaCourse.Models;

namespace CourseProviderTests;

public class WireTests
{
    [Fact]
    public void ProviderNamespacesAreExplicitAndUnique()
    {
        var provider = new DelegateModelProvider("urn:test", (_, _) => throw new NotSupportedException());
        Assert.Throws<ArgumentException>(() => new ModelProviderServer([]));
        Assert.Throws<ArgumentException>(() => new ModelProviderServer([provider, provider]));
    }
    [Fact]
    public void ClrNumericArraysAreCopiedIntoTheInterpreter()
    {
        using var engine = new MatSharpEngine(); var input = new double[] { 20, 40, 60 };
        var value = engine.FromClr(input); input[0] = 99;
        Assert.Equal(new double[] { 20, 40, 60 }, Assert.IsType<double[]>(value.ToClr()));
    }
    [Fact]
    public async Task ScriptProviderPreservesCourseSecurityAndTransactionalWireMethods()
    {
        EncodeableFactory.GlobalFactory.AddEncodeableType(typeof(RecipeData));
        using var plant = new CoursePlantCoordinator();
        using var server = new ModelProviderServer([new CourseModelProvider(plant)], CourseModelProvider.Properties);
        var app = await Configuration.CreateAsync(true); await app.Start(server);
        try
        {
            var client = await Configuration.CreateAsync(false);
            var endpoint = CoreClientUtils.SelectEndpoint(client.ApplicationConfiguration, Configuration.Endpoint, true);
            Assert.Equal(SecurityPolicies.Basic256Sha256, endpoint.SecurityPolicyUri);
            Assert.Equal(MessageSecurityMode.SignAndEncrypt, endpoint.SecurityMode);
            Assert.All(server.GetEndpoints(), e => Assert.Equal(MessageSecurityMode.SignAndEncrypt, e.SecurityMode));
            using var session = await Session.Create(client.ApplicationConfiguration, new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(client.ApplicationConfiguration)), false, "CourseProviderTests", 60000, new UserIdentity(new AnonymousIdentityToken()), null);
            var ns = (ushort)session.NamespaceUris.GetIndex("urn:uacourse:plant"); Assert.NotEqual(ushort.MaxValue, ns);
            NodeId Id(string name) => new(name, ns);
            var output = session.Call(Id("Reactor1"), Id("Reactor1.Start")); Assert.True(Assert.IsType<bool>(Assert.Single(output)));
            Assert.True(plant.Snapshot.Running && plant.Snapshot.WaterRunning);
            var error = Assert.Throws<ServiceResultException>(() => session.Call(Id("Reactor1"), Id("Reactor1.Start")));
            Assert.Equal(StatusCodes.BadInvalidState, error.StatusCode);
            session.Call(Id("Reactor1"), Id("Reactor1.Stop")); Assert.False(plant.Snapshot.Running || plant.Snapshot.WaterRunning);
            var recipe = new RecipeData { Name = "Wire", Revision = 9, Target = 65, Steps = [20, 40, 65] };
            output = session.Call(Id("Reactor1"), Id("Reactor1.LoadRecipe"), new ExtensionObject(recipe)); Assert.Equal((uint)9, Assert.Single(output));
            Assert.Equal(65, plant.Snapshot.Setpoint);
            var decoded = Assert.IsType<RecipeData>(ExtensionObject.ToEncodeable(session.ReadValue(Id("Reactor1.BatchRecipe")).Value as ExtensionObject)); Assert.True(recipe.IsEqual(decoded));
            Assert.Equal(70.0, Assert.Single(session.Call(Id("Reactor1"), Id("Reactor1.ApplyRecipe"), 70.0)));
            var variable = Assert.IsType<VariableNode>(session.ReadNode(Id("Reactor1.Profile"))); Assert.Equal(ValueRanks.OneDimension, variable.ValueRank); Assert.Equal(AccessLevels.CurrentRead, variable.UserAccessLevel);
            var writes = new WriteValueCollection { new() { NodeId = Id("Reactor1.Setpoint"), AttributeId = Attributes.Value, Value = new DataValue(new Variant(55.0)) } };
            session.Write(null, writes, out var statuses, out _); Assert.Equal(StatusCodes.Good, statuses[0]); Assert.Equal(55, plant.Snapshot.Setpoint);
            writes[0].Value = new DataValue(new Variant(100.0)); session.Write(null, writes, out statuses, out _); Assert.Equal(StatusCodes.BadOutOfRange, statuses[0]); Assert.Equal(55, plant.Snapshot.Setpoint);
            session.Close();
        }
        finally { server.Stop(); }
    }
}
