using System;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Text.Json;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Every host runs the server garbage collector (#1014). The compiler, the
/// mutation step and the test hosts allocate on every core at once; the
/// setting lives once in <c>src/Directory.Build.props</c>.
/// </summary>
public class ServerGcTests
{
    private const string Setting = "System.GC.Server";

    // On one logical CPU the runtime always runs the workstation collector,
    // whatever the configuration says; the runtime-config test below still
    // holds the setting there.
    [Fact]
    public void TheTestHost_RunsTheServerCollector() =>
        Assert.True(GCSettings.IsServerGC || Environment.ProcessorCount == 1);

    [Fact]
    public void EveryRuntimeConfigInTheOutput_AsksForTheServerCollector()
    {
        var configs = Directory.GetFiles(AppContext.BaseDirectory, "*.runtimeconfig.json");

        // The trulic tool is the host that ships; the scan must reach it.
        Assert.Contains(configs, c => Path.GetFileName(c) == "trulic.runtimeconfig.json");

        var wrong = configs
            .Select(c => (Name: Path.GetFileName(c), Value: ServerIn(c)))
            .Where(c => c.Value != true)
            .Select(c => $"{c.Name}: {Setting} is {c.Value?.ToString() ?? "absent"}")
            .ToArray();
        Assert.True(wrong.Length == 0, string.Join("\n", wrong));
    }

    private static bool? ServerIn(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("configProperties", out var props)
            && props.TryGetProperty(Setting, out var value)
                ? value.GetBoolean()
                : null;
    }
}
