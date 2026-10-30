using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A field machine's <c>init { … }</c> record may seed the governed field
/// with any value of its union, a case with a payload (<c>Spot.Held(2)</c>,
/// <c>Held { Amount: 2 }</c>) or a type case's value (<c>Card { … }</c>),
/// and the block starts in the case that value enters (Codex 4404134725).
/// Before, only a bare or qualified name was read as a state, and any other
/// value was TRULIC2006. The one case is what every reader of the start
/// state reads: the start node of the graph, the diagram, the docs page and
/// docs.json, and where rows of facts begin.
/// </summary>
public class SeededStartStateTests
{
    private static string Meter(string seed, string facts = "") => $$"""
        module Test.Seeded

        shape Card {
          Number: Integer
        }

        union Spot(Card) {
          Free
          Held(Amount: Integer)
          Done
        }

        union Ev {
          Tick
          Finish
        }

        shape Meter {
          Spot: Spot
          Count: Integer

          transitions on Spot {
            init { Spot: {{seed}}, Count: 0 }
            Ev {
              Tick: _ => with { Count: Count + 1 }
              Finish: [Card, Held] => Done
              Finish: _ => unchanged
        {{facts}}
            }

            verify "meter" {
              [Ev.Tick] is { Count: 1 }
              [Ev.Tick, Ev.Finish] is { Spot: Spot.Done, Count: 1 }
            }
          }
        }
        """;

    private static AnalysisResult Analyze(string source) => SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);

    private static IEnumerable<string> Errors(AnalysisResult result) =>
        result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}");

    [Theory]
    [InlineData("Spot.Held(2)", "Held")]
    [InlineData("Held(2)", "Held")]
    [InlineData("Held { Amount: 2 }", "Held")]
    [InlineData("Spot.Held { Amount: 2 }", "Held")]
    [InlineData("Card { Number: 2 }", "Card")]
    [InlineData("Spot.Free", "Free")]
    [InlineData("Free", "Free")]
    public void AFieldMachineSeededWithAValue_StartsInTheCaseItEnters(string seed, string start)
    {
        var source = Meter(seed);
        var result = Analyze(source);
        // A row folds from the seed: from `Free`, `Finish` keeps the state.
        var errors = Errors(result).ToList();
        if (start == "Free")
            Assert.All(errors, error => Assert.DoesNotContain("TRULIC2006", error, StringComparison.Ordinal));
        else
            Assert.Equal([], errors);

        var module = Assert.Single(result.Modules);
        var meter = module.Declarations.OfType<ShapeDecl>().Single(s => s.Name == "Meter");
        var spot = module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "Spot");
        Assert.Equal([start], TransitionGraph.Of(meter.Transitions!, spot).StartStates);

        var diagram = MermaidEmitter.Emit(meter, spot).Diagram;
        Assert.Contains($"{MermaidEmitter.StartNode} --> {start}\n", diagram.Replace("\r\n", "\n"), StringComparison.Ordinal);

        var page = DocumentationMarkdownEmitter.Emit(module);
        Assert.Contains($"**Starts as:** `{start}`", page, StringComparison.Ordinal);

        var json = Regex.Replace(DocumentationJsonEmitter.Emit(result.Modules, result), @"\s", "");
        Assert.Contains($"\"startStates\":[\"{start}\"]", json, StringComparison.Ordinal);
    }

    /// <summary>
    /// A type case's value whose spelling names no case (<c>5</c> for an
    /// <c>Integer</c> case) starts in the case the typed table's conversion
    /// reads, as a target of that value does; analysis writes it on the
    /// modules it returns, which the docs read.
    /// </summary>
    [Fact]
    public void ASeedThatSpellsNoCase_StartsInTheCaseTheTypedTableReads()
    {
        var result = Analyze("""
            module Test.Typed

            union Spot(Integer) {
              Free
              Done
            }

            union Ev {
              Tick
              Finish
            }

            shape Meter {
              Spot: Spot
              Count: Integer

              transitions on Spot {
                init { Spot: 5, Count: 0 }
                Ev {
                  Tick: _ => with { Count: Count + 1 }
                  Finish: Integer => Done
                  Finish: _ => unchanged
                }

                verify "meter" {
                  [Ev.Tick] is { Count: 1 }
                  [Ev.Tick, Ev.Finish] is { Spot: Spot.Done, Count: 1 }
                }
              }
            }
            """);

        Assert.Equal([], Errors(result));
        var module = Assert.Single(result.Modules);
        var meter = module.Declarations.OfType<ShapeDecl>().Single();
        Assert.Equal("Integer", meter.Transitions!.SeededCase);
        Assert.Equal("Integer", meter.Transitions.StartState);
        Assert.Contains("**Starts as:** `Integer`", DocumentationMarkdownEmitter.Emit(module), StringComparison.Ordinal);
    }

    /// <summary>
    /// A seed that enters no case of the union, a function's result, is
    /// still TRULIC2006, and a name that is no case is still the undeclared
    /// variant it was.
    /// </summary>
    [Fact]
    public void ASeedThatNamesNoCase_IsStillRefused()
    {
        var call = Errors(Analyze(Meter("Pick(2)") + """

            pure Pick(n: Integer): Spot
              verify "p" {
                (2) == Spot.Held(2)
              }
            {
              return Spot.Held(n);
            }
            """)).ToList();
        Assert.Contains(call, error => error.StartsWith("TRULIC2006", StringComparison.Ordinal)
            && error.Contains("names no state of union 'Spot'", StringComparison.Ordinal));
    }

    /// <summary>
    /// Rows of facts fold from the seed, so a fact arm taken only from a
    /// state the seeded start does not reach owes a row that starts
    /// <c>from</c> one (ContractValidator reads the same start).
    /// </summary>
    [Fact]
    public void AFactArmTheSeededStartDoesNotReach_OwesAFromRow()
    {
        var source = Meter("Spot.Held(2)", """
                  Bump: Free => with { Count: Count + 10 }
                  Bump: _ => unchanged
            """).Replace("  Finish\n}", "  Finish\n  Bump\n}", StringComparison.Ordinal);
        var owed = Assert.Single(Analyze(source).Diagnostics, d => d.Code == DiagnosticCodes.MissingHappyPathVerification);
        Assert.Contains("from Free", owed.Help, StringComparison.Ordinal);
    }
}
