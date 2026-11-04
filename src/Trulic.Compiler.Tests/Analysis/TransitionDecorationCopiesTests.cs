using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A decorating block (#744, Q5) is expanded before every later pass: the
/// shape's clause for a transition stands on each arrow of each overload of
/// it, as a copy of the clause the author wrote once. What a pass counts,
/// names or reports, it does so for the clause as written: a label is
/// declared once, a fault is reported once, a mutation site is one site. And
/// whether a block decorates is recorded on the block, not inferred from
/// whether the union lent it an arrow.
/// </summary>
public class TransitionDecorationCopiesTests
{
    /// <summary>A union whose <c>Go</c> has two arrows and whose
    /// <c>Bump</c> has two overloads, decorated by <c>Door</c>.</summary>
    private static string Door(string go, string bump, string rows = DoorRows) => $$"""
        module Test.Copies

        error DoorError {
          Bad
          Big
        }

        union Phase {
          Open
          Shut

          transitions {
            Go {
              Open => Shut
              Shut => Open
            }
            Bump: Open => Open
            Bump(k: Integer): Shut => Shut

            verify "go" {
              Go(Open) == Shut
              Go(Shut) == Open
            }

            verify "bump" {
              Bump(Open) == Open
              Bump(Shut, 1) == Shut
            }
          }
        }

        shape Door {
          Phase: Phase
          N: Integer

          example Fresh {
            Phase: Phase.Open
            N: 1
          }

          transitions on Phase {
            Go
        {{go}}

            Bump(j: Integer)
        {{bump}}
        {{rows}}
          }
        }
        """.ReplaceLineEndings("\n");

    private const string DoorRows = """

            verify "go" {
              Go(Door.Fresh) is { Phase: Phase.Shut }
              Go(Door { Phase: Phase.Open, N: 0 }) rejects DoorError.Bad
            }

            verify "bump" {
              Bump(Door.Fresh, 1) is { N: 2 }
              Bump(Door.Fresh, 100) rejects DoorError.Big
            }
        """;

    private const string GoClauses = """
              check N > 0 rejects DoorError.Bad
              with { N: N + 1 }
        """;

    private const string BumpClauses = """
              check j < 100 rejects DoorError.Big
              with { N: N + j }
        """;

    private static AnalysisResult Analyze(string source) => SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);

    private static int LineOf(string source, string text) =>
        Array.FindIndex(source.ReplaceLineEndings("\n").Split('\n'), line => line.Contains(text, StringComparison.Ordinal)) + 1;

    private static int LineIs(string source, string text) =>
        Array.IndexOf(source.ReplaceLineEndings("\n").Split('\n'), text) + 1;

    [Fact]
    public void TheFixture_AnalysesClean()
    {
        Assert.DoesNotContain(Analyze(Door(GoClauses, BumpClauses)).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ABlockOverAUnionOfCreationTransitionsOnly_Decorates_AndTakesItsUnionsEntry()
    {
        // The union lends the shape no arrow: its every transition creates.
        // The block still decorates, so its graph is the union's: its final
        // states are the union's, and none of them is unreachable.
        var source = """
            module Test.CreationOnly

            union Phase {
              Draft
              Done

              transitions {
                Start: init => Draft
                Skip: init => Done
              }
            }

            shape Job {
              Status: Phase

              transitions on Status { }
            }
            """;
        var analysis = Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Code == DiagnosticCodes.UnreachableState);

        var union = analysis.Modules[0].Declarations.OfType<UnionDecl>().Single();
        var block = analysis.Modules[0].Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.Empty(block.Entries);
        Assert.True(TransitionDecoration.Decorates(block));
        Assert.Equal(["Draft", "Done"], TransitionGraph.Of(block, union).StartStates);
        Assert.Equal(["Draft", "Done"], TransitionGraph.Of(block, union).FinalStates);
        Assert.Contains("Start", DocumentationMarkdownEmitter.Emit(analysis.Modules[0]).Split("### `Job`")[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockThatWritesNothing_OverAUnionWithArrows_Decorates()
    {
        var source = Door("", "", rows: "")
            .ReplaceOnce("    Go\n\n", "")
            .ReplaceOnce("    Bump(j: Integer)\n", "");
        Assert.Equal(-1, source.IndexOf("Bump(j", StringComparison.Ordinal));
        var analysis = Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var block = analysis.Modules[0].Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.True(TransitionDecoration.Decorates(block));
        // A block as written, before the expansion, does not.
        var written = TrulicParser.Parse(source).Declarations.OfType<ShapeDecl>().Single().Transitions!;
        Assert.False(TransitionDecoration.Decorates(written));
    }

    [Fact]
    public void ALabeledCheck_OnATransitionOfTwoArrows_AndOnAnOverloadedOne_IsDeclaredOnce()
    {
        var source = Door(
            GoClauses.Replace("check N > 0", "check \"positive\" N > 0", StringComparison.Ordinal),
            BumpClauses.Replace("check j < 100", "check \"small\" j < 100", StringComparison.Ordinal));
        Assert.DoesNotContain(Analyze(source).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ALabel_TheBlockWritesTwice_IsTRULIC2074_OnceAtEachClause()
    {
        var source = Door(
            GoClauses.Replace("check N > 0", "check \"same\" N > 0", StringComparison.Ordinal),
            BumpClauses.Replace("check j < 100", "check \"same\" j < 100", StringComparison.Ordinal));
        var hits = Analyze(source).Diagnostics.Where(d => d.Code == DiagnosticCodes.DuplicateCheckLabel).ToList();
        Assert.All(hits, hit => Assert.Contains("'same'", hit.Message, StringComparison.Ordinal));
        Assert.Equal(
            [LineOf(source, "check \"same\" N > 0"), LineOf(source, "check \"same\" j < 100")],
            hits.Select(hit => hit.Location.Line));
    }

    [Fact]
    public void AFaultInAClause_IsReportedOnce_ForEveryCopyOfIt()
    {
        // `10 / j` stands on both overloads of Bump; `N / 0`-style faults on
        // both arrows of Go. Each is one fault in the source.
        var source = Door(
            GoClauses.Replace("check N > 0", "check 10 / N > 0", StringComparison.Ordinal),
            BumpClauses.Replace("check j < 100", "check 10 / j < 100", StringComparison.Ordinal));
        var divisions = Analyze(source).Diagnostics.Where(d => d.Code == DiagnosticCodes.DivisionByZeroNotGuarded).ToList();
        var line = LineOf(source, "check 10 / N > 0");
        Assert.Equal(
            [(line, "`N`"), (line + 4, "`j`")],
            divisions.Select(d => (d.Location.Line, d.Message.Split(' ')[1])).Order());
    }

    [Fact]
    public void AMissingRejectionRow_ForAClauseOnAnOverloadedTransition_IsReportedOnce()
    {
        var source = Door(GoClauses, BumpClauses,
            DoorRows.ReplaceOnce("      Bump(Door.Fresh, 100) rejects DoorError.Big\n", ""));
        var hit = Assert.Single(Analyze(source).Diagnostics, d => d.Code == DiagnosticCodes.MissingRejectionVerification);
        Assert.Equal(LineOf(source, "check j < 100"), hit.Location.Line);
    }

    [Fact]
    public void AClauseOnAnOverloadedTransition_IsOneMutationSite_EditedInEveryOverload()
    {
        var analysis = Analyze(Door(GoClauses, BumpClauses));
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var variants = MutationVariantGenerator.Generate(analysis.Modules[0], analysis.Modules)
            .Where(v => v.TargetFqn == "Test.Copies.Door")
            .ToList();
        // `j < 100` once, `N + j` once, `N + 1` once and `N > 0` once.
        var less = Assert.Single(variants, v => v.Op == MutationOp.RelationalSwap && v.Original == "<");
        Assert.Single(variants, v => v.Op == MutationOp.RelationalSwap && v.Original == ">");
        Assert.Equal(2, variants.Count(v => v.Op == MutationOp.ArithmeticSwap && v.Original == "+"));

        var bumps = less.Module.Declarations.OfType<ShapeDecl>().Single().Transitions!.Entries
            .Where(e => e.Name == "Bump")
            .ToList();
        Assert.Equal(2, bumps.Count);
        Assert.All(bumps, bump => Assert.NotEqual("<",
            Assert.IsType<BinaryExpr>(Assert.Single(bump.Arrows).Checks[0].Condition).Operator));
    }

    [Fact]
    public void AnUnknownTrackerInAClausesFulfills_WarnsOnce_AtTheClauseTheBlockWrites()
    {
        var source = Door(GoClauses + "\n      fulfills(\"SPEC-1\")", BumpClauses + "\n      fulfills(\"SPEC-2\")");
        var analysis = Analyze(source);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var md = DocumentationMarkdownEmitter.Emit(analysis.Modules[0], out var diagnostics);
        // Each arrow the clause stands on lists it, on the shape's page.
        Assert.Contains("- **Go: Open -> Shut** — fulfills `SPEC-1`\n- **Go: Shut -> Open** — fulfills `SPEC-1`\n", md, StringComparison.Ordinal);
        Assert.Equal(
            [("SPEC-1", LineIs(source, "    Go")), ("SPEC-2", LineIs(source, "    Bump(j: Integer)"))],
            diagnostics.Where(d => d.Code == DiagnosticCodes.FulfillsUnknownTracker)
                .Select(d => (d.Message.Split('\'')[1], d.Location.Line))
                .Order());
    }
}
