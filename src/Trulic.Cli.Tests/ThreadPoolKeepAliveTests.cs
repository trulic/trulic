using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Every host that runs generated code keeps its thread-pool threads, so no
/// thread that ran code from a collectible load context exits after the unload
/// (ADR-0043). The setting lives once in <c>src/Directory.Build.props</c>.
/// </summary>
public class ThreadPoolKeepAliveTests
{
    private const string Setting = "System.Threading.ThreadPool.ThreadTimeoutMs";

    [Fact]
    public void TheTestHost_KeepsItsThreadPoolThreads() =>
        Assert.Equal("-1", AppContext.GetData(Setting)?.ToString());

    [Fact]
    public void EveryRuntimeConfigInTheOutput_KeepsThreadPoolThreads()
    {
        var configs = Directory.GetFiles(AppContext.BaseDirectory, "*.runtimeconfig.json");

        // The trulic tool is the host that ships; the scan must reach it.
        Assert.Contains(configs, c => Path.GetFileName(c) == "trulic.runtimeconfig.json");

        var wrong = configs
            .Select(c => (Name: Path.GetFileName(c), Value: TimeoutIn(c)))
            .Where(c => c.Value != -1)
            .Select(c => $"{c.Name}: {Setting} is {c.Value?.ToString() ?? "absent"}")
            .ToArray();
        Assert.True(wrong.Length == 0, string.Join("\n", wrong));
    }

    private static int? TimeoutIn(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("configProperties", out var props)
            && props.TryGetProperty(Setting, out var value)
                ? value.GetInt32()
                : null;
    }
}
