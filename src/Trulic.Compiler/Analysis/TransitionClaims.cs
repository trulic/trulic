using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

public static class TransitionClaims
{
    public const string StateBinding = "state";

    public static string? RowEntryName(VerifyAssertion row) =>
        row.Inputs is [CallExpr { Target: IdentifierExpr target }] ? target.Name : null;

    public static TransitionEntry? EntryOf(ForallBlock block, TransitionsBlock transitions)
    {
        TransitionEntry? found = null;
        foreach (var row in block.Assertions)
        {
            if (row.Inputs is not [CallExpr { Target: IdentifierExpr } call])
                continue;
            var entry = transitions.EntryCalledBy(call);
            if (entry is null || (found is not null && !ReferenceEquals(found, entry)))
                return null;
            found = entry;
        }
        return found;
    }

    public static TransitionFold.LentTransition? LentEntryOf(ForallBlock block, TransitionFold.Decoration decoration)
    {
        TransitionFold.LentTransition? found = null;
        foreach (var row in block.Assertions)
        {
            if (row.Inputs is not [CallExpr { Target: IdentifierExpr } call])
                continue;
            var entry = decoration.EntryCalledBy(call);
            if (entry is null || (found is not null && !ReferenceEquals(found, entry)))
                return null;
            found = entry;
        }
        return found;
    }

    public static TypeRef? BindingType(ForallBinding binding, IReadOnlyList<ParamDecl>? parameters, TypeRef host) =>
        ForallBindingTypes.BeforeTyping(binding, name =>
            parameters?.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type
            ?? (string.Equals(name, StateBinding, StringComparison.Ordinal) ? host : null));

    public static TypeRef? BindingType(ForallBinding binding, TransitionEntry? entry, TypeRef host) =>
        BindingType(binding, entry?.Params, host);

    public static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) Scope(
        ForallBlock block, TransitionsBlock transitions, TypeRef host, TransitionFold.Decoration? decoration = null)
    {
        IReadOnlyList<ParamDecl>? parameters = decoration is { Refused: false }
            ? LentEntryOf(block, decoration)?.Parameters
            : EntryOf(block, transitions)?.Params;
        return Scope(block, parameters, host);
    }

    internal static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) Scope(
        ForallBlock block, Hir.BoundTransitions transitions, TypeRef host)
    {
        IReadOnlyList<ParamDecl>? parameters = null;
        if (transitions.Decorating)
        {
            Hir.BoundLentTransition? found = null;
            foreach (var row in block.Assertions)
            {
                if (row.Inputs is not [CallExpr { Target: IdentifierExpr } call])
                    continue;
                var lent = transitions.LentCalledBy(call);
                if (lent is null || (found is not null && !ReferenceEquals(found, lent)))
                {
                    found = null;
                    break;
                }
                found = lent;
            }
            if (found is not null)
                parameters = [.. found.BoundParameters.Select(p => (ParamDecl)p.Syntax)];
        }
        else
        {
            parameters = EntryOf(block, transitions.Written)?.Params;
        }
        return Scope(block, parameters, host);
    }

    private static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) Scope(
        ForallBlock block, IReadOnlyList<ParamDecl>? parameters, TypeRef host)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            var type = BindingType(binding, parameters, host);
            scope[binding.Name] = type?.Name ?? "";
            if (type is not null) types[binding.Name] = type;
            else types.Remove(binding.Name);
        }
        return (scope, types);
    }

    public static IEnumerable<(AstNode Declaration, string Host, TransitionsBlock Transitions, TypeRef HostType)> Blocks(
        ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (host, transitions) = declaration switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                UnionDecl u => (u.Name, u.Transitions),
                _ => (null, null),
            };
            if (host is not null && transitions is not null)
                yield return (declaration, host, transitions, TypeRef.Simple(host, declaration.Location));
        }
    }
}
