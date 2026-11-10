using ForgeDataGatewayCore.Config;

namespace ForgeGatewayLib.Services;

public static class LocalStudioSource
{
    public static IReadOnlyList<string> DefaultVfdTags { get; } = Array.AsReadOnly(new[]
    {
        "OutputFrequency", "OutputVoltage", "BusVoltage", "BusVoltageNominal", "HeatsinkTemp",
        "BrakeChopperActive", "BrakingPowerW", "FaultRelay", "RunningRelay", "AnalogOutFrequency"
    });

    /// <summary>Reuses an OPC UA endpoint, repairs missing default tags, and preserves existing edits.</summary>
    public static SourceDefinition Ensure(GatewayConfig config, GatewayOptions options)
    {
        if (!Uri.TryCreate(options.LocalStudioEndpoint, UriKind.Absolute, out var uri) || uri.Scheme != "opc.tcp")
            throw new ArgumentException("Gateway:LocalStudioEndpoint must be an absolute opc.tcp URI.");
        if (string.IsNullOrWhiteSpace(options.LocalStudioVfdNodePrefix))
            throw new ArgumentException("Gateway:LocalStudioVfdNodePrefix is required.");
        var source = config.Sources.FirstOrDefault(s => s.Protocol.Equals("OpcUa", StringComparison.OrdinalIgnoreCase)
            && string.Equals(s.Endpoint.TrimEnd('/'), options.LocalStudioEndpoint.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            source = new SourceDefinition { Name = options.LocalStudioSourceName, Endpoint = options.LocalStudioEndpoint, DefaultSamplingIntervalMs = 500 };
            config.Sources.Add(source);
        }
        foreach (var alias in DefaultVfdTags)
        {
            var node = options.LocalStudioVfdNodePrefix + alias;
            if (!config.Tags.Any(t => t.SourceId == source.Id && t.NodeId == node))
                config.Tags.Add(new TagDefinition { SourceId = source.Id, Alias = alias, NodeId = node });
        }
        return source;
    }
}

