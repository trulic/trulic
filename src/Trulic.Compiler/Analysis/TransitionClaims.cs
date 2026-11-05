using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The <c>verify … forall</c> claims of a <c>transitions</c> block (#744):
/// which transition a claim is about, and the type of each binding. The
/// analysis, the formatter's readers and the proof tier all ask here, so a
/// binding cannot be typed one way where it is checked and another where it
/// is proved.
/// </summary>
public static class TransitionClaims
{
    /// <summary>The binding name that stands for the state when it writes no
    /// type: the union value of a union's block, the host record of a shape's
    /// or an entity's.</summary>
    public const string StateBinding = "state";

    /// <summary>The transition a row calls, or null when the row is not a
    /// transition call.</summary>
    public static string? RowEntryName(VerifyAssertion row) =>
        row.Inputs is [CallExpr { Target: IdentifierExpr target }] ? target.Name : null;

    /// <summary>The transition a claim block is about: the one its rows call
    /// (the parser holds a block to one name). Where the name is overloaded,
    /// the overload the rows' arguments select, as for a verify row
    /// (<see cref="TransitionsBlock.EntryCalledBy(CallExpr)"/>).
    /// Null when the rows name no transition the block declares, or select
    /// no single one.</summary>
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

    /// <summary>
    /// A binding's type: the one it writes, else the type of the transition's
    /// parameter of that name, else the state's type for <c>state</c>. Null
    /// for an untyped name that is neither.
    /// </summary>
    public static TypeRef? BindingType(ForallBinding binding, TransitionEntry? entry, TypeRef host) =>
        ForallBindingTypes.BeforeTyping(binding, name =>
            entry?.Params.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type
            ?? (string.Equals(name, StateBinding, StringComparison.Ordinal) ? host : null));

    /// <summary>
    /// The names a claim block binds and their types, as
    /// <c>ExpressionRootEnumerator.ClaimScope</c> answers for a function's
    /// claim. Only the bindings are in scope: a row writes the transition's
    /// arguments, so there is no implicit parameter for it to read.
    /// </summary>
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

    /// <summary>The declarations that carry a transitions block, with the
    /// host's type: the union of a union's block, the record of a shape's or
    /// an entity's.</summary>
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
