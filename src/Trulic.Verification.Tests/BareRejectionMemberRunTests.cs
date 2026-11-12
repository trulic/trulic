using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The legal cells of <c>BareRejectionMemberTests</c>, compiled and run: a
/// member written without its error, in a function's check or a
/// <c>reject</c>, takes the error of the function's <c>rejects</c> clause
/// (language reference §3.15.4), and the emitted C# builds it. The rows then
/// pass. Before, the generated C# named the bare member and the host refused
/// it (TRULIC0001), except for the record literal (#535).
/// </summary>
public class BareRejectionMemberRunTests : IDisposable
{
    private readonly string _dir;

    public BareRejectionMemberRunTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-bare-reject-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private VerifyRun Run(string content)
    {
        File.WriteAllText(Path.Combine(_dir, "test.trulic"), content);
        return VerifyRunner.Run(_dir);
    }

    private static string Detail(VerifyRun run) =>
        string.Join("; ", run.Diagnostics.Select(d => $"{d.Code}:{d.Message}")
            .Concat(run.Results.Where(r => r.State != VerificationState.Verified).Select(r => $"{r.State}:{r.EntryName}:{r.Message}")));

    /// <param name="member">The error's one member.</param>
    /// <param name="form">The bare form the function writes.</param>
    /// <param name="row">The row's expectation, with its payload.</param>
    [Theory]
    [InlineData("check", "Zero", "Zero", "E.Zero")]
    [InlineData("check", "Neg(At: Integer)", "Neg(a)", "E.Neg(-1)")]
    [InlineData("check", "Range(Lo: Integer, Hi: Integer)", "Range { Lo: a, Hi: 0 }", "E.Range { Lo: -1, Hi: 0 }")]
    [InlineData("reject", "Zero", "Zero", "E.Zero")]
    [InlineData("reject", "Neg(At: Integer)", "Neg(a)", "E.Neg(-1)")]
    [InlineData("reject", "Range(Lo: Integer, Hi: Integer)", "Range { Lo: a, Hi: 0 }", "E.Range { Lo: -1, Hi: 0 }")]
    public void ABareMember_IsBuiltInTheClausesError(string position, string member, string form, string row)
    {
        var (check, body) = position == "check"
            ? ($"  check a >= 0 rejects {form}\n", "{ return a; }")
            : ("", $"{{\n  if (a < 0) {{\n    reject {form};\n  }}\n  return a;\n}}");
        // A second error that declares the same member: the clause decides.
        var name = member.Split('(')[0];
        var run = Run($$"""
            module Test.BareReject

            error E {
              {{member}}
            }

            error Other {
              {{name}}
            }

            pure F(a: Integer): Integer
              rejects E
            {{check}}  verify "f" {
                (1) == 1
                (2) == 2
                (-1) rejects {{row}}
              }
            {{body}}
            """);

        Assert.False(run.HasFailures, Detail(run));
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }
}
