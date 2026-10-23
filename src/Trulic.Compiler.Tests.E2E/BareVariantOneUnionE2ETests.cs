using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A bare variant that no slot types takes the one visible union that
/// declares it (#1241, D3): <c>let s = Pending</c> is a <c>Status</c>, and
/// the emitted host spells <c>Status.Pending</c>. Two visible unions that
/// declare it stay TRULIC2133, which names both, so an import can make
/// working code an error but never give it another meaning. The variant is
/// then a value of its union, so a slot of another type refuses it.
/// </summary>
public class BareVariantOneUnionE2ETests
{
    private const string Status = """
        union Status {
          Pending
          Done
        }
        """;

    private static List<Diagnostic> Errors(params string[] sources) =>
        [.. SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)];

    [Fact]
    public void ALetOverABareVariant_IsAValueOfItsOneUnion()
    {
        var rows = ListSlotElementGridTests.RunRows([$$"""
            module Test.Bare
            {{Status}}
            pure Waiting(): Boolean
              verify "waiting" { () == true }
            {
              let s = Pending;
              return s == Status.Pending;
            }
            pure Code(n: Integer): Integer
              verify "pending" { (0) == 1 }
              verify "done" { (1) == 2 }
            {
              let s = if (n == 0) { Pending } else { Done };
              return match s {
                Pending => 1
                Done => 2
              };
            }
            """], withActual: true);
        Assert.Equal(["waiting: Pass", "pending: Pass", "done: Pass"], rows);
    }

    [Fact]
    public void TwoVisibleUnionsThatDeclareIt_AreOneErrorThatNamesBoth()
    {
        var error = Assert.Single(Errors(
            $$"""
            module Test.A
            {{Status}}
            """,
            """
            module Test.B
            union Other {
              Pending
              Gone
            }
            """,
            """
            module Test.C
            import Test.A { Status }
            import Test.B { Other }
            pure Waiting(): Boolean
              verify "waiting" { () == true }
            {
              let s = Pending;
              return true;
            }
            """));
        Assert.Equal(DiagnosticCodes.BareVariantValueWithoutUnion, error.Code);
        Assert.Contains("'Status' and 'Other' each declare it", error.Message, StringComparison.Ordinal);
        Assert.Contains("'Status.Pending' or 'Other.Pending'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABareVariantAtASlotOfAnotherType_IsRefused()
    {
        var error = Assert.Single(Errors($$"""
            module Test.Bare
            {{Status}}
            pure Code(): Integer
              verify "one" { () == 1 }
            {
              return Pending;
            }
            """));
        Assert.Equal(DiagnosticCodes.DeclaredTypeMismatch, error.Code);
        Assert.StartsWith(
            "A value of type `Status` cannot fill the `Integer` slot required here", error.Message, StringComparison.Ordinal);
    }
}
