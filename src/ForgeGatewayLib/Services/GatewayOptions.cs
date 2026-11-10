namespace ForgeGatewayLib.Services;

/// <summary>Host-owned configuration. The library never depends on studio implementation types.</summary>
public sealed class GatewayOptions
{
    public string? ConfigPath { get; set; }
    public bool AutoStart { get; set; } = true;
    public string LocalStudioEndpoint { get; set; } = "opc.tcp://localhost:4840/ForgeSim";
    public string LocalStudioSourceName { get; set; } = "Local studio";
    public string LocalStudioVfdNodePrefix { get; set; } = "ns=2;s=Conveyor.Segments.Segment0.Vfd.";
}
