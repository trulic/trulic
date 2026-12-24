using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

/// <summary>Reduces a function body to a number for what one decision in it does. The result reads nothing that runs
/// after the decision, so an order can be compared where a body holds a value or a rejection that the proof tier does
/// not encode. A step that this class drops only adds inputs, so two equal reductions still mean one order.</summary>
internal sealed class DecisionNumber
{
    private readonly BoundExpr _decision;
    private readonly BoundExpr _number;
    private readonly BoundType _whole;
    private readonly BoundLiteral _elsewhere;

    private DecisionNumber(BoundExpr decision, BoundExpr number, int elsewhere)
    {
        _decision = decision;
        _number = number;
        _whole = Whole(decision.Location);
        _elsewhere = Of(elsewhere, decision.Location);
    }

    /// <summary>What <paramref name="body"/> gives when <paramref name="decision"/> gives <paramref name="number"/> and
    /// each path without it gives <paramref name="elsewhere"/>. Null when the reduction cannot reach the decision.</summary>
    public static BoundExpr? In(BoundBlock body, BoundExpr decision, BoundExpr number, int elsewhere) =>
        new DecisionNumber(decision, number, elsewhere).Block(body);

    /// <summary>The number that <paramref name="numbers"/> gives the arm that <paramref name="decision"/> takes in
    /// <paramref name="body"/>.</summary>
    public static BoundExpr? OfArm(BoundBlock body, BoundExpr decision, IReadOnlyList<int> numbers)
    {
        var whole = Whole(decision.Location);
        BoundExpr Number(int i) => Of(numbers[i], decision.Location);
        BoundExpr? numbered = decision switch
        {
            BoundMatch match => match with { Type = whole, Arms = [.. match.Arms.Select((arm, i) => arm with { Body = Number(i) })] },
            BoundTable table => table with { Type = whole, Rows = [.. table.Rows.Select((row, i) => row with { Result = Number(i) })] },
            _ => null,
        };
        return numbered is null ? null : In(body, decision, numbered, elsewhere: numbers.Count);
    }

    public static BoundLiteral Of(int value, SourceLocation location) => new(
        Synthesis.NoSyntax, Whole(location), LiteralKind.Integer, value.ToString(System.Globalization.CultureInfo.InvariantCulture))
    { Synthesized = true, SynthesizedAt = location };

    private static BoundType Whole(SourceLocation location) =>
        BoundType.Made("Integer", new BoundTypeIdentity.BuiltIn("Integer"), [], location);

    private bool Holds(BoundNode? node) =>
        node is not null && HirWalk.DescendantsAndSelf(node).Any(inner => ReferenceEquals(inner, _decision));

    private BoundConditional Either(BoundExpr condition, BoundExpr then, BoundExpr otherwise) =>
        new(Synthesis.NoSyntax, _whole, condition, then, otherwise)
        { Synthesized = true, SynthesizedAt = condition.Location };

    private BoundExpr? Block(BoundBlock block, int start = 0)
    {
        var kept = ImmutableArray.CreateBuilder<BoundStmt>();
        BoundExpr? Ending(BoundExpr? result) => result is null || kept.Count == 0 ? result
            : new BoundBlock(Synthesis.NoSyntax, _whole, kept.ToImmutable(), result)
            { Synthesized = true, SynthesizedAt = block.Location, SynthesizedForm = BoundBlockForm.Block };

        for (var i = start; i < block.Statements.Length; i++)
        {
            var statement = block.Statements[i];
            if (Holds(statement))
                return Ending(statement switch
                {
                    BoundLet let => Value(let.Value),
                    BoundReturn returned => Value(returned.Value),
                    BoundReject rejected => Value(rejected.Error),
                    BoundEmit emitted => Value(emitted.Event),
                    BoundExpressionStatement expression => Value(expression.Expression),
                    BoundIf branch when Holds(branch.Condition) => Value(branch.Condition),
                    BoundIf branch when Holds(branch.Then) =>
                        Block(branch.Then) is { } then ? Either(branch.Condition, then, _elsewhere) : null,
                    BoundIf { Else: { } other } branch =>
                        Block(other) is { } otherwise ? Either(branch.Condition, _elsewhere, otherwise) : null,
                    _ => null,
                });
            if (statement is BoundLet)
                kept.Add(statement);
            else if (statement is BoundIf { Else: null, Then.Statements: [.., BoundReturn or BoundReject] } guard)
                return Block(block, i + 1) is { } rest ? Ending(Either(guard.Condition, _elsewhere, rest)) : null;
        }
        return Holds(block.Result) ? Ending(Value(block.Result!)) : null;
    }

    private BoundExpr? Value(BoundExpr written)
    {
        var value = HirBinder.Unwrap(written);
        if (ReferenceEquals(value, _decision)) return _number;
        switch (value)
        {
            case BoundLambda:
                return null;
            case BoundBlock block:
                return Block(block);
            case BoundConditional choice when !Holds(choice.Condition):
                return Branches([choice.Then, choice.Else]) is [var then, var otherwise] ? Either(choice.Condition, then, otherwise) : null;
            case BoundMatch match when !Holds(match.Subject):
                return Branches(match.Arms.Select(arm => arm.Body)) is { } bodies
                    ? match with { Type = _whole, Arms = [.. match.Arms.Select((arm, i) => arm with { Body = bodies[i] })] }
                    : null;
            case BoundTable table when !table.Inputs.Any(Holds):
                return Branches(table.Rows.Select(row => row.Result)) is { } results
                    ? table with { Type = _whole, Rows = [.. table.Rows.Select((row, i) => row with { Result = results[i] })] }
                    : null;
            default:
                return HirWalk.Children(value).FirstOrDefault(Holds) is BoundExpr operand ? Value(operand) : null;
        }
    }

    // One arrow with two source states stands in an arm for each.
    private List<BoundExpr>? Branches(IEnumerable<BoundExpr> branches)
    {
        var reduced = new List<BoundExpr>();
        foreach (var branch in branches)
        {
            if ((Holds(branch) ? Value(branch) : _elsewhere) is not { } value) return null;
            reduced.Add(value);
        }
        return reduced;
    }
}
