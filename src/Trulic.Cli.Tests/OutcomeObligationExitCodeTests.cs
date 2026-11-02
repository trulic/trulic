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
    private const string Untaken = """
        module Test.Sign

        pure Sign(n: Integer): Integer
            verify "positive" {
                (5) == 1
            }
        {
            if (n < 0) {
                return -1;
            }
            return 1;
        }
        """;

    private string Workspace(string source, string config)
    {
        var input = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(input);
        File.WriteAllText(Path.Combine(input, "Module.trulic"), source + "\n");
        File.WriteAllText(Path.Combine(input, "trulic.json"), config);
        return input;
    }

    private const string Diagnostic =
        "TRULIC3005 Module.trulic(8,16): Sign: then branch of `if (n < 0)` (line 8) is reached by no verify row. The inputs (n = -1000) reach it: `trulic compile fix` adds the row `(-1000) == ___`, and the expected value is yours to state";

    /// <summary>The diagnostic lines of the output, and its last line: the
    /// summary table between them carries a timing. The console wraps a
    /// diagnostic wider than it at a space, so a line that follows one and
    /// does not start with the indent is read back onto it.</summary>
    private static string[] DiagnosticsAndVerdict(string output)
    {
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var diagnostics = new List<string>();
        var inDiagnostic = false;
        foreach (var line in lines)
        {
            if (line.StartsWith("  ERR ", StringComparison.Ordinal) || line.StartsWith("  WRN ", StringComparison.Ordinal))
            {
                diagnostics.Add(line);
                inDiagnostic = true;
            }
            else if (inDiagnostic && line.Length > 0 && !line.StartsWith(' ') && !line.StartsWith('╭'))
            {
                diagnostics[^1] += line;
            }
            else
            {
                inDiagnostic = false;
            }
        }
        return [.. diagnostics, lines[^1]];
    }

    [Fact]
    public void Compile_ExitsNonZero_AndNamesTheOutcome()
    {
        var input = Workspace(Untaken, "{}");

        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(input, "compile");

        Assert.Equal(1, exit);
        Assert.Equal([$"  ERR {Diagnostic}", "Build failed."], DiagnosticsAndVerdict(output));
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
        Assert.Equal([$"  WRN {Diagnostic}", "Build passed."], DiagnosticsAndVerdict(output));
    }
}
