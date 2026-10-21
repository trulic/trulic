using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A `.member` written on a receiver must bind to the WHOLE receiver.
/// <para>
/// C# binds `.member` to a primary expression, so a receiver that lowers to an
/// operator expression rebinds it: `a + b` carrying `.Value` emits
/// `a + b.Value`, which the host reads as `a + (b.Value)` — a different
/// program where it compiles at all, and unparseable where the receiver is a
/// `switch` or a lambda. <see cref="ExpressionEmitter.ReceiverStaysBare"/>
/// decides which receivers may go unwrapped, and this reads the emitted C#
/// back to check the decision.
/// </para>
/// </summary>
public class ReceiverParenthesisationTests
{
    private static readonly SourceLocation Loc = new(1, 1);

    private static IdentifierExpr Id(string name) => new IdentifierExpr(name, Loc);

    /// <summary>
    /// One representative per expression kind. Keyed by TYPE, so
    /// <see cref="EveryExpressionKind_IsClassifiedAsAReceiver"/> can cross it
    /// against the kinds the AST assembly actually declares — a kind added to
    /// the language has no entry and fails there rather than defaulting to
    /// whichever branch happens to be first.
    /// </summary>
    private static readonly Dictionary<Type, AstNode> Representatives = new()
    {
        [typeof(IdentifierExpr)] = Id("a"),
        [typeof(QualifiedIdentifierExpr)] = new QualifiedIdentifierExpr(["Zone", "Utc"], Loc),
        [typeof(MemberAccessExpr)] = new MemberAccessExpr(Id("a"), "Field", Loc),
        [typeof(CallExpr)] = new CallExpr(Id("F"), [Id("a")], Loc),
        [typeof(IndexExpr)] = new IndexExpr(Id("xs"), Id("i"), Loc),
        [typeof(LiteralExpr)] = new LiteralExpr(LiteralKind.Integer, "1", Loc),
        [typeof(ConstructExpr)] = new ConstructExpr(
            new TypeRef("Box", [], Loc), [new FieldAssignment(["X"], Id("a"), Loc)], Loc),
        [typeof(WithExpr)] = new WithExpr(
            Id("b"), [new FieldAssignment(["X"], Id("a"), Loc)], Loc),
        [typeof(ListExpr)] = new ListExpr([Id("a")], Loc),
        [typeof(SomeExpr)] = new SomeExpr(Id("a"), Loc),
        [typeof(NoneExpr)] = new NoneExpr(Loc),
        // Classified so the axis check sees it, and excluded from the emit
        // sweep below: `it` is lowered away by SubjectApplicationLowerer, and
        // ExpressionEmitter throws rather than guessing if one survives.
        [typeof(ItExpr)] = new ItExpr(Loc),
        [typeof(RoundedExpr)] = new RoundedExpr(new BinaryExpr(Id("a"), "/", Id("b"), Loc), "HalfUp", 2, Loc),
        [typeof(BinaryExpr)] = new BinaryExpr(Id("a"), "+", Id("b"), Loc),
        [typeof(UnaryExpr)] = new UnaryExpr("-", Id("a"), Loc),
        [typeof(LambdaExpr)] = new LambdaExpr("x", Id("x"), Loc),
        [typeof(IfExpr)] = new IfExpr(Id("c"), Id("a"), Id("b"), Loc),
        [typeof(MatchExpr)] = new MatchExpr(
            Id("s"), [new MatchArm(Id("_"), null, Id("a"), Loc)], Loc),
        [typeof(TableExpr)] = new TableExpr(
            [Id("s")], [new TableRow([Id("_")], Id("a"), Loc)], Loc),
    };

    /// <summary>
    /// The axis is the AST assembly's own expression kinds, not a list written
    /// beside the rule it checks — a hand-written axis agrees with the
    /// implementation by construction and goes stale in silence.
    /// </summary>
    [Fact]
    public void EveryExpressionKind_IsClassifiedAsAReceiver()
    {
        var declared = typeof(AstNode).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.IsAssignableTo(typeof(AstNode))
                        && t.Name.EndsWith("Expr", StringComparison.Ordinal))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(declared);
        var missing = declared.Where(t => !Representatives.ContainsKey(t))
            .Select(t => t.Name).ToList();

        Assert.True(missing.Count == 0,
            "These expression kinds have no receiver representative, so nothing says "
            + "whether they may carry a `.member` unwrapped: " + string.Join(", ", missing)
            + ". Add one here and classify it.");
    }

    /// <summary>
    /// Appending `.Member` to a receiver yields a member access ON THAT
    /// RECEIVER. Reads the emitted C# with the host's own parser, so it does
    /// not care which shapes the emitter decided to wrap or how it spells the
    /// wrapping — only whether the result means what the Trulic said.
    /// </summary>
    [Fact]
    public void EveryReceiverKind_KeepsItsMemberAccessWhole()
    {
        var wrong = new List<string>();

        foreach (var (kind, node) in Representatives)
        {
            if (node is ItExpr) continue;

            var emitted = ExpressionEmitter.Emit(new MemberAccessExpr(node, "Member", Loc));
            var parsed = SyntaxFactory.ParseExpression(emitted);

            if (parsed.ContainsDiagnostics
                || parsed is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Member" })
            {
                wrong.Add($"{kind.Name} -> {emitted}");
            }
        }

        Assert.True(wrong.Count == 0,
            "`.Member` on these receivers does not parse back as a member access on the whole "
            + "receiver, so the emitted C# means something the Trulic did not say: "
            + string.Join("; ", wrong) + ".");
    }

}
