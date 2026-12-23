using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary><c>trulic compile fix</c> deletes the <c>it</c> that starts a function's verify row (TRULIC2214) and
/// nothing else: labels, their order, comments and each <c>it</c> inside an expectation or a law stay.</summary>
[Collection("CliConsole")]
public sealed class LeadingSubjectFixTests : IDisposable
{
    private readonly string _dir;

    public LeadingSubjectFixTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-leading-it-" + Guid.NewGuid().ToString("N"));
        CliCommandHarness.MakeRoot(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void TheFix_DeletesOnlyTheLeadingIt_AndASecondRunChangesNothing()
    {
        var path = Path.Combine(_dir, "a.trulic");
        File.WriteAllText(path, """
            module M

            pure Add(a: Integer, b: Integer): Integer {
                return a + b

                verify "sums" {
                    it(b: 2, a: 1) == 3
                    it /* kept */ (a: 2, b: 2) == it(1, 3)
                    (a: 0, b: 0) == 0
                }
                verify "commutes" forall (a, b) where a < 1000 && a > -1000 && b < 1000 && b > -1000 {
                    it(a, b) == it(b, a)
                    assert it(a, b) - b == a
                }
            }
            """);
        Assert.NotEqual(0, CliCommandHarness.RunIn<CompileCommand>(_dir, "compile").ExitCode);

        Assert.Equal((0, "  fixed a.trulic (3 fix(es))\nFixed 1 of 1 file(s).\n"), CliCommandHarness.RunIn<CompileFixCommand>(_dir, "fix"));
        const string expected = """
            module M

            pure Add(a: Integer, b: Integer): Integer {
                return a + b

                verify "sums" {
                    (b: 2, a: 1) == 3
                    /* kept */
                    (a: 2, b: 2) == it(1, 3)
                    (a: 0, b: 0) == 0
                }
                verify "commutes" forall (a, b) where a < 1000 && a > -1000 && b < 1000 && b > -1000 {
                    (a, b) == it(b, a)
                    assert it(a, b) - b == a
                }
            }

            """;
        Assert.Equal(expected, File.ReadAllText(path).ReplaceLineEndings("\n"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), CliCommandHarness.RunIn<CompileFixCommand>(_dir, "fix"));
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_dir, "compile", "--no-explore");
        Assert.True(exit == 0, output);
    }
}
