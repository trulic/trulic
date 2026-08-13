using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Rejection compatibility is decided by the error DECLARATION each side names,
/// not by the name (#714). Two modules may each declare <c>error E</c>. The
/// spellings agree and the types do not. A caller whose channel is a different
/// declaration cannot carry the callee's rejection.
/// <para>
/// The refusal belongs to analysis, because no emit of such a program compiles.
/// Propagation hands one module's error to the other's channel. A decline leaves
/// a <c>Result</c> where the value belongs.
/// </para>
/// <para>
/// The route each side takes to its channel is crossed in
/// <c>QualifiedRejectingCallE2ETests</c>'s channel-identity grid. That grid runs
/// the same analysis over every cell. These tests pin the diagnostic itself: the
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
    /// A type alias can never name a rejection channel. The clause must name an
    /// error declaration or a built-in error, so an alias over an error is
    /// TRULIC2004 on both routes to it.
    /// <para>
    /// This is the PREMISE the channel comparison rests on. That comparison
    /// declines whenever a side resolves to no variant domain, and an alias is
    /// one such side. Nothing reaches it, and this test is what says so — if the
    /// refusal below ever stops firing, the decline needs re-reading.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("imported-error", """
        module Cx.App

        import Cx.Lib { Risky, E }

        /// Renames the library's failure.
        type Fault: E

        /// Adds one to a doubled number.
        pure Bump(n: Integer): Integer
          rejects Fault
          verify "bumps a non-negative number" {
            (2) == 5
          }
        {
          let safe = Lib.Risky(n);
          return safe + 1;
        }
        """)]
    [InlineData("local-error", """
        module Cx.App

        import Cx.Lib { Risky }

        /// The app's own failure.
        error E {
          Bad(Why: String)
        }

        /// Renames it.
        type Fault: E

        /// Adds one to a doubled number.
        pure Bump(n: Integer): Integer
          rejects Fault
          verify "bumps a non-negative number" {
            (2) == 5
          }
        {
          let safe = Lib.Risky(n);
          return safe + 1;
        }
        """)]
    public void AnAliasNamedChannel_IsRefused_BeforeAnyChannelComparison(string route, string app)
    {
        var result = SemanticAnalyzer.Analyze([Parse(LibDeclaringItsOwnError), Parse(app)]);

        var refusal = Assert.Single(
            result.Diagnostics, d => d.Code == DiagnosticCodes.TypeMismatch);
        Assert.Contains("Fault", refusal.Message, System.StringComparison.Ordinal);
        Assert.Contains("not an error declaration", refusal.Message, System.StringComparison.Ordinal);
        Assert.True(
            refusal.Location.Line > 0 && refusal.Location.Column > 0,
            $"{route}: the refusal must point at the clause");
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
    /// The QUALIFIERS that name one import, from the rule in
    /// <c>docs/language-reference.md</c> §"Qualified names". The three spellings
    /// are the <c>as</c> alias when one is written, the module path's last
    /// segment, and the full dotted path. An alias ADDS a spelling. It does not
    /// replace the other two.
    /// </summary>
    private static IEnumerable<string> Qualifiers(string modulePath, string? alias)
    {
        if (alias is not null)
            yield return alias;
        yield return modulePath.Split('.')[^1];
        yield return modulePath;
    }

    /// <summary>
    /// Import form crossed with call spelling, derived from the documented rule
    /// above rather than listed by hand. A new import form therefore crosses
    /// every spelling with no cell added here.
    /// </summary>
    public static IEnumerable<object[]> ImportSpellings()
    {
        foreach (var (form, alias) in new (string, string?)[]
                 { ("plain-import", null), ("aliased-import", "Vendor") })
        {
            var importLine = "import Cx.Lib" + (alias is null ? "" : " as " + alias);
            yield return [form, "bare", importLine, "Risky"];
            foreach (var qualifier in Qualifiers("Cx.Lib", alias))
                yield return [form, qualifier, importLine, $"{qualifier}.Risky"];
        }
    }

    /// <summary>
    /// A call through any spelling of its import is one call, and the rejection
    /// obligation follows it. Writing an <c>as</c> alias used to switch the
    /// obligation off for the other two spellings (#714 review). The caller then
    /// carried an unhandled rejection with no diagnostic.
    /// <para>
    /// Each spelling is measured TWICE, because silence proves nothing on its
    /// own. A call the resolver never binds is silent too. With the caller's
    /// contract the analysis must be clean. WITHOUT it the analysis must report
    /// TRULIC2027, which is what says the call site was seen at all.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(ImportSpellings))]
    public void EverySpellingOfAnImport_CarriesTheRejectionObligation(
        string form, string spelling, string importLine, string call)
    {
        var cell = $"{form}/{spelling}";

        var accepted = SemanticAnalyzer.Analyze(
            [Parse(LibDeclaringItsOwnError), Parse(Caller(importLine, call, rejects: true))])
            .Diagnostics;
        Assert.True(
            accepted.All(d => d.Severity != DiagnosticSeverity.Error),
            $"{cell}: expected a clean analysis, got:\n" + Report(accepted));

        var uncontracted = SemanticAnalyzer.Analyze(
            [Parse(LibDeclaringItsOwnError), Parse(Caller(importLine, call, rejects: false))])
            .Diagnostics;
        Assert.True(
            uncontracted.Any(d => d.Code == DiagnosticCodes.UnhandledRejection),
            $"{cell}: the call must be SEEN as a rejecting call, or the clean run above "
            + $"says nothing. Diagnostics without the contract:\n" + Report(uncontracted));
    }

    private static string Report(IEnumerable<Diagnostic> diagnostics) =>
        string.Join(
            System.Environment.NewLine,
            diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"  {d.Code}: {d.Message}"));
}
