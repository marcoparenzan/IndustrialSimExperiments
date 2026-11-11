using System.Diagnostics;
using Xunit;
namespace ForgeAppTests;
internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> condition, string description, TimeSpan? timeout = null)
    {
        var clock = Stopwatch.StartNew(); var limit = timeout ?? TimeSpan.FromSeconds(8);
        while (!condition() && clock.Elapsed < limit) await Task.Delay(20);
        Assert.True(condition(), $"Timed out after {limit}: {description}");
    }
}
