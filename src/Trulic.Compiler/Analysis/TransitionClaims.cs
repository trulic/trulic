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

    public static TypeRef? BindingType(ForallBinding binding, TransitionEntry? entry, TypeRef host) =>
        ForallBindingTypes.BeforeTyping(binding, name =>
            entry?.Params.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type
            ?? (string.Equals(name, StateBinding, StringComparison.Ordinal) ? host : null));

    public static (Dictionary<string, string> Scope, Dictionary<string, TypeRef> Types) Scope(
        ForallBlock block, TransitionsBlock transitions, TypeRef host)
    {
        var entry = EntryOf(block, transitions);
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            var type = BindingType(binding, entry, host);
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
