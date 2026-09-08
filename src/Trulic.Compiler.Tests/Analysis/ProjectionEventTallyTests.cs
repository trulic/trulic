using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Which handlers a projection's verify rows EXERCISE, and therefore which of
/// them still owe a row. The tally reads an event list, and an event spelling
/// only says which handler ran when it carries its OWNER.
/// <para>
/// A bare head is the case both directions turn on: <c>A(1)</c> is equally a
/// call to a module function, so crediting handler <c>A</c> for it silences
/// that handler's obligation over a row which ran a different one — and the
/// emitter does not lower the bare spelling either, so the credit would rest on
/// code that never compiles.
/// </para>
/// </summary>
public class ProjectionEventTallyTests
{
    private static string Module(string eventList) => $$"""
        module Probe.Tally

        union Ev {
          A(N: Integer)
          B(N: Integer)
        }

        shape Ledger {
          Total: Integer
        }

        pure A(n: Integer): Ev
          verify "names B" { (1) is Ev.B { N: 1 } }
        {
          return Ev.B { N: n };
        }

        projection Ledger handles Ev {
          init {
            Total: 0,
          }

          when A(evt) {
            return state with { Total: state.Total + evt.N };
          }

          when B(evt) {
            return state with { Total: state.Total - evt.N };
          }

          verify "one row" {
            [ {{eventList}} ] is { Total: -1 }
          }
        }
        """;

    private static List<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics.ToList();

    /// <summary>
    /// A BARE head credits nothing. The row runs handler <c>B</c> — the local
    /// <c>A</c> returns <c>Ev.B</c> — so crediting <c>A</c> from the spelling
    /// would drop the one diagnostic that says <c>A</c> is unexercised.
    /// </summary>
    [Fact]
    public void ABareEventHead_CreditsNoHandler()
    {
        var missing = Analyze(Module("A(1)"))
            .Where(d => d.Code == DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Message)
            .ToList();

        Assert.Contains(missing, m => m.Contains("'A'", StringComparison.Ordinal));
    }

    /// <summary>
    /// A QUALIFIED head names its type, so no scope can re-root it: the handler
    /// is credited and its obligation is discharged.
    /// </summary>
    [Fact]
    public void AQualifiedEventHead_CreditsItsHandler()
    {
        var missing = Analyze(Module("Ev.A(1)"))
            .Where(d => d.Code == DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Message)
            .ToList();

        Assert.DoesNotContain(missing, m => m.Contains("'A'", StringComparison.Ordinal));
    }
}
