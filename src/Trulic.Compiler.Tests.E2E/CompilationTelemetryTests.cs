using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;

namespace Trulic.Compiler.Tests.E2E;

public sealed class CompilationTelemetryTests
{
    [Fact]
    public void Disabled_DoesNotCreateAScope()
    {
        if (Environment.GetEnvironmentVariable("CI_PERF_RECORDER_CONTRACT") != nameof(Disabled_DoesNotCreateAScope))
        {
            RunChild(nameof(Disabled_DoesNotCreateAScope));
            return;
        }
        Assert.Null(CompilationTelemetry.BeginAt(null, "off", "test"));
    }

    [Fact]
    public void UnwritableRoot_DoesNotChangeTheWorkload()
    {
        if (Environment.GetEnvironmentVariable("CI_PERF_RECORDER_CONTRACT") != nameof(UnwritableRoot_DoesNotChangeTheWorkload))
        {
            RunChild(nameof(UnwritableRoot_DoesNotChangeTheWorkload));
            return;
        }
        var file = Path.GetTempFileName();
        try { Assert.Null(CompilationTelemetry.BeginAt(file, "unwritable", "test")); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Enabled_RecordsOneAttributedInclusiveOperation()
    {
        if (Environment.GetEnvironmentVariable("CI_PERF_RECORDER_CONTRACT") != nameof(Enabled_RecordsOneAttributedInclusiveOperation))
        {
            RunChild(nameof(Enabled_RecordsOneAttributedInclusiveOperation));
            return;
        }
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            using (var scope = CompilationTelemetry.BeginAt(root, "contract-owner", "fallback"))
                Assert.NotNull(scope);
            var file = Assert.Single(Directory.GetFiles(root, "operations.*.tsv"));
            var row = Assert.Single(File.ReadAllLines(file)).Split('\t');
            Assert.Equal(7, row.Length);
            Assert.Equal("contract-owner", row[0]);
            Assert.Equal("CompilationTelemetryTests.Enabled_RecordsOneAttributedInclusiveOperation", row[1]);
            Assert.Equal(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), row[2]);
            Assert.Equal(Environment.CurrentManagedThreadId.ToString(System.Globalization.CultureInfo.InvariantCulture), row[3]);
            Assert.True(long.Parse(row[4], System.Globalization.CultureInfo.InvariantCulture) > 0);
            Assert.True(double.Parse(row[5], System.Globalization.CultureInfo.InvariantCulture) >= 0);
            Assert.True(long.Parse(row[6], System.Globalization.CultureInfo.InvariantCulture) >= 0);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ExhaustedRecorder_FailsOpen()
    {
        if (Environment.GetEnvironmentVariable("CI_PERF_RECORDER_CONTRACT") != nameof(ExhaustedRecorder_FailsOpen))
        {
            RunChild(nameof(ExhaustedRecorder_FailsOpen));
            return;
        }
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            // Only this isolated child changes the boundary fixture; no active host budget is reset.
            typeof(CompilationTelemetry).GetField("records", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, 32767);
            using (var scope = CompilationTelemetry.BeginAt(root, "last-record", "test")) Assert.NotNull(scope);
            Assert.Null(CompilationTelemetry.BeginAt(root, "exhausted", "test"));
            Assert.Single(File.ReadAllLines(Assert.Single(Directory.GetFiles(root, "operations.*.tsv"))));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static void RunChild(string method)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true, UseShellExecute = false,
        };
        var identity = $"{typeof(CompilationTelemetryTests).FullName}.{method}";
        foreach (var argument in new[] { "vstest", typeof(CompilationTelemetryTests).Assembly.Location, $"--TestCaseFilter:FullyQualifiedName={identity}", "--logger:trx;LogFileName=contract.trx", $"--ResultsDirectory:{root}" })
            start.ArgumentList.Add(argument);
        start.Environment["CI_PERF_RECORDER_CONTRACT"] = method;
        start.Environment.Remove("CI_PERF_HELPER_ROOT");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            if (!process.WaitForExit(120000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                Assert.Fail("Recorder contract child exceeded two minutes");
            }
            Assert.True(process.ExitCode == 0, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
            var report = XDocument.Load(Path.Combine(root, "contract.trx"));
            XNamespace ns = report.Root!.Name.Namespace;
            var row = Assert.Single(report.Descendants(ns + "UnitTestResult"));
            Assert.Equal(identity, (string?)row.Attribute("testName"));
            Assert.Equal("Passed", (string?)row.Attribute("outcome"));
            var counters = report.Descendants(ns + "Counters").Single();
            foreach (var name in new[] { "total", "executed", "passed" }) Assert.Equal("1", (string?)counters.Attribute(name));
            foreach (var attribute in counters.Attributes().Where(a => a.Name.LocalName is not ("total" or "executed" or "passed"))) Assert.Equal("0", attribute.Value);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
