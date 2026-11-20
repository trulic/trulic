using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A function called by name inside a <c>verify</c> row, crossed by the
/// callee's kind, the row position the call sits in and how the call supplies
/// a capability (#1374). A row holds no capability (language reference
/// §4.4), so a callee that declares one is refused at the call (TRULIC2119);
/// the manifest emitted the call without it, and the host refused it as
/// CS7036. A call passes its parameters alone (TRULIC2128 for a capability
/// written past them) and takes no label (a parse error).
/// <para>
/// A legal cell compiles and runs two rows: the one that holds, which passes,
/// and one that states another value, which fails.
/// <c>CallCapabilityAnalyzerTests.ACallFromAPlaceThatHoldsNoCapability_IsRefusedAtTheCall</c>
/// pins the message for each place a row can take, and the help that points
/// a call of the subject to <c>it(…)</c>.
/// </para>
/// <para>
/// <b>The three axes are hand-kept.</b> Nothing derives the row positions, so
/// a position the language adds is not crossed until an axis names it.
/// </para>
/// </summary>
public class RowContextualCallGridTests
{
    [AxisWithNoOwner(
        "the function kinds §2.1 names, split by how many capabilities a contextual function "
        + "declares: none, which is callable anywhere, one, and more than one")]
    public enum Callee { Pure, ContextualWithNoCapability, ContextualWithOne, ContextualWithTwo }

    [AxisWithNoOwner(
        "the places a row evaluates a call (§6.1): an input, the expected value, an operand "
        + "under it, an `is` field, an `is` predicate and a lambda body")]
    public enum Position { Leading, Expected, Nested, Field, Predicate, Lambda }

    [AxisWithNoOwner(
        "the ways a call could pass a capability: not at all, past the parameters, or by a "
        + "label, as a row's leading inputs do")]
    public enum Supply { None, Positional, Labelled }

    public static TheoryData<Callee, Position, Supply> Cells()
    {
        var data = new TheoryData<Callee, Position, Supply>();
        foreach (var callee in Enum.GetValues<Callee>())
            foreach (var position in Enum.GetValues<Position>())
                foreach (var supply in Enum.GetValues<Supply>())
                    data.Add(callee, position, supply);
        return data;
    }

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(4 * 6 * 3, Cells().Count);

    [Theory]
    [MemberData(nameof(Cells))]
    public void ACell_HasItsExactOutcome(Callee callee, Position position, Supply supply)
    {
        var source = Source(callee, position, supply);

        if (supply == Supply.Labelled)
        {
            // The parser resumes after the verify block, so the first row
            // reports for both.
            var error = Assert.Single(TrulicParser.TryParse(source).Diagnostics);
            Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
            Assert.Equal("expected `)` to close the argument list, found `:`", error.Message);
            var call = CallLocations(source)[0];
            Assert.Equal(call.Line, error.Location.Line);
            return;
        }

        var declaresCapability = callee is Callee.ContextualWithOne or Callee.ContextualWithTwo;
        if (supply == Supply.None && !declaresCapability)
        {
            Assert.Equal(
                [$"{Caller(position)}_cell_Case1: Pass", $"{Caller(position)}_cell_Case2: Fail"],
                ListSlotElementGridTests.RunRows([source], withActual: false, fullNames: true)
                    .Where(outcome => outcome.StartsWith($"{Caller(position)}_cell", StringComparison.Ordinal)));
            return;
        }

        // Each of the two rows draws its refusals at its call.
        var calls = CallLocations(source);
        var expected = calls
            .SelectMany(call => new[]
            {
                supply == Supply.Positional ? (DiagnosticCodes.FunctionCallArity, call.Line, call.Column) : default,
                declaresCapability ? (DiagnosticCodes.CallerLacksCalleeCapability, call.Line, call.Column) : default,
            })
            .Where(entry => entry.Item1 is not null)
            .OrderBy(entry => entry.Line).ThenBy(entry => entry.Item1, StringComparer.Ordinal)
            .ToList();
        var actual = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column))
            .OrderBy(entry => entry.Line).ThenBy(entry => entry.Code, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(expected, actual);
    }

    private static string Caller(Position position) => position switch
    {
        Position.Field or Position.Predicate => "Wrap",
        Position.Lambda => "Ids",
        _ => "Id",
    };

    /// <summary>Where each call of <c>F</c> in the cell's rows starts.</summary>
    private static List<(int Line, int Column)> CallLocations(string source)
    {
        var lines = source.Split('\n');
        var calls = new List<(int Line, int Column)>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].Contains("// cell", StringComparison.Ordinal))
                continue;
            var at = lines[i].IndexOf("F(", StringComparison.Ordinal);
            calls.Add((i + 1, at + 1));
        }
        Assert.Equal(2, calls.Count);
        return calls;
    }

    private static string Source(Callee callee, Position position, Supply supply)
    {
        const string Moment = "\"2026-01-01T00:00:00Z\"";
        const string Cause = "\"00000000-0000-0000-0000-000000000001\"";
        var (declaration, capabilities) = callee switch
        {
            Callee.Pure => ("pure F(n: Integer): Integer", Moment),
            Callee.ContextualWithNoCapability => ("contextual F(n: Integer): Integer", Moment),
            Callee.ContextualWithOne => ("contextual F(n: Integer): Integer\n  using [Moment]", Moment),
            _ => ("contextual F(n: Integer): Integer\n  using [Moment, CauseId]", $"{Moment}, {Cause}"),
        };
        string Call(string argument) => supply switch
        {
            Supply.None => $"F({argument})",
            Supply.Positional => $"F({argument}, {capabilities})",
            _ => $"F({argument}, Moment: {Moment})",
        };
        string Row(int result) => position switch
        {
            Position.Leading => $"({Call("1")}) == {result}",
            Position.Expected => $"({result}) == {Call("1")}",
            Position.Nested => $"({result + 1}) == {Call("1")} + 1",
            Position.Field => $"({result}) is {{ N: {Call("1")} }}",
            Position.Predicate => $"({result}) is {{ true && N == {Call("1")}, }}",
            _ => $"([{result}]) == [1].map(x => {Call("x")})",
        };
        string Cell(string caller) => Caller(position) == caller
            ? $"  verify \"cell\" {{\n    {Row(2)} // cell\n    {Row(5)} // cell\n  }}\n"
            : "";

        return $$"""
            module Grid.Rows

            /// The callee.
            {{declaration}}
              verify "f" {
                (1) == 2
              }
            {
              return n + 1;
            }

            /// A box.
            shape Box {
              N: Integer
            }

            /// Returns its input.
            pure Id(n: Integer): Integer
              verify "id" {
                (2) == 2
              }
            {{Cell("Id")}}{
              return n;
            }

            /// Boxes its input.
            pure Wrap(n: Integer): Box
              verify "wrap" {
                (2) is { N: 2 }
              }
            {{Cell("Wrap")}}{
              return Box { N: n };
            }

            /// Returns its input.
            pure Ids(ns: List<Integer>): List<Integer>
              verify "ids" {
                ([2]) == [2]
              }
            {{Cell("Ids")}}{
              return ns;
            }
            """;
    }
}
