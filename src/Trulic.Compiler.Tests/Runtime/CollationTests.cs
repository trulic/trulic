using System.Diagnostics;
using System.Xml.Linq;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public sealed class CollationTests
{
    [Fact]
    public async Task For_FailsLoudlyInEveryInvariantGlobalizationMode()
    {
        var mode = Environment.GetEnvironmentVariable("TRULIC_COLLATION_INVARIANT_CHILD");
        if (mode is not null)
        {
            if (mode == "runtime-switch")
                AppContext.SetSwitch("System.Globalization.Invariant", true);
            var error = Assert.Throws<PlatformNotSupportedException>(() => Collation.For("sv-SE"));
            Assert.Equal("Collation is unavailable in invariant globalization mode.", error.Message);
            return;
        }

        foreach (var invariantMode in new[] { "environment-one", "environment-true", "runtime-switch" })
        {
            var results = Directory.CreateTempSubdirectory("trulic-collation-child-");
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("vstest");
            start.ArgumentList.Add(GetType().Assembly.Location);
            start.ArgumentList.Add($"/TestCaseFilter:FullyQualifiedName={GetType().FullName}.{nameof(For_FailsLoudlyInEveryInvariantGlobalizationMode)}");
            start.ArgumentList.Add("/Logger:trx;LogFileName=child.trx");
            start.ArgumentList.Add("/ResultsDirectory:" + results.FullName);
            var settings = Path.Combine(results.FullName, "child.runsettings");
            File.WriteAllText(settings,
                "<RunSettings><RunConfiguration><TreatNoTestsAsError>true</TreatNoTestsAsError></RunConfiguration>" +
                "<xUnit><PreEnumerateTheories>false</PreEnumerateTheories></xUnit></RunSettings>");
            start.ArgumentList.Add("/Settings:" + settings);
            start.Environment.Remove("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT");
            if (invariantMode == "environment-one")
                start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
            else if (invariantMode == "environment-true")
                start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "true";
            start.Environment["TRULIC_COLLATION_INVARIANT_CHILD"] = invariantMode;
            using var child = Process.Start(start)!;
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            try
            {
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
                Assert.True(child.ExitCode == 0, $"{invariantMode}: {await output}{await errors}");
                AssertInvariantChildResult(XDocument.Load(Path.Combine(results.FullName, "child.trx")));
            }
            finally
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
                await Task.WhenAll(output, errors);
                results.Delete(recursive: true);
            }
        }
    }

    private static void AssertInvariantChildResult(XDocument document)
    {
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var root = Assert.IsType<XElement>(document.Root);
        var result = Assert.Single(root.Element(ns + "Results")!.Elements());
        Assert.Equal(ns + "UnitTestResult", result.Name);
        var name = typeof(CollationTests).FullName + "." + nameof(For_FailsLoudlyInEveryInvariantGlobalizationMode);
        Assert.Equal(name, result.Attribute("testName")?.Value);
        Assert.Equal("Passed", result.Attribute("outcome")?.Value);
        var definition = Assert.Single(root.Element(ns + "TestDefinitions")!.Elements());
        Assert.Equal(ns + "UnitTest", definition.Name);
        Assert.Equal(name, definition.Attribute("name")?.Value);
        Assert.Equal(result.Attribute("testId")?.Value, definition.Attribute("id")?.Value);
        Assert.Equal(result.Attribute("executionId")?.Value, definition.Element(ns + "Execution")?.Attribute("id")?.Value);
        Assert.Equal(typeof(CollationTests).FullName, definition.Element(ns + "TestMethod")?.Attribute("className")?.Value);
        Assert.Equal(nameof(For_FailsLoudlyInEveryInvariantGlobalizationMode), definition.Element(ns + "TestMethod")?.Attribute("name")?.Value);
        var entry = Assert.Single(root.Element(ns + "TestEntries")!.Elements());
        Assert.Equal(ns + "TestEntry", entry.Name);
        Assert.Equal(result.Attribute("testId")?.Value, entry.Attribute("testId")?.Value);
        Assert.Equal(result.Attribute("executionId")?.Value, entry.Attribute("executionId")?.Value);
        var summary = root.Element(ns + "ResultSummary")!;
        Assert.Equal("Completed", summary.Attribute("outcome")?.Value);
        var counters = summary.Element(ns + "Counters")!;
        var expected = new Dictionary<string, string>
        {
            ["total"] = "1", ["executed"] = "1", ["passed"] = "1", ["failed"] = "0", ["error"] = "0",
            ["timeout"] = "0", ["aborted"] = "0", ["inconclusive"] = "0", ["passedButRunAborted"] = "0",
            ["notRunnable"] = "0", ["notExecuted"] = "0", ["disconnected"] = "0", ["warning"] = "0",
            ["completed"] = "0", ["inProgress"] = "0", ["pending"] = "0",
        };
        Assert.Equal(expected.OrderBy(pair => pair.Key), counters.Attributes()
            .Select(attribute => new KeyValuePair<string, string>(attribute.Name.LocalName, attribute.Value))
            .OrderBy(pair => pair.Key));
    }

    [Fact]
    public void Ordinal_UsesUnicodeCodePointOrder()
    {
        var astral = "\U00010000";
        var bmp = "\uE000";
        Assert.Equal(
            new[] { bmp, astral },
            new[] { astral, bmp }.TrulicSortBy(x => x, Collation.Ordinal));
    }

    [Fact]
    public void From_RejectsNull() =>
        Assert.Throws<ArgumentNullException>(() => Collation.From(null!));

    [Fact]
    public async Task OwnedCollation_DisposalWaitsForAnActiveComparison_AndClosesOnce()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var closes = 0;
        var comparer = HostIcu.CreateNativeOrderingForTests(
            new IntPtr(1),
            (_, _, _, _, _) =>
            {
                entered.Set();
                release.Wait();
                return -1;
            },
            _ => Interlocked.Increment(ref closes));

        var collation = Collation.CreateOwnedForTests(comparer);
        var comparison = Task.Run(() => new[] { "b", "a" }.TrulicSortBy(x => x, collation).ToArray());
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        collation.Dispose();
        Assert.Equal(0, Volatile.Read(ref closes));

        release.Set();
        Assert.Equal(new[] { "b", "a" }, await comparison);
        Assert.Equal(1, Volatile.Read(ref closes));
        collation.Dispose();
        Assert.Equal(1, Volatile.Read(ref closes));
        Assert.Throws<ObjectDisposedException>(() => new[] { "a" }.TrulicSortBy(x => x, collation));
    }

    [Fact]
    public void From_IsCallerOwned_AndOrdinalRemainsShared()
    {
        var comparer = new DisposableComparer();
        var wrapped = Collation.From(comparer);

        wrapped.Dispose();

        Assert.Equal(0, comparer.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => new[] { "a" }.TrulicSortBy(x => x, wrapped));
        Collation.Ordinal.Dispose();
        Assert.Equal(new[] { "a" }, new[] { "a" }.TrulicSortBy(x => x, Collation.Ordinal));
    }

    [Fact]
    public void Loader_UsesUnsuffixedWindowsExports_AndTheDiscoveredLinuxMajor()
    {
        var windows = HostIcu.RequiredExportsForTests(windows: true, linuxPath: null);
        var linux = HostIcu.RequiredExportsForTests(windows: false, "/usr/lib/libicui18n.so.123.4");

        Assert.Equal(9, windows.Count);
        Assert.All(windows, name => Assert.DoesNotMatch("_[0-9]+$", name));
        Assert.Equal(windows.Select(name => name + "_123"), linux);
        var error = Assert.Throws<PlatformNotSupportedException>(() =>
            HostIcu.RequiredExportsForTests(windows: false, "/usr/lib/libicui18n.so"));
        Assert.Equal("The host ICU library version is unavailable.", error.Message);
    }

    [Theory]
    [InlineData("sv-SE", "Zed", "Åke")]
    [InlineData("en", "Åke", "Zed")]
    [InlineData("zh-u-co-pinyin", "陈", "李")]
    [InlineData("zh-u-co-stroke", "王", "张")]
    public void For_UsesTheRequestedHostOrder(string identifier, string first, string second)
    {
        using var collation = Collation.For(identifier);
        Assert.Equal(
            new[] { first, second },
            new[] { second, first }.TrulicSortBy(x => x, collation));
    }

    [Theory]
    [InlineData("zh-u-kf-upper-co-pinyin")]
    [InlineData("de-u-co-phonebk")]
    [InlineData("es-u-co-trad")]
    public void For_UsesIcuKeywordParsingAndAliases(string identifier)
    {
        using var collation = Collation.For(identifier);
        Assert.Equal(2, new[] { "b", "a" }.TrulicSortBy(x => x, collation).Count());
    }

    [Theory]
    [InlineData("xx-XX")]
    [InlineData("sv-u-co-fake")]
    [InlineData("sv-u-kf-upper-co-fake")]
    [InlineData("sv-SE-!")]
    [InlineData("en-u-co-")]
    [InlineData("!en")]
    public void For_RejectsMalformedOrUnavailableOrders(string identifier)
    {
        var error = Assert.Throws<ArgumentException>(() => Collation.For(identifier));
        Assert.Contains(identifier, error.Message, StringComparison.Ordinal);
    }

    private sealed class DisposableComparer : IComparer<string>, IDisposable
    {
        public int DisposeCount { get; private set; }
        public int Compare(string? x, string? y) => string.CompareOrdinal(x, y);
        public void Dispose() => DisposeCount++;
    }
}
