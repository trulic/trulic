using System;
using System.Collections.Generic;
using System.IO;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// <see cref="CliApp.Arguments"/> names <c>compile</c>'s default command, so
/// Spectre never inserts it. These runs use the shipped command tree and the
/// shipped argument rewrite, as <c>Program</c> does.
/// <para>
/// Spectre has no issue for the misplaced insertion. The related upstream issue
/// is <see href="https://github.com/spectreconsole/spectre.console.cli/issues/82">spectre.console.cli#82</see>:
/// strict parsing inserts the same name as a missing option value. Remove the
/// rewrite when a released Spectre passes these tests without it.
/// </para>
/// </summary>
public sealed class CompileArgumentsTests : IDisposable
{
    private readonly string _root = CliCommandHarness.MakeRoot(
        Directory.CreateTempSubdirectory("trulic-compile-args-").FullName);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static TheoryData<string[], string[]> Rewrites => new()
    {
        { ["compile"], ["compile", "__default_command"] },
        { ["compile", "-v"], ["compile", "__default_command", "-v"] },
        { ["compile", "--report", "junit=a.xml", "--report", "trx=b.trx"],
            ["compile", "__default_command", "--report", "junit=a.xml", "--report", "trx=b.trx"] },
        { ["compile", "__default_command", "-v"], ["compile", "__default_command", "-v"] },
        { ["compile", "replay", "case.json"], ["compile", "replay", "case.json"] },
        { ["compile", "fix"], ["compile", "fix"] },
        { ["compile", "fix", "--check"], ["compile", "fix", "--check"] },
        { ["compile", "--help"], ["compile", "--help"] },
        { ["compile", "-h"], ["compile", "-h"] },
        { ["compile", "-?"], ["compile", "-?"] },
        { ["compile", "--report", "junit=a.xml", "--help"], ["compile", "--report", "junit=a.xml", "--help"] },
        { ["init", "--name", "compile"], ["init", "--name", "compile"] },
        { ["compare"], ["compare"] },
        { ["compare", "old", "new"], ["compare", "__default_command", "old", "new"] },
        { ["compare", "__default_command", "old", "new"], ["compare", "__default_command", "old", "new"] },
        { ["compare", "old", "new", "-?"], ["compare", "--help"] },
        { ["compare", "rules", "-h"], ["compare", "rules", "-h"] },
        { ["compare", "revisions", "--help"], ["compare", "revisions", "--help"] },
        { ["compare", "policy", "-h"], ["compare", "policy", "-h"] },
        { ["compare", "limits", "--help"], ["compare", "limits", "--help"] },
        { ["lsp"], ["lsp"] },
        { [], [] },
    };

    [Theory]
    [MemberData(nameof(Rewrites))]
    public void Arguments_SelectTheDefaultCommandOrKeepTheSubcommand(string[] args, string[] expected) =>
        Assert.Equal(expected, CliApp.Arguments(args));

    [Fact]
    public void AReplayCannotBeBlockedByAnEscalatedRowLabelWarning()
    {
        File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"diagnostics":{"TRULIC6006":"error"}}""");
        File.WriteAllText(Path.Combine(_root, "Rate.trulic"), """
            module Test.Rate
            pure Total(a: Integer, b: Integer): Integer {
              return a * 2 + b
              verify "low" { (1, 3) == 5 }
            }
            """);
        var build = Run("compile", "--explore-budget", "30");
        Assert.Equal(1, build.Exit);
        Assert.Contains("ERR TRULIC6006", build.Output, StringComparison.Ordinal);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(_root, ".trulic", "replays"), "*.json"));
        Assert.Equal(0, Run("compile", "replay", file).Exit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReplayChecksTheOriginalInputBeforeItTriesToReduceIt(bool workspace)
    {
        if (workspace) File.WriteAllText(Path.Combine(_root, "trulic.json"), """{"projects":["member"]}""");
        var root = workspace ? CliCommandHarness.MakeRoot(Directory.CreateDirectory(Path.Combine(_root, "member")).FullName) : _root;
        var source = Path.Combine(root, "Rate.trulic");
        File.WriteAllText(source, """
            module Test.Rate
            pure Double(n: Integer): Integer {
              return n * 2
              verify "one" { (1) == 2 }
            }
            """);
        var build = Run("compile", "--explore-budget", "30");
        Assert.Equal(1, build.Exit);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, ".trulic", "replays"), "*.json"));
        var path = Path.GetRelativePath(_root, file);
        Assert.Equal($"Replay with trulic compile replay \"{path}\"",
            Assert.Single(build.Output.Split('\n'), line => line.StartsWith("Replay with", StringComparison.Ordinal)));
        Assert.Equal((0, """
            Replay confirmed Test.Rate.Double, ArithmeticOverflow, case 3.
            Original input: n = 8262561698313054916
            Best input after 128 attempts: n = 4611686425495148281

            """), Run("compile", "replay", path));

        var json = File.ReadAllText(file);
        File.WriteAllText(file, json.Replace("8262561698313054916", "1", StringComparison.Ordinal));
        Assert.Equal((1, "Replay irreproducible. The original failure did not recur.\n"), Run("compile", "replay", path));
        File.WriteAllText(file, "{");
        Assert.Equal((1, "Replay incomplete. The case could not be checked.\n"), Run("compile", "replay", path));
        File.WriteAllText(file, json);
        File.AppendAllText(source, "\n");
        Assert.Equal((1, "Replay stale. The project or toolchain has changed.\n"), Run("compile", "replay", path));
    }

    [Fact]
    public void RepeatedReports_EachReachTheBuild()
    {
        var (exit, output) = Run("compile", "--report", "junit=a.xml", "--report", "trx=b.trx");

        Assert.Equal(Lf(
            $"""
              ERR TRULIC4014: The root '<root>' holds no .trulic file. Add a module under it, or check the exclude globs in '<root>{Path.DirectorySeparatorChar}trulic.json'.
            JUnit XML written: <root>{Path.DirectorySeparatorChar}a.xml
            TRX written: <root>{Path.DirectorySeparatorChar}b.trx
            Error: no .trulic file under the root; aborting the build.

            """),
            output);
        Assert.Equal(1, exit);
        Assert.True(File.Exists(Path.Combine(_root, "a.xml")));
        Assert.True(File.Exists(Path.Combine(_root, "b.trx")));
    }

    [Theory]
    [InlineData("bad0", "compile", "--report", "bad0=a.xml", "--report", "bad1=b.trx")]
    [InlineData("bad", "compile", "--report", "bad=a.xml")]
    [InlineData("bad", "compile", "-v", "--report", "bad=a.xml", "--report", "trx=b.trx")]
    [InlineData("bad", "compile", "--report", "trx=b.trx", "--report", "bad=a.xml", "-v")]
    public void AnUnknownReportKind_IsTheFirstOneGiven(string kind, params string[] args)
    {
        var (exit, output) = Run(args);

        Assert.Equal($"Error: Unknown --report kind '{kind}'. Valid: junit, trx, cobertura, proofs, diagnostics.\n", output);
        Assert.Equal(1, exit);
        Assert.Empty(Directory.GetFiles(_root, "*.xml"));
        Assert.Empty(Directory.GetFiles(_root, "*.trx"));
    }

    [Fact]
    public void AReportWithoutAValue_IsAParseError()
    {
        var (exit, output) = Run("compile", "--report");

        Assert.Equal(Lf(
            """

            Error: Option 'report' is defined but no value has been provided.

                   compile __default_command --report
                                             ^^^^^^^^ No value provided


            """),
            output);
        Assert.Equal(-1, exit);
    }

    /// <summary>A raw literal carries the checkout's line endings.</summary>
    private static string Lf(string text) => text.ReplaceLineEndings("\n");

    private (int Exit, string Output) Run(params string[] args)
    {
        var test = new TestConsole();
        test.Profile.Width = 1000;
        var stdout = new StringWriter();
        using var consoleScope = CliCommandHarness.UseConsole(test, stdout, stdout);
        using var start = CommandInput.StartIn(_root);
        var app = new CommandApp();
        app.Configure(config =>
        {
            CliApp.Configure(config);
            config.Settings.Console = test;
        });
        var exit = app.Run(CliApp.Arguments(args));
        var output = (test.Output + stdout).ReplaceLineEndings("\n").Replace(_root, "<root>", StringComparison.Ordinal);
        return (exit, output);
    }
}
