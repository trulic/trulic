using System;
using System.Collections.Generic;
using System.Text;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// Where a transition reads a field of its host through <c>self</c>. In a scope that binds no <c>self</c>, the host's
/// fields are in scope by name, so <c>self.Field</c> reads the field <c>Field</c> and <c>self.Field.Member</c> reads
/// <c>Member</c> off it. A reader of such a scope takes these reads as the field reads they are, with the field's name
/// as the head of the path.
/// </summary>
internal static class SelfFieldReads
{
    /// <summary>The field path <paramref name="node"/> reads through <c>self</c>, the field first: <c>[Field]</c> for
    /// <c>self.Field</c> and <c>[Field, Member]</c> for <c>self.Field.Member</c>; null when it reads none.</summary>
    internal static IReadOnlyList<string>? PathOf(SyntaxView? node) => node switch
    {
        ParenthesizedExpressionSyntax { Expression: { } inner } => PathOf(inner),
        QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path when path.Parts[0] == "self" => Tail(path.Parts),
        MemberAccessExpressionSyntax member => MemberPathOf(member),
        _ => null,
    };

    private static List<string>? MemberPathOf(MemberAccessExpressionSyntax member)
    {
        var segments = new List<string>();
        SyntaxView? current = member;
        while (current is MemberAccessExpressionSyntax { Object: { } target, MemberName: { } name })
        {
            segments.Add(name);
            current = target;
            while (current is ParenthesizedExpressionSyntax { Expression: { } inner })
                current = inner;
        }
        if (segments.Count == 0)
            return null;
        if (current is NameExpressionSyntax { Name: "self" })
        {
            segments.Reverse();
            return segments;
        }
        if (current is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path && path.Parts[0] == "self")
        {
            segments.Reverse();
            var combined = Tail(path.Parts);
            combined.AddRange(segments);
            return combined;
        }
        return null;
    }

    /// <summary>The field <paramref name="node"/> reads as a whole through <c>self</c>, or null.</summary>
    internal static string? FieldOf(SyntaxView? node) => PathOf(node) is [var field] ? field : null;

    /// <summary>
    /// Collects into <paramref name="into"/> the names <paramref name="node"/> reads at the head of a name or a path,
    /// as <see cref="FreeIdentifiers.CollectHeads"/> does, with each read through <c>self</c> headed by its field.
    /// </summary>
    internal static void CollectHeads(SyntaxView? node, ISet<string> into)
    {
        if (node is null) return;
        if (PathOf(node) is { } path)
        {
            into.Add(path[0]);
            return;
        }
        switch (node)
        {
            case NameExpressionSyntax { Name: { } name }:
                into.Add(name);
                return;
            case NamePatternSyntax { Name: { } name }:
                into.Add(name);
                return;
            case WildcardPatternSyntax { Name: { } name }:
                into.Add(name);
                return;
            case QualifiedNameExpressionSyntax q:
                if (q.Parts.Count > 0) into.Add(q.Parts[0]);
                return;
            case CasePatternSyntax cp:
                if (cp.Parts.Count > 0) into.Add(cp.Parts[0]);
                return;
            case BoundCasePatternSyntax { Name: { } binder }:
                into.Add(binder);
                break;
        }
        foreach (var child in SyntaxWalk.Children(node))
            CollectHeads(child, into);
    }

    /// <summary>Whether <paramref name="predicate"/> holds for a name <see cref="CollectHeads"/> collects from
    /// <paramref name="node"/>.</summary>
    internal static bool ReferencesAny(SyntaxView? node, Func<string, bool> predicate)
    {
        var heads = new HashSet<string>(StringComparer.Ordinal);
        CollectHeads(node, heads);
        foreach (var head in heads)
            if (predicate(head)) return true;
        return false;
    }

    /// <summary>
    /// <paramref name="node"/> with each read through <c>self</c> spelled by its field's name, for a reader that compares
    /// or spells an operand: <c>self.Field</c> becomes <c>Field</c> and <c>self.Field.Member</c> becomes
    /// <c>Field.Member</c>. The expressions around such a read are rebuilt, and a <c>match</c> arm's pattern and any
    /// node that reads no field through <c>self</c> stay as written.
    /// </summary>
    internal static SyntaxView ByName(SyntaxView node)
    {
        var rewritten = RewriteGreen(node.Node);
        return ReferenceEquals(rewritten, node.Node.Green) ? node : Wrap(rewritten);
    }

    private static GreenNode RewriteGreen(SyntaxNode node)
    {
        if (node.Kind != SyntaxKind.ParenthesizedExpression
            && SyntaxView.Of(node) is { } view
            && PathOf(view) is { } path)
        {
            return MakePathGreen(path, node.FirstToken()?.Green.Leading, node.LastToken()?.Green.Trailing);
        }

        if (!ShouldDescend(node.Kind))
            return node.Green;

        var children = node.ChildrenArray;
        GreenElement[]? updated = null;
        var skippedPattern = false;
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is not SyntaxNode childNode)
                continue;
            // A pattern is matched as written; only a guard and a body read values.
            if (node.Kind == SyntaxKind.MatchArm && !skippedPattern && SyntaxViews.IsValue(childNode.Kind))
            {
                skippedPattern = true;
                continue;
            }
            if (node.Kind == SyntaxKind.TableRow && childNode.Kind == SyntaxKind.TablePatternList)
                continue;

            var rewritten = RewriteGreen(childNode);
            if (ReferenceEquals(rewritten, childNode.Green))
                continue;
            if (updated is null)
            {
                updated = new GreenElement[children.Length];
                for (var j = 0; j < children.Length; j++)
                    updated[j] = children[j].GreenElement;
            }
            updated[i] = rewritten;
        }
        return updated is null ? node.Green : new GreenNode(node.Kind, updated);
    }

    private static bool ShouldDescend(SyntaxKind kind) => kind is
        SyntaxKind.ParenthesizedExpression
        or SyntaxKind.BinaryExpression
        or SyntaxKind.UnaryExpression
        or SyntaxKind.MemberAccessExpression
        or SyntaxKind.IndexExpression
        or SyntaxKind.RoundedExpression
        or SyntaxKind.CallExpression
        or SyntaxKind.ArgumentList
        or SyntaxKind.IfExpression
        or SyntaxKind.ElseExpressionClause
        or SyntaxKind.TernaryExpression
        or SyntaxKind.SomeExpression
        or SyntaxKind.MatchExpression
        or SyntaxKind.MatchArm
        or SyntaxKind.GuardClause
        or SyntaxKind.TableExpression
        or SyntaxKind.TableInputList
        or SyntaxKind.TableRow
        or SyntaxKind.ListExpression
        or SyntaxKind.LambdaExpression
        or SyntaxKind.WithExpression
        or SyntaxKind.WithUpdateList
        or SyntaxKind.FieldAssignment
        or SyntaxKind.Block
        or SyntaxKind.ExpressionStatement
        or SyntaxKind.ReturnStatement;

    private static GreenNode MakePathGreen(IReadOnlyList<string> path, GreenTrivia[]? leading, GreenTrivia[]? trailing)
    {
        if (path.Count == 1)
            return new GreenNode(SyntaxKind.NameExpression, [MakeIdentToken(path[0], leading, trailing)]);
        var elements = new GreenElement[path.Count * 2 - 1];
        for (var i = 0; i < path.Count; i++)
        {
            if (i > 0)
                elements[i * 2 - 1] = new GreenToken(TokenKind.Dot, ".", ".", null, null);
            elements[i * 2] = MakeIdentToken(path[i], i == 0 ? leading : null, i == path.Count - 1 ? trailing : null);
        }
        return new GreenNode(SyntaxKind.QualifiedNameExpression, elements);
    }

    private static GreenToken MakeIdentToken(string name, GreenTrivia[]? leading, GreenTrivia[]? trailing) =>
        new(name.Length > 0 && char.IsUpper(name[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier, name, name, leading, trailing);

    private static SyntaxView Wrap(GreenNode green)
    {
        var sb = new StringBuilder(green.FullWidth);
        green.WriteTo(sb, leading: true, trailing: true);
        var tree = new SyntaxTree(sb.ToString(), green, []);
        return SyntaxView.Of(tree.Root)!;
    }

    private static List<string> Tail(IReadOnlyList<string> parts)
    {
        var tail = new List<string>(parts.Count - 1);
        for (var i = 1; i < parts.Count; i++) tail.Add(parts[i]);
        return tail;
    }
}
