using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A type a consumer reaches through a selective import is typed in the
/// module that declares it (#1241, D15), whatever the consumer declares under
/// the same name: an alias's base (#953), each link of an alias chain (#856),
/// and a field of an aggregate the consumer cannot name (#648).
/// </summary>
public partial class ValueSlotTypingE2ETests
{
    private static void AssertRowsPassAcross(string library, string consumer)
    {
        var rows = ListSlotElementGridTests.RunRows([library, consumer], withActual: true);
        var written = System.Text.RegularExpressions.Regex.Count(
            consumer, "^\\s*verify \"", System.Text.RegularExpressions.RegexOptions.Multiline);
        Assert.Equal(written, rows.Count);
        Assert.All(rows, row => Assert.EndsWith(": Pass", row, StringComparison.Ordinal));
    }

    private static Diagnostic AssertRefusedAcross(string library, string consumer, string code)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(consumer)]).Diagnostics;
        var refusal = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(code, refusal.Code);
        return refusal;
    }

    private const string Settings = """
        module Lib.Settings

        type Flag: String
          check value.Length > 0 rejects EmptyFlag("must not be empty")

        shape Row {
          Code: Flag
        }
        """;

    private static string OrdersFlag(string against) => $$"""
        module App.Uses

        import Lib.Settings { Row }

        type Flag: Integer
          check value > 0 rejects BadFlag("must be positive")

        pure Below(row: Row): Boolean
          verify "B is below M" {
            (Row { Code: "B" }) == true
          }
          verify "Z is not below M" {
            (Row { Code: "Z" }) == false
          }
        {
          return row.Code < {{against}};
        }
        """;

    /// <summary>#953: the consumer's own <c>Flag</c> over <c>Integer</c> does
    /// not decide the base of <c>Row.Code</c>; it orders as a text, in
    /// code-point order. This was CS0019 in the host.</summary>
    [Fact]
    public void AHiddenAliasThroughASelectiveImport_OrdersAgainstATextAsItsOwnBase() =>
        AssertRowsPassAcross(Settings, OrdersFlag("\"M\""));

    [Fact]
    public void AHiddenAliasThroughASelectiveImport_IsNoNumber() =>
        AssertRefusedAcross(Settings, OrdersFlag("5"), DiagnosticCodes.UndefinedScalarArithmetic);

    private const string Chain = """
        module B.Lib

        type Bit: Boolean

        type Flag: Bit

        shape Row {
          F: Flag
        }
        """;

    /// <summary>#856: the link <c>Bit</c> of <c>Flag</c> resolves in
    /// <c>B.Lib</c>, not to the consumer's <c>Bit: Integer</c>.</summary>
    [Fact]
    public void AnAliasChainLink_ResolvesInItsDeclaringModule() =>
        AssertRowsPassAcross(Chain, """
            module App.Uses

            import B.Lib { Row }

            type Bit: Integer

            pure Get(r: Row): Boolean
              verify "set" {
                (Row { F: true }) == true
              }
              verify "unset" {
                (Row { F: false }) == false
              }
            {
              return r.F.Value.Value == true;
            }
            """);

    /// <summary>#856: the chain's base is <c>Boolean</c>, so it fills no
    /// <c>Integer</c> slot. This was CS0029 in the host.</summary>
    [Fact]
    public void AnAliasChainOverBoolean_FillsNoIntegerSlot()
    {
        var refusal = AssertRefusedAcross(Chain, """
            module App.Uses

            import B.Lib { Row }

            type Bit: Integer

            pure Get(r: Row): Integer
              verify "one" {
                (Row { F: true }) == 1
              }
            {
              return r.F;
            }
            """, DiagnosticCodes.ScalarSlotTypeMismatch);
        Assert.Equal((12, 10), (refusal.Location.Line, refusal.Location.Column));
    }

    private const string Conf = """
        module Lib.Conf

        shape Info {
          Enabled: Boolean
        }

        shape Settings {
          Info: Info
        }
        """;

    /// <summary>#648: a member path through an aggregate the consumer cannot
    /// name (<c>Info</c>) is typed by the one table, here a condition.</summary>
    [Fact]
    public void AMemberPathThroughAHiddenAggregate_IsTyped() =>
        AssertRowsPassAcross(Conf, """
            module App.Uses

            import Lib.Conf { Settings }

            pure On(s: Settings): Integer
              verify "on" {
                (Settings { Info: { Enabled: true } }) == 1
              }
              verify "off" {
                (Settings { Info: { Enabled: false } }) == 0
              }
            {
              return if (s.Info.Enabled) { 1 } else { 0 };
            }
            """);

    [Fact]
    public void AMemberPathThroughAHiddenAggregate_IsCheckedAtItsSlot()
    {
        var refusal = AssertRefusedAcross(Conf, """
            module App.Uses

            import Lib.Conf { Settings }

            pure On(s: Settings): Integer
              verify "on" {
                (Settings { Info: { Enabled: true } }) == 1
              }
            {
              return s.Info.Enabled;
            }
            """, DiagnosticCodes.ScalarSlotTypeMismatch);
        Assert.Equal((10, 10), (refusal.Location.Line, refusal.Location.Column));
    }
}
