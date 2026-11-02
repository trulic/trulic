using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A literal the slot types as an alias owes the landing proof as any other
/// value does (#751): <c>[]</c> at an alias whose check the build's constant
/// judge cannot decide on it is <c>TRULIC3020</c> at the literal where no
/// clause carries the rejection; one the judge decides needs no proof, and
/// one a clause carries owes none.
/// </summary>
public class LiteralLandingGateTests
{
    // The code is spelled out, not read from DiagnosticCodes, so the file
    // states the contract on its own.
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunModule);

    private readonly VerifyRun _run = SharedRun.Value;

    private static VerifyRun RunModule()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-literal-landing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Literal.trulic"), Module);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Module = """
        module Literal.Gate

        type Busy: List<Integer>
          check value.count(x => x > 0) > 0 rejects Idle("a busy list holds a positive item")

        type Positives: List<Integer>
          check value.all(x => x > 0) rejects NotPositive("every item is positive")

        shape BusyBox {
          V: Busy
        }

        pure Take(v: Busy): Integer
          verify "rows" { ([1]) == 1 }
        {
          return 1;
        }

        pure Unproven(n: Integer): Integer
          verify "rows" { (0) == 0 }
        {
          if (n > 0) {
            let annotated: Busy = [];
            return 1;
          }
          return 0;
        }

        pure Field(n: Integer): Integer
          verify "rows" { (0) == 0 }
        {
          if (n > 0) {
            let boxed = BusyBox { V: [] };
            return 1;
          }
          return 0;
        }

        pure Argument(n: Integer): Integer
          verify "rows" { (0) == 0 }
        {
          if (n > 0) {
            return Take([]);
          }
          return 0;
        }

        pure Judged(n: Integer): Integer
          verify "rows" { (0) == 0 }
        {
          let none: Positives = [];
          return n;
        }

        pure Carried(n: Integer): Integer
          rejects Busy.Idle
          verify "rows" {
            (0) == 0
            (1) rejects Busy.Idle
          }
        {
          if (n > 0) {
            let carried: Busy = [];
            return 1;
          }
          return 0;
        }
        """;

    private static int LineOf(string text)
    {
        var lines = Module.Replace("\r\n", "\n").Split('\n');
        return Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal)) + 1;
    }

    [Theory]
    [InlineData("let annotated: Busy = [];")]
    [InlineData("let boxed = BusyBox { V: [] };")]
    [InlineData("return Take([]);")]
    public void AnEmptyListTheJudgeCannotDecide_OwesTheProof(string landing)
    {
        var line = LineOf(landing);
        Assert.True(line > 0);
        var error = Assert.Single(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
        Assert.StartsWith("cannot prove that `[]` is a valid Busy", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("let none: Positives = [];")]
    [InlineData("let carried: Busy = [];")]
    public void AnEmptyListTheJudgeDecidesOrAClauseCarries_OwesNoProof(string landing)
    {
        var line = LineOf(landing);
        Assert.True(line > 0);
        Assert.DoesNotContain(_run.Diagnostics, d => d.Code == Unproven && d.Location.Line == line);
    }
}
