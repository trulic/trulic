using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// <c>trulic compile</c> takes time in proportion to a chain of calls or a nest of <c>match</c>. A stage that enters one
/// part of a level twice doubles its work with each level, so at 40 levels it does not end within the limit. Each
/// build is a process of its own, which the test can end.
/// </summary>
public sealed class LongChainTests
{
    private const int Levels = 40;

    [Theory]
    [InlineData("calls")]
    [InlineData("calls that take a lambda")]
    [InlineData("match over a chain")]
    [InlineData("match over a match")]
    public async Task ALongChain_Builds(string shape)
    {
        var filters = Repeated(i => $"\n    .filter(x => x != {i})");
        var removed = string.Join(", ", Enumerable.Range(0, Levels));
        var (parameter, body, rows) = shape switch
        {
            "calls" => ("xs: List<Integer>",
                $"return xs{Repeated(_ => "\n    .add(1)")}\n    .Length",
                $"([1]) == {Levels + 1}"),
            "calls that take a lambda" => ("xs: List<Integer>",
                $"return xs{filters}\n    .Length",
                $"([{removed}, 98, 99]) == 2"),
            "match over a chain" => ("xs: List<Integer>",
                $"return match xs{filters}\n    .Length {{ 2 => 100, other => other }}",
                $"([{removed}, 98, 99]) == 100\n    ([{removed}, 97, 98, 99]) == 3"),
            "match over a match" => ("n: Integer",
                $"return {Repeated(_ => "match ")}n{Repeated(i => $" {{ {i * 10} => {i * 10 + 10}, other => other }}")}",
                $"(0) == {Levels * 10}\n    (7) == 7"),
            _ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "no such shape"),
        };

        var (exit, output) = await CompileAsync(parameter, body, rows);

        Assert.True(exit == 0, output);
    }

    /// <summary>A name that no type has leaves the rest of the chain without a type, which each later link asks for.</summary>
    [Fact]
    public async Task ALongChainOfAnUnknownCall_GetsItsDiagnostics()
    {
        var (exit, output) = await CompileAsync(
            "text: String", $"return text{Repeated(_ => ".trimmed()")}.Length", "(\"a\") == 1");

        Assert.Equal(1, exit);
        Assert.Contains("Member call 'trimmed' is not a Trulic intrinsic or a known function", output);
    }

    /// <summary>The verifier looks for inputs that reach each arm no row takes. The list makes it ask Z3 too.</summary>
    [Fact]
    public async Task ALongMatchWithArmsNoRowTakes_ReportsEachArm()
    {
        var (exit, output) = await CompileAsync(
            "_xs: List<Integer>, n: Integer",
            $"return {Repeated(_ => "match ")}n{Repeated(_ => " { 1 => 1, other => other }")}",
            "([1], 1) == 1");

        Assert.Equal(1, exit);
        Assert.Equal(Levels, output.Split("ERR TRULIC3005").Length - 1);
        Assert.Equal(Levels, output.Split("ERR ").Length - 1);
    }

    private static string Repeated(Func<int, string> level) => string.Concat(Enumerable.Range(0, Levels).Select(level));

    private static async Task<(int ExitCode, string Output)> CompileAsync(string parameter, string body, string rows)
    {
        var directory = Directory.CreateTempSubdirectory("trulic-chain-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "trulic.json"), "{}");
            await File.WriteAllTextAsync(Path.Combine(directory, "Chain.trulic"), $$"""
                module Test.Chain

                pure Chain({{parameter}}): Integer
                {
                  {{body}}

                  verify "chain" {
                    {{rows}}
                  }
                }

                """);
            using var build = Process.Start(new ProcessStartInfo("dotnet", [typeof(CompileCommand).Assembly.Location, "compile"])
            {
                WorkingDirectory = directory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var output = Task.WhenAll(build.StandardOutput.ReadToEndAsync(), build.StandardError.ReadToEndAsync());
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            try
            {
                await build.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                build.Kill(entireProcessTree: true);
                Assert.Fail($"`trulic compile` did not end within a minute on {Levels} levels.");
            }
            return (build.ExitCode, string.Concat(await output));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
