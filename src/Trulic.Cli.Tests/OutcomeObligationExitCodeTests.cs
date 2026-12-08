using System;
using System.IO;
using System.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The outcome obligation fails the build (#302): <c>trulic compile</c> exits
/// non-zero on a body outcome no verify row takes, and names the outcome. It
/// stays in band 3 and overridable, so a project that lowers TRULIC3005 to a
/// warning in <c>trulic.json</c> builds, and still sees it.
/// </summary>
[Collection("CliConsole")]
public sealed class OutcomeObligationExitCodeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trulic-3005-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>One row, which takes the false side of the `if` and leaves its
    /// then branch untaken. Formatted, so the outcome is the only diagnostic.</summary>
    private static readonly string Untaken = """
        module Test.Sign

        pure Sign(n: Integer): Integer
            verify "positive" {
                (0) == 1
            }
        {
            if (n < 0) {
                return -1;
            } else {
                return 1;
            }
        }
        """.ReplaceLineEndings("\n");

    private string Workspace(string source, string config)
    {
        var input = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), source + "\n");
        File.WriteAllText(Path.Combine(input, "trulic.json"), config);
        return input;
    }

    private static void AssertOutcomeDiagnostic(string severity, string verdict, string output)
    {
        var lines = CliCommandHarness.DiagnosticsAndVerdict(output).ToArray();
        Assert.Equal(2, lines.Length);
        var match = System.Text.RegularExpressions.Regex.Match(
            lines[0],
            $@"^  {severity} TRULIC3005 Module\.trulic\(8,16\): Sign: then branch of `if \(n < 0\)` \(line 8\) is reached by no verify row\. The inputs \(n = (-?\d+)\) reach it: `trulic compile fix` adds the row `\(\1\) == ___`, and the expected value is yours to state$");
        Assert.True(match.Success, $"Unexpected diagnostic:\n{lines[0]}");
        Assert.True(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) < 0);
        Assert.Equal(verdict, lines[1]);
    }

    [Fact]
    public void Compile_ExitsNonZero_AndNamesTheOutcome()
    {
        var input = Workspace(Untaken, "{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.Equal(1, exit);
        AssertOutcomeDiagnostic("ERR", "Build failed.", output);
    }

    /// <summary>
    /// The obligation is overridable like the rest of band 3: lowered to a
    /// warning, the same untaken outcome is reported and the build passes.
    /// Without this, the assertion above would also pass if TRULIC3005 had
    /// been locked.
    /// </summary>
    [Fact]
    public void LoweredToAWarning_TheBuildPasses_AndStillNamesTheOutcome()
    {
        var input = Workspace(Untaken, """{ "diagnostics": { "TRULIC3005": "warning" } }""");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.Equal(0, exit);
        AssertOutcomeDiagnostic("WRN", "Build passed.", output);
    }
}
