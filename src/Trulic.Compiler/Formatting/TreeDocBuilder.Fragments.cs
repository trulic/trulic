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

    /// <summary>The body of a match arm: a block, or a statement without its semicolon.</summary>
    ArmBody,

    /// <summary>A match arm on one line; a block body shows as <c>{ … }</c>.</summary>
    MatchArm,
    TableRow,

    /// <summary>A row of a function's verify block, <c>(inputs) == expected</c>.</summary>
    FunctionVerifyRow,

    /// <summary>A row of a <c>transitions</c> block's verify block, <c>Op(state) is { … }</c>.</summary>
    TransitionVerifyRow,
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
            FragmentKind.Expression => $"{head} {{\n  return f({text});\n}}\n",
            FragmentKind.Pattern => $"{head} {{\n  return match x {{\n    {text} => 0\n  }};\n}}\n",
            FragmentKind.Block => $"{head} {text}\n",
            FragmentKind.ArmBody => $"{head} {{\n  return match x {{\n    _ => {text}\n  }};\n}}\n",
            FragmentKind.MatchArm => $"{head} {{\n  return match x {{\n    {text}\n  }};\n}}\n",
            FragmentKind.TableRow => $"{head} {{\n  return table (x) {{\n    {text}\n  }};\n}}\n",
            FragmentKind.FunctionVerifyRow => $"{head}\n  verify \"v\" {{\n    {text}\n  }}\n{{\n  return 0;\n}}\n",
            FragmentKind.TransitionVerifyRow =>
                $"module Fragment\n\nentity E {{\n  S: Integer\n\n  transitions on S {{\n    verify \"v\" {{\n      {text}\n    }}\n  }}\n}}\n",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    /// <summary>The node of the fragment in a tree of <see cref="FragmentHost"/>; null when the parser read
    /// something else there.</summary>
    public static SyntaxNode? FragmentNode(SyntaxTree tree, FragmentKind kind)
    {
        var nodes = tree.Root.DescendantNodesAndSelf();
        return kind switch
        {
            FragmentKind.Expression => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.ArgumentList)?.ChildNodes().SingleOrDefault(),
            FragmentKind.Pattern => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.MatchArm)?.ChildNodes().FirstOrDefault(),
            FragmentKind.Block => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.FunctionDeclaration)?.ChildNode(SyntaxKind.Block),
            FragmentKind.ArmBody => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.MatchArm)?.ChildNodes().LastOrDefault(),
            FragmentKind.MatchArm => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.MatchArm),
            FragmentKind.TableRow => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.TableRow),
            _ => nodes.FirstOrDefault(n => n.Kind == SyntaxKind.VerifyRow),
        };
    }

    /// <summary>The doc of <paramref name="node"/> laid out alone as a fragment of <paramref name="kind"/>,
    /// with the comments inside it and none outside it.</summary>
    public Doc BuildFragment(SyntaxNode node, FragmentKind kind)
    {
        _within = node.Span;
        _leadingCursor = IndexOf(First(node));
        return kind switch
        {
            FragmentKind.Expression => Expr(node),
            FragmentKind.Pattern => BuildPattern(node),
            FragmentKind.Block => BuildBlock(node),
            FragmentKind.ArmBody => node.Kind == SyntaxKind.Block ? BuildBlock(node) : BuildStatement(node, semicolon: false),
            FragmentKind.MatchArm => BuildMatchArm(node, elideBlock: true),
            FragmentKind.TableRow => BuildTableRow(node),
            _ => BuildAssertion(node),
        };
    }
}
