using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Which facts a read model's rows of facts TAKE, and therefore which of them
/// still owe a row (#744). The tally reads the row's sequence. An element
/// says which fact it is when it carries its OWNER, or when the sequence's
/// slot resolved a bare spelling to the handled union (#1116).
/// <para>
/// A bare head is the case both directions turn on: <c>A(1)</c> is a call when
/// the module declares a function <c>A</c>, so crediting fact <c>A</c> for it
/// would silence that fact's obligation over a row which took a different
/// one. Carried over from the projection handlers' tally, which #744 retired
/// with <c>projection</c>.
/// </para>
/// </summary>
public class FactEventTallyTests
{
    private static string Module(string eventList, bool functionA = true) => $$"""
        module Probe.Tally

        union Ev {
          A(N: Integer)
          B(N: Integer)
        }

        shape Ledger {
          Total: Integer

          transitions {
            init { Total: 0 }

            handles Ev {
              A(evt): _ => with { Total: Total + evt.N }
              B(evt): _ => with { Total: Total - evt.N }
            }

            verify "one row" {
              [ {{eventList}} ] is { Total: -1 }
            }
          }
        }

        {{(functionA ? FunctionA : "")}}
        """;

    private const string FunctionA = """
        pure A(n: Integer): Ev
          verify "names B" { (1) is Ev.B { N: 1 } }
        {
          return Ev.B { N: n };
        }
        """;

    private static List<string> MissingRows(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => d.Message)];

    /// <summary>
    /// A BARE head credits nothing. The row takes fact <c>B</c> — the local
    /// <c>A</c> returns <c>Ev.B</c> — so crediting <c>A</c> from the spelling
    /// would drop the one diagnostic that says <c>A</c> is untaken.
    /// </summary>
    [Fact]
    public void ABareEventHead_CreditsNoFact()
    {
        Assert.Contains(MissingRows(Module("A(1)")), m => m.Contains("'Ledger.A'", StringComparison.Ordinal));
    }

    /// <summary>
    /// A BARE head that no function claims takes the handled union from the
    /// sequence, so the fact it names is credited.
    /// </summary>
    [Fact]
    public void ABareEventHeadTheSlotResolves_CreditsItsFact()
    {
        var missing = MissingRows(Module("A(1)", functionA: false));

        Assert.DoesNotContain(missing, m => m.Contains("'Ledger.A'", StringComparison.Ordinal));
        Assert.Contains(missing, m => m.Contains("'Ledger.B'", StringComparison.Ordinal));
    }

    /// <summary>
    /// A QUALIFIED head names its type, so no scope can re-root it: the fact
    /// is credited and its obligation is discharged.
    /// </summary>
    [Fact]
    public void AQualifiedEventHead_CreditsItsFact()
    {
        Assert.DoesNotContain(MissingRows(Module("Ev.A(1)")), m => m.Contains("'Ledger.A'", StringComparison.Ordinal));
    }
}
