using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// No binder is named <c>self</c> (TRULIC2197), and none repeats a name of its own pattern (TRULIC2003). A binder another rule already refuses for the name keeps that one
/// report.
/// </summary>
public sealed class SelfBinderAnalyzerTests
{
    private static string[] Reports(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(diagnostic => diagnostic.Message.Contains("`self`", System.StringComparison.Ordinal)
                || diagnostic.Code == DiagnosticCodes.ReservedTransitionReceiverParameter)
            .Select(diagnostic => $"{diagnostic.Code} {diagnostic.Location.Line}:{diagnostic.Location.Column}")];

    /// <summary>A creation transition takes no state, and its parameter named <c>self</c> is refused all the
    /// same.</summary>
    [Fact]
    public void ACreationTransitionsParameter_IsRefused()
    {
        Assert.Equal(["TRULIC2197 6:10"], Reports("""
            module Test.Self
            union State {
              Open
              Closed
              transitions {
                Make(self: Integer): init => Open
                Shut: Open => Closed
              }
            }
            """));
    }

    /// <summary>A transition that takes a state reserves <c>self</c> for it already (TRULIC2192), and only that is
    /// reported.</summary>
    [Fact]
    public void AStateTakingTransitionsParameter_KeepsItsOwnReport()
    {
        Assert.Equal(["TRULIC2192 6:10"], Reports("""
            module Test.Self
            union State {
              Open
              Closed
              transitions {
                Shut(self: Integer): Open => Closed
              }
            }
            """));
    }

    /// <summary>A source that binds <c>self</c> is refused as a name the transition takes (TRULIC2003), and only that
    /// is reported.</summary>
    [Fact]
    public void ASourceBinder_KeepsItsOwnReport()
    {
        Assert.Equal(["TRULIC2003 7:16"], Reports("""
            module Test.Self
            union State {
              Open(N: Integer)
              Closed
              transitions {
                init Closed
                Shut: Open(self) => Closed
              }
            }
            """));
    }

    /// <summary>A pattern and a <c>forall</c> bind a name once. The second binding, marked <c>$</c>, is TRULIC2003;
    /// a source without a mark is legal.</summary>
    [Theory]
    [InlineData("pattern", "pure Pick(e: Ev): Integer {\n  return match e {\n    A { X: x, Y: $x } => x\n    B(x) => x\n  }\n}")]
    [InlineData("pattern", "pure Pick(p: Pair): Integer {\n  return match p {\n    Pair { L: Some(x), R: Some($x) } => x\n    _ => 0\n  }\n}")]
    [InlineData("pattern", "pure Pick(a: Option<Integer>, b: Option<Integer>): Integer {\n  return match (a, b) {\n    (Some(x), Some($x)) => x\n    (_, _) => 0\n  }\n}")]
    [InlineData("pattern", "union Step {\n  A(X: Integer, Y: Integer)\n  B(X: Integer)\n  transitions {\n    Start: init => A { X: 1, Y: 2 }\n    Go: A { X: x, Y: $x } => B(x)\n  }\n}")]
    [InlineData("`forall`", "pure Same(n: Integer): Integer {\n  return n\n  verify \"same\" forall (n, $n) { (n) == n }\n}")]
    [InlineData("`forall`", "union Step {\n  A\n  B(X: Integer)\n  transitions {\n    Start: init => A\n    Go(x: Integer): A => B(x)\n    verify \"goes\" forall (x, $x) { Go(A, x) == B(x) }\n  }\n}")]
    [InlineData("two arms", "pure Pick(e: Ev): Integer {\n  return match e {\n    A { X: x, Y: y } => x + y\n    B(x) => x\n  }\n}")]
    [InlineData("a match in an arm", "pure Pick(a: Option<Integer>, b: Option<Integer>): Integer {\n  return match a {\n    Some(x) => match b {\n      Some(x) => x\n      None => 0\n    }\n    None => 0\n  }\n}")]
    [InlineData("no name", "pure Pick(e: Ev): Integer {\n  return match e {\n    A { X: _, Y: _ } => 1\n    B(x) => x\n  }\n}")]
    [InlineData("two blocks", "pure Same(n: Integer): Integer {\n  return n\n  verify \"same\" forall (n) { (n) == n }\n  verify \"again\" forall (n) { (n) == n }\n}")]
    public void ANameBoundTwice_InOnePatternOrForall_IsRefused(string where, string declaration)
    {
        var source = "module Test.Repeats\nunion Ev { A(X: Integer, Y: Integer), B(X: Integer) }\nshape Pair { L: Option<Integer>, R: Option<Integer> }\n" + declaration;
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(source.Replace("$", "", System.StringComparison.Ordinal))]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}");

        var before = source.Split('$')[0].Split('\n');
        var name = source.Split('$')[^1][0];
        Assert.Equal(
            source.Contains('$')
                ? [$"TRULIC2003 {before.Length}:{before[^1].Length + 1} This {where} binds `{name}` twice, but a name stands for one value"]
                : [],
            errors);
    }
}
