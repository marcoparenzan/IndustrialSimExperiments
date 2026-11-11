namespace ForgeSimulationLib;

public static class ForgeSimCommandLine
{
    private const string DocumentedPrefix = "--Commands:Enabled=";

    public static string[] Normalize(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var normalized = new List<string>(arguments.Count);
        foreach (string argument in arguments)
        {
            if (argument.StartsWith(DocumentedPrefix, StringComparison.Ordinal))
            {
                normalized.Add("--commands-enabled");
                normalized.Add(argument[DocumentedPrefix.Length..]);
            }
            else
            {
                normalized.Add(argument);
            }
        }
        return [.. normalized];
    }
}
