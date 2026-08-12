using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Rejection compatibility is decided by the error DECLARATION each side names,
/// not by the name (#714). Two modules may each declare <c>error E</c>: the
/// spellings agree and the types do not, so a caller whose channel is a
/// different declaration cannot carry the callee's rejection. No emit of such a
/// program compiles, in either direction — propagating hands one module's error
/// to the other's channel, and declining leaves a <c>Result</c> where the value
/// belongs — so the refusal belongs to analysis.
/// <para>
/// The route each side takes to its channel is crossed in
/// <c>QualifiedRejectingCallE2ETests</c>'s channel-identity grid, which runs the
/// same analysis over every cell. These tests pin the diagnostic itself: the
/// code, the two declaring modules in the message, and the location.
/// </para>
/// </summary>
public class RejectionChannelIdentityTests
{
    private const string LibDeclaringItsOwnError = """
        module Cx.Lib

        /// The library's own failure.
        error E {
          Bad(Why: String)
        }

        /// Refuses negatives.
        pure Risky(n: Integer): Integer
          rejects E
          verify "doubles a non-negative number" {
            (2) == 4
            (-1) rejects E.Bad
          }
        {
          if (n < 0) {
            reject E.Bad("negative");
          }
          return n * 2;
        }
        """;

    private static ModuleDecl Parse(string source) => TrulicParser.Parse(source);

    [Fact]
    public void AForeignNamesakeChannel_IsRefused_WithBothDeclaringModulesNamed()
    {
        var app = Parse("""
            module Cx.App

            import Cx.Lib { Risky }

            /// The app's own failure, sharing the name with Cx.Lib.E.
            error E {
              Bad(Why: String)
            }

            /// Adds one to a doubled number.
            pure Bump(n: Integer): Integer
              rejects E
              verify "bumps a non-negative number" {
                (2) == 5
              }
            {
              let safe = Lib.Risky(n);
              return safe + 1;
            }
            """);

        var result = SemanticAnalyzer.Analyze([Parse(LibDeclaringItsOwnError), app]);

        var refusal = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.IncompatibleRejection);
        Assert.Contains("Cx.App.E", refusal.Message, System.StringComparison.Ordinal);
        Assert.Contains("Cx.Lib.E", refusal.Message, System.StringComparison.Ordinal);
        Assert.Contains("Lib.Risky", refusal.Message, System.StringComparison.Ordinal);
        Assert.True(refusal.Location.Line > 0 && refusal.Location.Column > 0);
    }

    [Fact]
    public void AProjectionHandler_WithAForeignNamesakeChannel_IsRefused()
    {
        var app = Parse("""
            module Cx.App

            import Cx.Lib { Risky }

            /// The app's own failure, sharing the name with Cx.Lib.E.
            error E {
              Bad(Why: String)
            }

            /// Events the ledger folds.
            union Ev {
              Tick(N: Integer)
            }

            /// The folded total.
            shape Ledger {
              Total: Integer
            }

            projection Ledger handles Ev rejects E {
              init {
                Total: 0,
              }

              when Tick(evt) {
                let d = Lib.Risky(evt.N);
                return state with { Total: state.Total + d };
              }

              verify "adds a doubled tick" {
                [
                  Ev.Tick { N: 2 },
                ] is { Total: 4 }
              }
            }
            """);

        var result = SemanticAnalyzer.Analyze([Parse(LibDeclaringItsOwnError), app]);

        var refusal = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.IncompatibleRejection);
        Assert.Contains("Cx.App.E", refusal.Message, System.StringComparison.Ordinal);
        Assert.Contains("Cx.Lib.E", refusal.Message, System.StringComparison.Ordinal);
        Assert.True(refusal.Location.Line > 0 && refusal.Location.Column > 0);
    }

    /// <summary>The caller that imports the library's channel and calls it, with
    /// <paramref name="rejects"/> off for the vacuity check below.</summary>
    private static string Caller(string importLine, string call, bool rejects) => $$"""
        module Cx.App

        {{importLine}}

        /// Adds one to a doubled number.
        pure Bump(n: Integer): Integer
        {{(rejects ? """
            rejects E
            verify "bumps a non-negative number" {
              (2) == 5
            }
          """ : "  verify \"bumps a number\" { (2) == 5 }")}}
        {
          let safe = {{call}}(n);
          return safe + 1;
        }
        """;

    /// <summary>
    /// The silence half: one declaration reached by any import route stays one
    /// channel. A predicate that refuses a SHARED channel is worse than the
    /// defect, because it refuses programs that compile and run today.
    /// <para>
    /// Silence proves nothing on its own — a call the resolver never binds is
    /// silent too. So each route is measured TWICE: with the caller's contract,
    /// which must be clean, and without it, which must be TRULIC2027. The second
    /// half is what says the call site was seen at all.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("bare-call", "import Cx.Lib { Risky, E }", "Risky")]
    [InlineData("selective-import", "import Cx.Lib { Risky, E }", "Lib.Risky")]
    [InlineData("unfiltered-import", "import Cx.Lib", "Lib.Risky")]
    [InlineData("aliased-import", "import Cx.Lib as Vendor { Risky, E }", "Vendor.Risky")]
    public void TheCalleesOwnChannel_ImportedByTheCaller_IsAccepted(
        string route, string importLine, string call)
    {
        var lib = Parse(LibDeclaringItsOwnError);

        var accepted = SemanticAnalyzer.Analyze(
            [lib, Parse(Caller(importLine, call, rejects: true))]).Diagnostics;
        Assert.True(
            accepted.All(d => d.Severity != DiagnosticSeverity.Error),
            $"{route}: expected a clean analysis, got:\n" + Report(accepted));

        var uncontracted = SemanticAnalyzer.Analyze(
            [Parse(LibDeclaringItsOwnError), Parse(Caller(importLine, call, rejects: false))])
            .Diagnostics;
        Assert.True(
            uncontracted.Any(d => d.Code == DiagnosticCodes.UnhandledRejection),
            $"{route}: the call must be SEEN as a rejecting call, or the clean run above "
            + $"says nothing. Diagnostics without the contract:\n" + Report(uncontracted));
    }

    private static string Report(IEnumerable<Diagnostic> diagnostics) =>
        string.Join(
            System.Environment.NewLine,
            diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"  {d.Code}: {d.Message}"));
}
