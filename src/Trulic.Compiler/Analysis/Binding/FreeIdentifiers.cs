using System;
using System.Collections.Generic;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

internal static class FreeIdentifiers
{
    public static void CollectHeads(AstNode? node, ISet<string> into)
    {
        if (node is null) return;
        switch (node)
        {
            case IdentifierExpr id:
                into.Add(id.Name);
                return;
            case QualifiedIdentifierExpr q:
                if (q.Parts.Count > 0) into.Add(q.Parts[0]);
                return;
        }
        foreach (var child in AstWalk.Children(node))
            CollectHeads(child, into);
    }

    public static void CollectEvaluatedHeads(AstNode? node, ISet<string> into)
    {
        if (node is null) return;
        switch (node)
        {
            case IdentifierExpr id:
                into.Add(id.Name);
                return;
            case QualifiedIdentifierExpr q:
                if (q.Parts.Count > 0) into.Add(q.Parts[0]);
                return;
        }
        foreach (var child in AstWalk.EvaluatedChildren(node))
            CollectEvaluatedHeads(child, into);
    }

    public static bool ReferencesName(AstNode? node, string name) =>
        ReferencesAny(node, n => string.Equals(n, name, StringComparison.Ordinal));

    public static bool ReferencesNameOutside(AstNode? node, AstNode excluded, string name)
    {
        if (node is null || ReferenceEquals(node, excluded)) return false;
        switch (node)
        {
            case IdentifierExpr id:
                return string.Equals(id.Name, name, StringComparison.Ordinal);
            case QualifiedIdentifierExpr q:
                return q.Parts.Count > 0 && string.Equals(q.Parts[0], name, StringComparison.Ordinal);
        }
        foreach (var child in AstWalk.Children(node))
            if (ReferencesNameOutside(child, excluded, name)) return true;
        return false;
    }

    public static bool ReferencesAny(AstNode? node, Func<string, bool> predicate)
    {
        if (node is null) return false;
        switch (node)
        {
            case IdentifierExpr id:
                return predicate(id.Name);
            case QualifiedIdentifierExpr q:
                return q.Parts.Count > 0 && predicate(q.Parts[0]);
        }
        foreach (var child in AstWalk.Children(node))
            if (ReferencesAny(child, predicate)) return true;
        return false;
    }
}
