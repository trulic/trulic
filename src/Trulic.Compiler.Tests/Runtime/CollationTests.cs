using System.Diagnostics;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Runtime;

public sealed class CollationTests
{
    [Fact]
    public void For_FailsLoudlyInAnInvariantGlobalizationProcess()
    {
        if (Environment.GetEnvironmentVariable("TRULIC_COLLATION_INVARIANT_CHILD") == "1")
        {
            var error = Assert.Throws<PlatformNotSupportedException>(() => Collation.For("sv-SE"));
            Assert.Equal("Collation is unavailable in invariant globalization mode.", error.Message);
            return;
        }

        var project = Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Trulic.Compiler.Tests.csproj");
        var start = new ProcessStartInfo("dotnet")
        {
            Arguments = $"test \"{project}\" --no-build -c Release --filter FullyQualifiedName={GetType().FullName}.{nameof(For_FailsLoudlyInAnInvariantGlobalizationProcess)}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        start.Environment["TRULIC_COLLATION_INVARIANT_CHILD"] = "1";
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEnd() + child.StandardError.ReadToEnd();
        child.WaitForExit();
        Assert.True(child.ExitCode == 0, output);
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
    public async Task NativeHandle_DisposalWaitsForAnActiveComparison_AndClosesOnce()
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

        var comparison = Task.Run(() => comparer.Compare("a", "b"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        comparer.Dispose();
        Assert.Equal(0, Volatile.Read(ref closes));

        release.Set();
        Assert.Equal(-1, await comparison);
        Assert.Equal(1, Volatile.Read(ref closes));
        comparer.Dispose();
        Assert.Equal(1, Volatile.Read(ref closes));
        Assert.Throws<ObjectDisposedException>(() => comparer.Compare("a", "b"));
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
        Assert.Equal(
            new[] { first, second },
            new[] { second, first }.TrulicSortBy(x => x, Collation.For(identifier)));
    }

    [Theory]
    [InlineData("xx-XX")]
    [InlineData("sv-u-co-fake")]
    [InlineData("sv-SE-!")]
    [InlineData("en-u-co-")]
    [InlineData("!en")]
    public void For_RejectsMalformedOrUnavailableOrders(string identifier)
    {
        var error = Assert.Throws<ArgumentException>(() => Collation.For(identifier));
        Assert.Contains(identifier, error.Message, StringComparison.Ordinal);
    }
}
