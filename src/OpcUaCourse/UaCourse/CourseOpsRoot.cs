namespace UaCourse;

public static class CourseOpsRoot
{
    public static string Resolve()
    {
        var configured = Environment.GetEnvironmentVariable("FORGE_OPS_ROOT");
        if (!string.IsNullOrWhiteSpace(configured)) return Validate(configured);
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
            {
                var candidate = Path.Combine(folder.FullName, "ops");
                if (IsRoot(candidate)) return candidate;
            }
        return Validate(DevelopmentRoot());
    }
    private static string DevelopmentRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../../ops"));
    private static bool IsRoot(string root) => new[] { "reactor", "water" }.All(name => File.Exists(Path.Combine(root, "machines", name, "machine.m")));
    private static string Validate(string root) => IsRoot(root) ? Path.GetFullPath(root)
        : throw new DirectoryNotFoundException($"Course scripts reactor/water missing under '{root}'. Set FORGE_OPS_ROOT to the external ops directory.");
}
