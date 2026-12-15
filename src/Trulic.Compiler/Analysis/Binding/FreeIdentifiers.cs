using System;
using System.Collections.Generic;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Binding;

internal static class FreeIdentifiers
{
    public static void CollectHeads(SyntaxView? node, ISet<string> into)
    {
        if (node is null) return;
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

    public static void CollectEvaluatedHeads(SyntaxView? node, ISet<string> into)
    {
        if (node is null) return;
        switch (node)
        {
            case NameExpressionSyntax { Name: { } name }:
                into.Add(name);
                return;
            case QualifiedNameExpressionSyntax q:
                if (q.Parts.Count > 0) into.Add(q.Parts[0]);
                return;
        }
        foreach (var child in SyntaxWalk.EvaluatedChildren(node))
            CollectEvaluatedHeads(child, into);
    }

    public static bool ReferencesName(SyntaxView? node, string name) =>
        ReferencesAny(node, n => string.Equals(n, name, StringComparison.Ordinal));

    public static bool ReferencesNameOutside(SyntaxView? node, SyntaxView excluded, string name)
    {
        if (node is null || node.Equals(excluded)) return false;
        switch (node)
        {
            case NameExpressionSyntax { Name: { } id }:
                return string.Equals(id, name, StringComparison.Ordinal);
            case NamePatternSyntax { Name: { } id }:
                return string.Equals(id, name, StringComparison.Ordinal);
            case WildcardPatternSyntax { Name: { } id }:
                return string.Equals(id, name, StringComparison.Ordinal);
            case QualifiedNameExpressionSyntax q:
                return q.Parts.Count > 0 && string.Equals(q.Parts[0], name, StringComparison.Ordinal);
            case CasePatternSyntax cp:
                return cp.Parts.Count > 0 && string.Equals(cp.Parts[0], name, StringComparison.Ordinal);
            case BoundCasePatternSyntax { Name: { } binder } when string.Equals(binder, name, StringComparison.Ordinal):
                return true;
        }
        foreach (var child in SyntaxWalk.Children(node))
            if (ReferencesNameOutside(child, excluded, name)) return true;
        return false;
    }

    public static bool ReferencesAny(SyntaxView? node, Func<string, bool> predicate)
    {
        if (node is null) return false;
        switch (node)
        {
            case NameExpressionSyntax { Name: { } id }:
                return predicate(id);
            case NamePatternSyntax { Name: { } id }:
                return predicate(id);
            case WildcardPatternSyntax { Name: { } id }:
                return predicate(id);
            case QualifiedNameExpressionSyntax q:
                return q.Parts.Count > 0 && predicate(q.Parts[0]);
            case CasePatternSyntax cp:
                return cp.Parts.Count > 0 && predicate(cp.Parts[0]);
            case BoundCasePatternSyntax { Name: { } binder } when predicate(binder):
                return true;
        }
        foreach (var child in SyntaxWalk.Children(node))
            if (ReferencesAny(child, predicate)) return true;
        return false;
    }
}
