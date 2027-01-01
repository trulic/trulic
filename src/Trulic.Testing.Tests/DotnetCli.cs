using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Trulic.Compiler.Config;

namespace Trulic.Testing.Tests;

/// <summary>
/// Runs the .NET CLI out of process. Two properties of this package live in
/// MSBuild and NuGet, where no in-process test can see them: the adopter's
/// project needs no source file, and an application that found no manifest must
/// not exit clean.
/// </summary>
internal static class DotnetCli
{
    /// <summary>
    /// A value the test project recorded at build time.
    /// </summary>
    public static string Recorded(string key)
    {
        var value = CustomAttributeExtensions
            .GetCustomAttributes<AssemblyMetadataAttribute>(typeof(DotnetCli).Assembly)
            .FirstOrDefault(a => a.Key == key)
            ?.Value;
        Xunit.Assert.False(string.IsNullOrEmpty(value),
            $"the test project must record {key}");
        return value!;
    }

    /// <summary>
    /// The configuration this suite was built in. A fixture that built in
    /// another one would drag a second configuration of the whole toolchain
    /// through every run.
    /// </summary>
    public static string Configuration => Recorded("TrulicBuildConfiguration");

    // The child names its working directory after it resolves links such as /var on macOS.
    public static string CreateWorkingDirectory(string prefix) =>
        ProjectFolders.Canonical(Directory.CreateTempSubdirectory(prefix).FullName);

    public static ProcessRun Run(string arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(Muxer(), arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // The fixture's projects sit outside the solution on purpose, so an
        // inherited MSBuild environment would point them at this run's own
        // build state.
        foreach (var name in new[]
        {
            "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBuildLoadMicrosoftTargetsReadOnly",
        })
        {
            info.Environment.Remove(name);
        }

        // In a GitHub workflow the CLI writes colors and annotations, also to a pipe.
        info.Environment.Remove("GITHUB_ACTIONS");
        info.Environment.Remove("GITHUB_STEP_SUMMARY");

        // A reused MSBuild node outlives the command and inherits the redirected
        // pipes, so reading to the end of the output never returns. The whole
        // test run hangs, with no failure to read.
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("could not start the .NET CLI");

        // Both pipes are read at the same time. Reading one to the end first
        // stops for good as soon as the child writes past the other pipe's
        // buffer: the child blocks on that write, so it never exits, so the
        // first read never reaches end of file. `dotnet build` and
        // `dotnet pack` write plenty to both.
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        Task.WaitAll(standardOutput, standardError);
        process.WaitForExit();

        var output = new StringBuilder();
        output.Append(standardOutput.Result);
        output.Append(standardError.Result);

        return new ProcessRun(process.ExitCode, output.ToString());
    }

    /// <summary>
    /// The muxer running this test. MSBuild records it, and the fallbacks cover
    /// a host that did not.
    /// </summary>
    private static string Muxer()
    {
        var recorded = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(recorded) && File.Exists(recorded)) return recorded;

        var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrEmpty(root))
        {
            foreach (var name in new[] { "dotnet", "dotnet.exe" })
            {
                var candidate = Path.Combine(root, name);
                if (File.Exists(candidate)) return candidate;
            }
        }

        var host = Environment.ProcessPath;
        if (host is not null
            && Path.GetFileNameWithoutExtension(host)
                .Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return host;
        }

        return "dotnet";
    }
}

internal sealed record ProcessRun(int ExitCode, string Output);
