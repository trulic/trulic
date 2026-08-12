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

    /// <summary>
    /// The silence half: one declaration reached by two different routes stays
    /// one channel. A predicate that refuses a SHARED channel is worse than the
    /// defect, because it refuses programs that compile and run today.
    /// </summary>
    [Theory]
    [InlineData("selective-import", "import Cx.Lib { Risky, E }")]
    [InlineData("unfiltered-import", "import Cx.Lib")]
    [InlineData("aliased-import", "import Cx.Lib as Vendor { Risky, E }")]
    public void TheCalleesOwnChannel_ImportedByTheCaller_IsAccepted(string route, string importLine)
    {
        var app = Parse($$"""
            module Cx.App

            {{importLine}}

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

        Assert.DoesNotContain(
            result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error),
            d => d.Code == DiagnosticCodes.IncompatibleRejection
                 || d.Code == DiagnosticCodes.UnhandledRejection);
        Assert.True(
            result.Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error),
            $"{route}: expected a clean analysis, got:\n"
            + string.Join(
                System.Environment.NewLine,
                result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Code}: {d.Message}")));
    }
}
