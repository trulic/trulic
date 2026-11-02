using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// A guard restates a check only where each name the check reads names the
/// same declaration at the guard (Codex P1 on #1286). An imported alias's
/// <c>check Good(value)</c> reads its own module's <c>Good</c>; a module with a
/// <c>Good</c> of its own that guards <c>if (Good(n))</c> spells the same text
/// and means another function, so the landing is left to Z3, which does not
/// read the call, and stays <c>TRULIC3020</c>. In the alias's own module the
/// same guard names the same function and restates the check. Z3 reads the
/// call as no function of the module either, never as its own <c>Good</c>.
/// </summary>
public sealed class RestatedGuardIdentityTests
{
    private const string Unproven = "TRULIC3020";

    private static readonly Lazy<VerifyRun> SharedRun = new(RunAll);

    private static VerifyRun RunAll()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "trulic-restated-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "Lib.trulic"), Lib);
            File.WriteAllText(Path.Combine(tempDir, "App.trulic"), App);
            return VerifyRunner.Run(tempDir);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    private const string Lib = """
        module Rg.Lib

        pure Good(n: Integer): Boolean
          verify "good" {
            (1) == true
            (0) == false
          }
        {
          return n > 0;
        }

        type Pos: Integer
          check Good(value) rejects NotGood("a good number")

        pure Keep(n: Integer): Integer
          verify "keeps" {
            (3) == 3
            (0) == 0
          }
        {
          if (Good(n)) {
            let p: Pos = n;
            return p;
          }
          return 0;
        }
        """;

    private const string App = """
        module Rg.App

        import Rg.Lib { Pos }

        pure Good(n: Integer): Boolean
          verify "good" {
            (1) == true
            (100) == false
          }
        {
          return n < 100;
        }

        pure Make(n: Integer): Integer
          verify "makes" {
            (3) == 3
            (100) == 0
          }
        {
          if (Good(n)) {
            let p: Pos = n;
            return p;
          }
          return 0;
        }

        pure Below(n: Integer): Integer
          verify "below" {
            (5) == 0
          }
        {
          if (n < 0) {
            let q: Pos = n;
            return q;
          }
          return 0;
        }
        """;

    private static int LineIn(string source, string text) =>
        Array.FindIndex(source.Replace("\r\n", "\n").Split('\n'), l => l.Contains(text, StringComparison.Ordinal)) + 1;

    private static Trulic.Compiler.Diagnostics.Diagnostic UnprovenAt(string module, string source, string text) =>
        Assert.Single(SharedRun.Value.ModuleDiagnostics,
            d => d.ModuleName == module && d.Diagnostic.Code == Unproven
                && d.Diagnostic.Location.Line == LineIn(source, text)).Diagnostic;

    private static bool UnprovenIn(string module) =>
        SharedRun.Value.ModuleDiagnostics.Any(d => d.ModuleName == module && d.Diagnostic.Code == Unproven);

    [Fact]
    public void AGuardSpelledLikeTheCheck_ThatNamesAnotherFunction_IsLeftToZ3()
    {
        var error = UnprovenAt("Rg.App", App, "let p: Pos = n;");
        Assert.Contains("Pos", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Nor does Z3 read the check's call as the module's own
    /// <c>Good</c>: under <c>n &lt; 0</c> that one holds and the alias's does
    /// not, so the landing is not proven.</summary>
    [Fact]
    public void AChecksCall_IsNotReadAsTheLandingModulesFunctionOfTheSameName()
    {
        var error = UnprovenAt("Rg.App", App, "let q: Pos = n;");
        Assert.Contains("Good", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSameGuard_InTheChecksOwnModule_RestatesIt()
    {
        Assert.False(UnprovenIn("Rg.Lib"),
            string.Join("\n", SharedRun.Value.ModuleDiagnostics.Where(d => d.ModuleName == "Rg.Lib").Select(d => d.Diagnostic.Message)));
    }
}
