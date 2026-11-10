using System.Globalization;

namespace ForgeGatewayLib.Cli;

public sealed record GatewayCommandOptions(string? ConfigPath, string? MqttHost, int? MqttPort, double DurationSeconds, bool Dashboard, bool Help)
{
    public static GatewayCommandOptions Parse(string[] args)
    {
        string? path = null, host = null;
        int? port = null;
        double duration = 0;
        bool dashboard = false, help = false;
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => ++i < args.Length ? args[i] : throw new ArgumentException($"Missing value for {args[i - 1]}.");
            switch (args[i])
            {
                case "--help" or "-h" or "help": help = true; break;
                case "--config" or "-c": path = Next(); break;
                case "--mqtt-host": host = Next(); break;
                case "--mqtt-port":
                    if (!int.TryParse(Next(), CultureInfo.InvariantCulture, out var value) || value is < 1 or > 65535)
                        throw new ArgumentException("--mqtt-port must be between 1 and 65535.");
                    port = value; break;
                case "--duration" or "-d":
                    if (!double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out duration)
                        || !double.IsFinite(duration) || duration < 0 || duration > TimeSpan.MaxValue.TotalSeconds)
                        throw new ArgumentException("--duration must be finite and nonnegative.");
                    break;
                case "--dashboard": dashboard = true; break;
                default: throw new ArgumentException($"Unknown gateway option '{args[i]}'. Use --help.");
            }
        }
        return new(path, host, port, duration, dashboard, help);
    }
}
