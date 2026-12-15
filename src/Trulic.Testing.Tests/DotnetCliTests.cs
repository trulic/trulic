using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// Every out-of-process fixture in this suite reads its child's output through
/// <see cref="DotnetCli.Run"/>, and a child that writes to both pipes is the
/// normal case: <c>dotnet build</c> and <c>dotnet pack</c> both do it.
/// <para>
/// Draining one pipe to the end before starting on the other stops for good
/// once the child writes past the other pipe's buffer. The failure is a CI run
/// that hangs with no diagnostic, which is worse than a red test, and it is the
/// second hang of this shape here — <see cref="DotnetCli"/> already disables
/// MSBuild node reuse for a different one.
/// </para>
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public class DotnetCliTests : IClassFixture<DotnetCliTests.NoisyChild>
{
    /// <summary>
    /// Past every platform's pipe buffer: 64 KiB on Linux, 4 KiB on Windows.
    /// The error stream is what the child floods, because that is the pipe the
    /// old read order left unattended.
    /// </summary>
    private const int ErrorBytes = 512 * 1024;

    private const int OutputBytes = 64 * 1024;

    /// <summary>
    /// Far above a healthy run, which takes about a second. On a regression the
    /// blocked read never returns, so the wait is what turns a hung suite into a
    /// failing test. The task it abandons holds a child process that is blocked
    /// writing to a pipe; both end when this test process exits and the pipe
    /// closes.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly NoisyChild _child;

    public DotnetCliTests(NoisyChild child) => _child = child;

    [Fact]
    public async Task Run_Reads_Both_Pipes_When_The_Child_Floods_Standard_Error()
    {
        Assert.True(_child.BuildSucceeded, _child.BuildLog);

        var run = Task.Run(() => DotnetCli.Run(
            $"\"{_child.Assembly}\" {ErrorBytes} {OutputBytes}", _child.OutputDirectory));

        var finished = await Task.WhenAny(run, Task.Delay(Patience));

        Assert.True(ReferenceEquals(finished, run),
            $"DotnetCli.Run did not return within {Patience.TotalSeconds:F0}s. The child "
            + $"wrote {ErrorBytes} bytes to standard error, which fills the pipe while the "
            + "parent is blocked draining standard output; neither side can then progress.");

        var result = await run;

        Assert.Equal(0, result.ExitCode);
        // Whole output, not a length: a read that drops or interleaves bytes
        // under load would still hit the right total.
        Assert.Equal(
            new string('O', OutputBytes) + new string('E', ErrorBytes), result.Output);
    }

    /// <summary>
    /// Builds the child once. It is an ordinary console application, so it
    /// needs no toolchain reference and no restore beyond the SDK.
    /// </summary>
    public sealed class NoisyChild
    {
        public NoisyChild()
        {
            var configuration = DotnetCli.Configuration;
            var directory = Path.GetFullPath(DotnetCli.Recorded("TrulicChildFixtureDirectory"));
            OutputDirectory = Path.Combine(directory, "bin", configuration, "net11.0");
            Assembly = Path.Combine(OutputDirectory, "NoisyChild.dll");

            // The build itself writes little, so it cannot fill a pipe — this
            // fixture does not depend on the behaviour under test.
            var build = DotnetCli.Run(
                $"build \"{Path.Combine(directory, "NoisyChild.csproj")}\" "
                + $"-c {configuration} --nologo",
                directory);
            BuildSucceeded = build.ExitCode == 0;
            BuildLog = build.Output;
        }

        public string OutputDirectory { get; }

        public string Assembly { get; }

        public bool BuildSucceeded { get; }

        public string BuildLog { get; }
    }
}
