using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The BINDING-SPACE convergence matrix (#596 review round 4): every construct
/// whose binder positions land in ONE emitted C# declaration space, crossed
/// with the ways names can collide inside it. Each review round found one more
/// cell of this product by hand — a repeated binder within a pattern (round
/// 3), then a repeat across a row's columns and nested binder positions (round
/// 4) — so the product is enumerated here rather than exemplified, and a new
/// binder-hosting construct shows up as a missing row.
/// <para><b>Spaces</b> (rows): a <c>match</c> arm pattern — one space shared
/// by its guard and body; a <c>table</c> row — ALL columns lower to one tuple
/// pattern, so the space spans them; and nested sub-patterns within either,
/// whose binders join the same space. <b>Collisions</b> (columns): no repeat;
/// a repeat inside one pattern; a repeat across sibling patterns; a nested
/// binder — each crossed with shadowing an enclosing binding or not.</para>
/// <para>Every cell must analyse cleanly AND compile, and each carries a
/// verify row that EXERCISES the binder arm, so a cell cannot pass on the
/// fall-through path alone. Which occurrence a reference resolves to is pinned
/// at value level by <see cref="ArmBindingShadowE2ETests"/>.</para>
/// </summary>
public class BindingSpaceMatrixTests
{
    private const string Prelude = """
        module Test.BindingSpace
        union Side {
          Left(Value: Integer)
          Right(Value: Integer)
          Missing
        }
        union Pairing {
          Both(First: Integer, Second: Integer)
          Neither
        }
        union Inner {
          Box(X: Integer)
          Empty
        }
        union Outer {
          Holds(Slot: Inner)
          Nothing
        }
        """;

    // ---- match arm pattern: one space, shared by guard and body ------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchArm_SingleBinder(bool shadowing)
    {
        AssertClean(Cell(shadowing, "s: Side", "Side.Missing", "Side.Left(3)", "3", """
            return match s {
              Left(r) => r
              _ => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchArm_GuardAndBodyShareTheArmSpace(bool shadowing)
    {
        AssertClean(Cell(shadowing, "s: Side", "Side.Missing", "Side.Left(3)", "3", """
            return match s {
              Left(r) when r > 0 => r
              _ => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchArm_RepeatWithinOnePattern(bool shadowing)
    {
        // Last occurrence wins: First 1, Second 2 → 2.
        AssertClean(Cell(shadowing, "p: Pairing", "Pairing.Neither",
            "Pairing.Both { First: 1, Second: 2 }", "2", """
            return match p {
              Both { First: r, Second: r } => r
              _ => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchArm_NestedBinder_Positional(bool shadowing)
    {
        AssertClean(Cell(shadowing, "o: Outer", "Outer.Nothing",
            "Outer.Holds(Inner.Box(4))", "4", """
            return match o {
              Holds(Box(r)) => r
              _ => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchArm_NestedBinder_NamedRecord_IsBaselinedOn627(bool shadowing)
    {
        // BASELINED, both directions (#627): the nested NAMED-RECORD
        // sub-pattern is not owner-qualified, so it emits a bare `Box` type
        // pattern that Roslyn cannot resolve. That is a QUALIFICATION defect,
        // not a binding one: it reproduces at `shadowing: false`, where no
        // binder is renamed at all, and its positional sibling above (which
        // resolves the nested variant) is green. Asserted as an exact
        // classification so the cell flips visibly when #627 is fixed —
        // per the matrix rule, never deleted to get green.
        var outcome = InvariantClassifier.ClassifySources(
            [("Cell.trulic", Cell(shadowing, "o: Outer", "Outer.Nothing",
                "Outer.Holds(Inner.Box(4))", "4", """
                return match o {
                  Holds { Slot: Box { X: r } } => r
                  _ => FALLBACK
                };
                """))]);

        Assert.Equal("invariant-violation", outcome.Status);
        Assert.Equal(["CS0246"], outcome.DiagnosticCodes);
    }

    // ---- table row: ALL columns share one tuple pattern --------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableRow_SingleBinder(bool shadowing)
    {
        AssertClean(Cell(shadowing, "a: Side, b: Side", "Side.Missing, Side.Missing",
            "Side.Left(3), Side.Right(5)", "3", """
            return table (a, b) {
              (Left(r), _) => r
              (_, _) => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableRow_RepeatAcrossColumns(bool shadowing)
    {
        // The round-4 finding: two columns, one name — last occurrence wins,
        // so the RIGHT column's payload (5) is the answer, not the left's (3).
        AssertClean(Cell(shadowing, "a: Side, b: Side", "Side.Missing, Side.Missing",
            "Side.Left(3), Side.Right(5)", "5", """
            return table (a, b) {
              (Left(r), Right(r)) => r
              (_, _) => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableRow_RepeatWithinOneColumn(bool shadowing)
    {
        AssertClean(Cell(shadowing, "p: Pairing, b: Side", "Pairing.Neither, Side.Missing",
            "Pairing.Both { First: 1, Second: 2 }, Side.Missing", "2", """
            return table (p, b) {
              (Both { First: r, Second: r }, _) => r
              (_, _) => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableRow_NestedBinderInAColumn(bool shadowing)
    {
        AssertClean(Cell(shadowing, "o: Outer, b: Side", "Outer.Nothing, Side.Missing",
            "Outer.Holds(Inner.Box(4)), Side.Missing", "4", """
            return table (o, b) {
              (Holds(Box(r)), _) => r
              (_, _) => FALLBACK
            };
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TableRow_DistinctNamesAcrossColumns(bool shadowing)
    {
        // The silence half of the product: distinct names collide with
        // nothing, so no binder is renamed.
        AssertClean(Cell(shadowing, "a: Side, b: Side", "Side.Missing, Side.Missing",
            "Side.Left(3), Side.Right(5)", "8", """
            return table (a, b) {
              (Left(x), Right(y)) => x + y
              (_, _) => FALLBACK
            };
            """));
    }

    // ---- fixture builder ---------------------------------------------------

    /// <summary>
    /// One matrix cell: the same function twice — once with the binder name
    /// <c>r</c> free, once with an enclosing parameter already claiming it
    /// (the shadowing axis). Both verify rows are present: one exercising the
    /// BINDER arm (so the cell cannot pass on the fall-through alone) and one
    /// the fall-through, whose expected value differs between the two axis
    /// values because the fallback reads the shadowed parameter.
    /// </summary>
    private static string Cell(
        bool shadowing, string parameters, string missArgs, string hitArgs, string hitExpected, string body)
    {
        var allParams = shadowing ? $"{parameters}, r: Integer" : parameters;
        var miss = shadowing ? $"{missArgs}, 7" : missArgs;
        var hit = shadowing ? $"{hitArgs}, 7" : hitArgs;
        var fallback = shadowing ? "r" : "0";
        var missExpected = shadowing ? "7" : "0";
        return $$"""
            {{Prelude}}

            pure Probe({{allParams}}): Integer
              verify "matrix cell" {
                ({{hit}}) == {{hitExpected}}
                ({{miss}}) == {{missExpected}}
              }
            {
              {{body.Replace("FALLBACK", fallback, StringComparison.Ordinal)}}
            }
            """;
    }

    private static void AssertClean(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Matrix cell failed analysis:\n"
            + string.Join("\n", analysisErrors.Select(d => $"  {d.Code}: {d.Message}"))
            + "\n\nSource:\n" + source);

        var emitted = CSharpEmitter.Emit(module).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "BindingSpace_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "A binding-space matrix cell emitted C# that does not compile");
    }
}
