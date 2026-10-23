using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A declared value at a built-in slot, a built-in value at a declared slot,
/// and a value that is not an option at an <c>Option</c> slot are refused at
/// check (#1241, guarantee 1). Each passed check and reached the host as
/// CS0029, and <c>==</c> between a declared and a built-in value as CS1503.
/// The same values in the spelling the slot states compile and run.
/// </summary>
public class DeclaredBesideBuiltInSlotE2ETests
{
    private const string Declarations = """
        module Test.Fit
        union Status {
          Pending
          Done
        }
        shape P { X: Integer }
        """;

    private static Diagnostic SingleError(string function)
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(Declarations + "\n" + function)]).Diagnostics;
        return Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    public static TheoryData<string, string, string> Misfits => new()
    {
        { "pure F(): Integer verify \"f\" { () == 1 } { return Status.Pending; }", DiagnosticCodes.DeclaredTypeMismatch, "`Status` cannot fill the `Integer` slot" },
        { "pure F(p: P): Integer verify \"f\" { (P { X: 1 }) == 1 } { return p; }", DiagnosticCodes.DeclaredTypeMismatch, "`P` cannot fill the `Integer` slot" },
        { "pure F(n: Integer): Status verify \"f\" { (1) == Status.Done } { return n; }", DiagnosticCodes.DeclaredTypeMismatch, "`Integer` cannot fill the `Status` slot" },
        { "pure F(n: Integer): P verify \"f\" { (1) == P { X: 1 } } { return n; }", DiagnosticCodes.DeclaredTypeMismatch, "`Integer` cannot fill the `P` slot" },
        { "pure F(p: P): List<Integer> verify \"f\" { (P { X: 1 }) == [] } { return p; }", DiagnosticCodes.DeclaredTypeMismatch, "`P` cannot fill the `List<Integer>` slot" },
        { "pure F(xs: List<Integer>): P verify \"f\" { ([]) == P { X: 1 } } { return xs; }", DiagnosticCodes.DeclaredTypeMismatch, "`List<Integer>` cannot fill the `P` slot" },
        { "pure F(p: P): Option<P> verify \"f\" { (P { X: 1 }) == Some(P { X: 1 }) } { return p; }", DiagnosticCodes.DeclaredTypeMismatch, "`P` is not an option" },
        { "pure F(n: Integer): Option<Integer> verify \"f\" { (1) == Some(1) } { return n; }", DiagnosticCodes.ScalarSlotTypeMismatch, "`Integer` is not an option" },
        { "pure F(s: Status): Boolean verify \"f\" { (Status.Done) == true } { return s == 1; }", DiagnosticCodes.DeclaredTypeMismatch, "`Status == Integer` is not an equality" },
    };

    [Theory]
    [MemberData(nameof(Misfits))]
    public void AValueOfAnotherKind_IsRefusedAtTheValue(string function, string code, string fragment)
    {
        var error = SingleError(function);
        Assert.Equal(code, error.Code);
        Assert.Contains(fragment, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSpellingTheSlotStates_CompilesAndRuns()
    {
        var rows = ListSlotElementGridTests.RunRows([Declarations + """

            pure Wrapped(p: P): Option<P>
              verify "wrapped" { (P { X: 1 }) == Some(P { X: 1 }) }
            {
              return Some(p);
            }
            pure Read(p: P): Integer
              verify "read" { (P { X: 4 }) == 4 }
            {
              return p.X;
            }
            pure Same(s: Status): Boolean
              verify "same" { (Status.Done) == true }
            {
              return s == Status.Done;
            }
            """], withActual: true);
        Assert.Equal(["wrapped: Pass", "read: Pass", "same: Pass"], rows);
    }
}
