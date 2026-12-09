using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

public sealed class CollationTests
{
    [Fact]
    public async Task For_FailsLoudlyInEveryInvariantGlobalizationMode()
    {
        var runtime = typeof(Collation).Assembly;
        var runtimeSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(runtime.Location)));
        var completed = 0;
        foreach (var mode in new[] { "environment-one", "environment-true", "runtime-switch" })
        {
            var child = await RunInvariantChildAsync(mode);
            Assert.True(child.ExitCode == 0, $"{mode}: {child.Output}{child.Error}");
            Assert.Equal(string.Empty, child.Error);
            Assert.NotEqual(Environment.ProcessId, child.ProcessId);
            Assert.Equal(JsonSerializer.Serialize(new
            {
                Mode = mode,
                child.ProcessId,
                InvariantEnvironment = mode switch { "environment-one" => "1", "environment-true" => "true", _ => (string?)null },
                ExceptionType = typeof(PlatformNotSupportedException).FullName,
                Message = "Collation is unavailable in invariant globalization mode.",
                RuntimePath = runtime.Location,
                RuntimeMvid = runtime.ManifestModule.ModuleVersionId,
                RuntimeSha256 = runtimeSha256,
            }) + Environment.NewLine, child.Output);
            completed++;
        }
        Assert.Equal(3, completed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    public async Task InvariantChild_RejectsMissingOrUnknownMode(string? mode)
    {
        var child = await RunInvariantChildAsync(mode);
        Assert.Equal(2, child.ExitCode);
        Assert.Equal(string.Empty, child.Output);
        Assert.Equal("Expected one invariant globalization mode." + Environment.NewLine, child.Error);
    }

    [Fact]
    public async Task InvariantChild_RejectsAnUnexpectedSuccessfulCollation()
    {
        var child = await RunInvariantChildAsync("environment-one", invariantEnvironment: false);
        Assert.Equal(1, child.ExitCode);
        Assert.Equal(string.Empty, child.Output);
        Assert.Equal("Collation.For unexpectedly returned in invariant globalization mode." + Environment.NewLine, child.Error);
    }

    private static async Task<(int ExitCode, string Output, string Error, int ProcessId)> RunInvariantChildAsync(
        string? mode, bool invariantEnvironment = true)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(Path.Combine(Path.GetDirectoryName(typeof(CollationTests).Assembly.Location)!, "Trulic.CollationChild.dll"));
        if (mode is not null) start.ArgumentList.Add(mode);
        start.Environment.Remove("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT");
        if (invariantEnvironment && mode == "environment-one")
            start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "1";
        else if (invariantEnvironment && mode == "environment-true")
            start.Environment["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "true";
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        try
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(1));
            return (child.ExitCode, await output, await errors, child.Id);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            await Task.WhenAll(output, errors);
        }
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
