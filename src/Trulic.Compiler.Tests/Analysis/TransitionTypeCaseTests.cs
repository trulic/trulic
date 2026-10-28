using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A union's type cases in a <c>transitions</c> block (#744 with #1241, D8).
/// A type case is a fact member of a group over its union, named by its
/// type, and a state of a block over its union, named by its type in
/// sources and <c>never</c>; an arrow enters it with a value of its type,
/// which the typed table reads at the union slot. Fact coverage owes every
/// (state, member) pair, type cases included on both sides.
/// </summary>
public class TransitionTypeCaseTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics;

    private static List<string> Errors(string source) =>
        [.. Analyze(source)
            .Where(d => d.Severity == DiagnosticSeverity.Error
                && d.Code is not (DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification))
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}")];

    private const string CardEvents = """
        module Test.Tally

        shape Card {
          Number: Integer
        }

        union Ev(Card) {
          Stop
        }

        shape Tally {
          Total: Integer

          transitions {
            init { Total: 0 }
            Ev {
        {{members}}
            }

            verify "tally" {
              [Ev.Stop] is { Total: 0 }
        {{rows}}
            }
          }
        }
        """;

    private static string Tally(string members, string rows = "") =>
        CardEvents.Replace("{{members}}", members, StringComparison.Ordinal)
            .Replace("{{rows}}", rows, StringComparison.Ordinal);

    [Fact]
    public void AGroupOverAUnionWithATypeCase_OwesTheTypeCase()
    {
        var errors = Errors(Tally("      Stop: _ => unchanged"));

        var coverage = Assert.Single(errors, e => e.StartsWith(DiagnosticCodes.NonExhaustiveProjection, StringComparison.Ordinal));
        Assert.Contains("does not handle fact 'Card' of 'Ev'", coverage, StringComparison.Ordinal);
        Assert.Contains("add `Card: _ => unchanged`", Analyze(Tally("      Stop: _ => unchanged"))
            .Single(d => d.Code == DiagnosticCodes.NonExhaustiveProjection).Help, StringComparison.Ordinal);
    }

    [Fact]
    public void ATypeCase_IsAFactMember_NamedByItsType_AndItsBindingIsTheHeldValue()
    {
        Assert.Empty(Errors(Tally(
            "      Card c: _ => with { Total: Total + c.Number }\n      Stop: _ => unchanged",
            "      [Card { Number: 2 }, Ev.Stop, Card { Number: 3 }] is { Total: 5 }")));
    }

    [Fact]
    public void ATypeCaseMember_ReadsOnlyTheFieldsOfItsType()
    {
        var errors = Errors(Tally(
            "      Card c: _ => with { Total: Total + c.Missing }\n      Stop: _ => unchanged",
            "      [Card { Number: 2 }] is { Total: 2 }"));

        Assert.Contains(errors, e => e.Contains("'Missing'", StringComparison.Ordinal));
    }

    private const string Machine = """
        module Test.Machine

        shape Card {
          Number: Integer
        }

        union Ev {
          Go
          Stop
        }

        union St(Card) {
          Idle
          Running

          transitions {
            init Idle
            Start: Idle => Running
            Park(c: Card): Running => c
            Resume: Card => Idle
        {{extra}}
            Ev {
        {{facts}}
            }

            verify "moves" {
              Start(Idle) == Running
              Park(Running, Card { Number: 1 }) == Card { Number: 1 }
              Resume(Card { Number: 1 }) == Idle
              Resume(Idle) rejects NotAllowed
              [Ev.Go] == Running
            }
          }
        }
        """;

    private static string StMachine(string facts, string extra = "") =>
        Machine.Replace("{{facts}}", facts, StringComparison.Ordinal)
            .Replace("{{extra}}", extra, StringComparison.Ordinal);

    private const string AllFacts = "      Go: Idle => Running\n      Go: _ => unchanged\n      Stop: _ => unchanged";

    [Fact]
    public void ATypeCase_IsAState_NamedByItsType_AndEnteredByAValueOfItsType()
    {
        Assert.Empty(Errors(StMachine(AllFacts)));

        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(StMachine(AllFacts))]);
        var module = analysis.Analyses!.Modules[0];
        var union = module.Declarations.OfType<UnionDecl>().Single(u => u.Name == "St");
        var graph = TransitionGraph.Of(union.Transitions!, union, TransitionTargets.EnteredBy(analysis.Analyses!.For(module)));
        Assert.Equal(["Card", "Idle", "Running"], graph.States);
        Assert.True(graph.HasEdge("Running", "Card"));
        Assert.True(graph.HasEdge("Card", "Idle"));
        Assert.Empty(graph.Unplaced);
    }

    [Fact]
    public void FactCoverage_OwesEveryTypeCaseState()
    {
        var coverage = Assert.Single(
            Errors(StMachine("      Go: Idle => Running\n      Go: Running => unchanged\n      Stop: _ => unchanged")),
            e => e.StartsWith(DiagnosticCodes.NonExhaustiveProjection, StringComparison.Ordinal));
        Assert.Contains("does not handle fact 'Go' of 'Ev' in state 'Card'", coverage, StringComparison.Ordinal);
    }

    [Fact]
    public void NeverNamesATypeCaseState()
    {
        var diagnostics = Analyze(StMachine(AllFacts, "    never Card => Running"));

        Assert.DoesNotContain(diagnostics, d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Contains(diagnostics, d => d.Code == DiagnosticCodes.NeverHoldsButRouteExists
            && d.Message.Contains("'Card' still reaches 'Running' through Card => Idle => Running", StringComparison.Ordinal));
    }

    /// <summary>A type case holds a value, so it cannot be the state a block
    /// starts in: nothing names the value it would hold.</summary>
    [Fact]
    public void InitCannotNameATypeCase()
    {
        var source = StMachine(AllFacts).Replace("init Idle", "init Card", StringComparison.Ordinal);
        var error = Assert.Single(
            Errors(source),
            e => e.StartsWith(DiagnosticCodes.InvalidTransitionState, StringComparison.Ordinal));
        Assert.Contains("type case 'Card'", error, StringComparison.Ordinal);

        // The whole message and its help (local review N1 of c90d0c02).
        var diagnostic = Assert.Single(Analyze(source), d => d.Code == DiagnosticCodes.InvalidTransitionState);
        Assert.Equal(
            "`init Card` in union 'St' names the type case 'Card' of union 'St', which holds a value of its type that `init` cannot name",
            diagnostic.Message);
        Assert.Equal(
            "start in an inline case, or enter 'Card' with a creation arrow that gives its value: `Start(v: Card): init => v`",
            diagnostic.Help);
    }

    /// <summary>
    /// A row of facts in a block with several groups folds through the group
    /// its first fact names. A type-case fact is written as its value, so it
    /// names the group whose union holds its type.
    /// </summary>
    [Fact]
    public void ARowsFirstFact_WrittenAsATypeCasesValue_NamesTheGroupWhoseUnionHoldsIt()
    {
        var source = StMachine(AllFacts)
            .Replace("union Ev {", "union Net(Card) {\n  Settled\n}\n\nunion Ev {", StringComparison.Ordinal)
            .Replace("    verify \"moves\" {",
                "    Net {\n"
                + "      Card c: Running => Idle when c.Number > 0\n"
                + "      Card: _ => unchanged\n"
                + "      Settled: _ => unchanged\n"
                + "    }\n\n"
                + "    verify \"network\" {\n"
                + "      [Card { Number: 2 }] from Running == Idle\n"
                + "      [Card { Number: 0 }] from Running == Running\n"
                + "      [Card { Number: 2 }, Net.Settled] == Idle\n"
                + "    }\n\n"
                + "    verify \"moves\" {", StringComparison.Ordinal);

        Assert.Contains("verify \"network\"", source, StringComparison.Ordinal);

        Assert.Empty(Errors(source));
    }

    /// <summary>
    /// A row of facts credits the type case each value enters (#744 with
    /// #1241, D8; Codex on c90d0c02): a value written without a variant
    /// spelling (<c>[1, 2, 3]</c>, <c>2</c>, <c>Card { … }</c>) is read at
    /// the union slot, where the typed table says which case it fills. So a
    /// moving arm of a type-case member is owed no row once a row takes it,
    /// and a guarded one none once a row ends with it in its target.
    /// </summary>
    [Theory]
    [InlineData("List<Integer>", "List<Integer> xs: _ => with { Total: Total + xs.length() }", "[[1, 2, 3]] is { Total: 3 }")]
    [InlineData("Integer", "Integer n: _ => with { Total: Total + n }", "[2, Ev.Stop, 3] is { Total: 5 }")]
    [InlineData("Card", "Card c: _ => with { Total: Total + c.Number }", "[Card { Number: 2 }] is { Total: 2 }")]
    public void ARowOfFacts_CreditsTheTypeCaseEachValueEnters(string held, string member, string row)
    {
        var source = Tally($"      {member}\n      Stop: _ => unchanged", $"      {row}")
            .Replace("union Ev(Card)", $"union Ev({held})", StringComparison.Ordinal);

        Assert.Empty(Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    [Theory]
    [InlineData("Integer", "Integer n: Running => Idle when n > 0\n      Integer: _ => unchanged", "[Ev.Go, 2] == Idle", "[Ev.Go, 0] == Running")]
    [InlineData("List<Integer>", "List<Integer> xs: Running => Idle when xs.length() > 1\n      List<Integer> rest: _ => unchanged", "[Ev.Go, [1, 2]] == Idle", "[Ev.Go, [1]] == Running")]
    public void ARowOfFacts_EndingWithATypeCasesValue_CreditsItsGuardedTarget(string held, string member, string moves, string stays)
    {
        var source = StMachine(AllFacts + "\n      " + member)
            .Replace("union Ev {", $"union Ev({held}) {{", StringComparison.Ordinal)
            .Replace("      [Ev.Go] == Running\n", $"      [Ev.Go] == Running\n      {moves}\n      {stays}\n", StringComparison.Ordinal);

        Assert.Contains(moves, source, StringComparison.Ordinal);
        Assert.Empty(Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    /// <summary>A row whose first fact is a type case's value written
    /// without a construction (<c>[2]</c>, <c>[[1]]</c>) names the group
    /// whose union holds a case of its type, as <c>Card { … }</c> does.</summary>
    [Theory]
    [InlineData("Integer", "Integer n", "n > 0", "Integer", "2", "0")]
    [InlineData("List<Integer>", "List<Integer> xs", "xs.length() > 1", "List<Integer> rest", "[1, 2]", "[1]")]
    public void ARowsFirstFact_WrittenAsAnUnspelledTypeCaseValue_NamesTheGroupWhoseUnionHoldsIt(
        string held, string head, string guard, string member, string moving, string staying)
    {
        var source = StMachine(AllFacts)
            .Replace("union Ev {", $"union Net({held}) {{\n  Settled\n}}\n\nunion Ev {{", StringComparison.Ordinal)
            .Replace("    verify \"moves\" {",
                "    Net {\n"
                + $"      {head}: Running => Idle when {guard}\n"
                + $"      {member}: _ => unchanged\n"
                + "      Settled: _ => unchanged\n"
                + "    }\n\n"
                + "    verify \"network\" {\n"
                + $"      [{moving}] from Running == Idle\n"
                + $"      [{staying}] from Running == Running\n"
                + $"      [{moving}, Net.Settled] == Idle\n"
                + "    }\n\n"
                + "    verify \"moves\" {", StringComparison.Ordinal);

        Assert.Contains("verify \"network\"", source, StringComparison.Ordinal);
        Assert.Empty(Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }
}
