using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Formatting;

/// <summary>A piece of code that code writes or quotes, such as a suggested verify row or the pattern of a
/// match arm, as <see cref="Formatter"/> lays it out alone.</summary>
internal enum FragmentKind
{
    Expression,
    Pattern,
    Block,

    /// <summary>The body of a match arm: a block, or a statement.</summary>
    ArmBody,

    /// <summary>A match arm on one line; a block body shows as <c>{ … }</c>.</summary>
    MatchArm,
    TableRow,

    /// <summary>A row of a function's verify block, <c>(inputs) == expected</c>.</summary>
    FunctionVerifyRow,

    /// <summary>A row of a type alias's verify block, written <c>(value) == expected</c> and laid out with
    /// the value bare, <c>value == expected</c>.</summary>
    TypeAliasVerifyRow,

    /// <summary>A row of a <c>transitions</c> block's verify block, <c>Op(state) is { … }</c>.</summary>
    TransitionVerifyRow,
}

/// <summary>The declaration whose verify block holds a row: the form a row is written and quoted in.</summary>
public enum VerifyRowOwner
{
    Function,
    TypeAlias,
    Transitions,
}

internal sealed partial class TreeDocBuilder
{
    /// <summary>A module that holds <paramref name="text"/> in the place where a fragment of
    /// <paramref name="kind"/> is written, so that the parser reads it in that place.</summary>
    public static string FragmentHost(FragmentKind kind, string text)
    {
        const string head = "module Fragment\n\npure F(): Integer";
        return kind switch
        {
            FragmentKind.Expression when text.TrimStart().StartsWith("fold", StringComparison.Ordinal) =>
                $"{head} {{\n  return {text}\n}}\n",
            FragmentKind.Expression => $"{head} {{\n  return 0\n  verify \"v\" {{ () == f({text}) }}\n}}\n",
            FragmentKind.Pattern => $"{head} {{\n  return match x {{\n    {text} => 0\n  }};\n}}\n",
            FragmentKind.Block => $"{head} {text}\n",
            FragmentKind.ArmBody => $"{head} {{\n  return match x {{\n    _ => {text}\n  }};\n}}\n",
            FragmentKind.MatchArm => $"{head} {{\n  return match x {{\n    {text}\n  }};\n}}\n",
            FragmentKind.TableRow => $"{head} {{\n  return match (x, y) {{\n    {text}\n  }};\n}}\n",
            FragmentKind.FunctionVerifyRow => $"{head} {{\n  return 0\n\n  verify \"v\" {{\n    {text}\n  }}\n}}\n",
            FragmentKind.TypeAliasVerifyRow => $"module Fragment\n\ntype T: Integer\n  verify \"v\" {{\n    {text}\n  }}\n",
            FragmentKind.TransitionVerifyRow =>
                $"module Fragment\n\nentity E {{\n  S: Integer\n\n  transitions on S {{\n    verify \"v\" {{\n      Start(0) == 0\n      {text}\n    }}\n  }}\n}}\n",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    /// <summary>The node of the fragment in a tree of <see cref="FragmentHost"/>; null when the parser read
    /// something else there, or more than one node where the host holds one.</summary>
    public static SyntaxNode? FragmentNode(SyntaxTree tree, FragmentKind kind)
    {
        var nodes = tree.Root.DescendantNodesAndSelf();
        SyntaxNode? In(SyntaxKind container, SyntaxKind? entry = null) =>
            nodes.FirstOrDefault(n => n.Kind == container) is { } found
                ? Only(entry is { } entryKind ? found.ChildNodes(entryKind) : found.ChildNodes())
                : null;
        return kind switch
        {
            FragmentKind.Expression => nodes.Any(n => n.Kind == SyntaxKind.VerifyBlock) ? In(SyntaxKind.ArgumentList) : In(SyntaxKind.ReturnStatement),
            FragmentKind.Pattern => In(SyntaxKind.MatchExpression, SyntaxKind.MatchArm)?.ChildNodes().FirstOrDefault(),
            FragmentKind.Block => In(SyntaxKind.Module, SyntaxKind.FunctionDeclaration)?.ChildNode(SyntaxKind.Block),
            FragmentKind.ArmBody => In(SyntaxKind.MatchExpression, SyntaxKind.MatchArm)?.ChildNodes().LastOrDefault(),
            FragmentKind.MatchArm => In(SyntaxKind.MatchExpression, SyntaxKind.MatchArm),
            FragmentKind.TableRow => In(SyntaxKind.TableExpression, SyntaxKind.TableRow),
            FragmentKind.TransitionVerifyRow => Only(nodes.Where(n => n.Kind == SyntaxKind.VerifyRow).Skip(1)),
            _ => In(SyntaxKind.VerifyBlock, SyntaxKind.VerifyRow),
        };
    }

    private static SyntaxNode? Only(IEnumerable<SyntaxNode> nodes)
    {
        SyntaxNode? only = null;
        foreach (var node in nodes)
        {
            if (only is not null)
                return null;
            only = node;
        }
        return only;
    }

    private bool _isFragment;

    /// <summary>The doc of <paramref name="node"/> laid out alone as a fragment of <paramref name="kind"/>,
    /// with the comments inside it and none outside it.</summary>
    public Doc BuildFragment(SyntaxNode node, FragmentKind kind, bool includeDecisions = true)
    {
        _includeDecisions = includeDecisions;
        _within = node.Span;
        _isFragment = true;
        _leadingCursor = IndexOf(First(node));
        return kind switch
        {
            FragmentKind.Expression => BuildExpressionFragment(node),
            FragmentKind.Pattern => BuildArmPattern(
                node,
                hasGuard: EnclosingMatchArm(node) is { } arm
                    && arm.ChildNode(SyntaxKind.GuardClause) is not null),
            FragmentKind.Block => BuildBlock(node, statementsOnly: true),
            FragmentKind.ArmBody => node.Kind == SyntaxKind.Block ? BuildBlock(node) : BuildStatement(node),
            FragmentKind.MatchArm => BuildMatchArm(node, elideBlock: true),
            FragmentKind.TableRow => BuildTableRow(node),
            FragmentKind.TypeAliasVerifyRow => BuildAssertion(node, bareInput: true),
            _ => BuildAssertion(node),
        };
    }

    private static SyntaxNode? EnclosingMatchArm(SyntaxNode node)
    {
        var current = node;
        while (current.Parent is { Kind: SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern } paren)
            current = paren;
        return current.Parent is { Kind: SyntaxKind.MatchArm } arm ? arm : null;
    }

    private Doc BuildExpressionFragment(SyntaxNode node)
    {
        var current = node;
        while (current.Parent is { Kind: SyntaxKind.ParenthesizedExpression } paren)
            current = paren;
        if (current.Parent is { Kind: SyntaxKind.GuardClause, Parent: { Kind: SyntaxKind.MatchArm } arm }
            && EndsWithUnpayloadedWhenBinder(arm.ChildNodes().First())
            && FirstEmittedToken(node)?.Kind is TokenKind.Minus or TokenKind.LBracket)
        {
            return Doc.Concat(T("("), Expr(node), T(")"));
        }
        return Expr(node);
    }
}
