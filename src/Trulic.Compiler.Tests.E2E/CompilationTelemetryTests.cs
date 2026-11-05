namespace Trulic.Compiler.Tests.E2E;

public sealed class CompilationTelemetryTests
{
    [Fact]
    public void Disabled_DoesNotCreateAScope() => Assert.Null(CompilationTelemetry.BeginAt(null, "off", "test"));

    [Fact]
    public void UnwritableRoot_DoesNotChangeTheWorkload()
    {
        var file = Path.GetTempFileName();
        try { Assert.Null(CompilationTelemetry.BeginAt(file, "unwritable", "test")); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Enabled_RecordsOneAttributedInclusiveOperation()
    {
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
}
