using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class TransitionClaims
{
    public const string StateBinding = "state";

    public static string? RowEntryName(VerifyRowSyntax row) =>
        row.Inputs is [CallExpressionSyntax { Target: NameExpressionSyntax { Name: { } name } }] ? name : null;

    public static TransitionSyntax? EntryOf(ForallBlockSyntax block, TransitionsBlockSyntax transitions)
    {
        TransitionSyntax? found = null;
        foreach (var row in block.Assertions)
        {
            if (row.Inputs is not [CallExpressionSyntax { Target: NameExpressionSyntax } call])
                continue;
            var entry = transitions.EntryCalledBy(call);
            if (entry is null || (found is not null && !found.Equals(entry)))
                return null;
            found = entry;
        }
        return found;
    }

    public static TransitionFold.LentTransition? LentEntryOf(ForallBlockSyntax block, TransitionFold.Decoration decoration)
    {
        TransitionFold.LentTransition? found = null;
        foreach (var row in block.Assertions)
        {
            if (row.Inputs is not [CallExpressionSyntax { Target: NameExpressionSyntax } call])
                continue;
            var entry = decoration.EntryCalledBy(call);
            if (entry is null || (found is not null && !ReferenceEquals(found, entry)))
                return null;
            found = entry;
        }
        return found;
    }

    internal static WrittenType? BindingType(
        ForallBindingSyntax binding, IReadOnlyList<ParameterSyntax>? parameters, WrittenType host) =>
        binding.Type is { } written
            ? WrittenType.Of(written)
            : binding.Name is not { } name
                ? null
                : parameters?.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type is { } paramType
                    ? WrittenType.Of(paramType)
                    : string.Equals(name, StateBinding, StringComparison.Ordinal) ? host : null;

    internal static WrittenType? BindingType(
        ForallBindingSyntax binding, IReadOnlyList<TransitionFold.LentParameter>? parameters, WrittenType host) =>
        binding.Type is { } written
            ? WrittenType.Of(written)
            : binding.Name is not { } name
                ? null
                : parameters?.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type
                  ?? (string.Equals(name, StateBinding, StringComparison.Ordinal) ? host : null);

    internal static WrittenType? BindingType(
        ForallBindingSyntax binding, TransitionSyntax? entry, WrittenType host) =>
        BindingType(binding, entry?.Params, host);

    internal static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types) Scope(
        ForallBlockSyntax block, TransitionsBlockSyntax transitions, WrittenType host, TransitionFold.Decoration? decoration = null)
    {
        if (decoration is { Refused: false })
            return Scope(block, LentEntryOf(block, decoration)?.Parameters, host);
        return Scope(block, EntryOf(block, transitions)?.Params, host);
    }

    internal static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types) Scope(
        ForallBlockSyntax block, Hir.BoundTransitions transitions, WrittenType host)
    {
        if (transitions.Decorating)
        {
            Hir.BoundLentTransition? found = null;
            foreach (var row in block.Assertions)
            {
                if (row.Inputs is not [CallExpressionSyntax { Target: NameExpressionSyntax } call])
                    continue;
                var lent = transitions.LentCalledBy(call);
                if (lent is null || (found is not null && !ReferenceEquals(found, lent)))
                {
                    found = null;
                    break;
                }
                found = lent;
            }
            return Scope(block, found is null
                ? null
                : name => found.BoundParameters
                    .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type.WrittenType, host);
        }
        return Scope(block, transitions.WrittenSyntax is { } written ? EntryOf(block, written)?.Params : null, host);
    }

    private static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types) Scope(
        ForallBlockSyntax block, IReadOnlyList<ParameterSyntax>? parameters, WrittenType host) =>
        Scope(block, parameters is null
            ? null
            : name => parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type is { } t
                ? WrittenType.Of(t)
                : null, host);

    private static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types) Scope(
        ForallBlockSyntax block, IReadOnlyList<TransitionFold.LentParameter>? parameters, WrittenType host) =>
        Scope(block, parameters is null
            ? null
            : name => parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal))?.Type, host);

    private static (Dictionary<string, string> Scope, Dictionary<string, WrittenType> Types) Scope(
        ForallBlockSyntax block, Func<string, WrittenType?>? parameterType, WrittenType host)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        var types = new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            if (binding.Name is not { } name)
                continue;
            var type = binding.Type is { } written
                ? WrittenType.Of(written)
                : parameterType?.Invoke(name)
                  ?? (string.Equals(name, StateBinding, StringComparison.Ordinal) ? host : null);
            scope[name] = type?.Head ?? "";
            if (type is not null) types[name] = type;
            else types.Remove(name);
        }
        return (scope, types);
    }

    internal static IEnumerable<(DeclarationSyntax Declaration, string Host, TransitionsBlockSyntax Transitions, WrittenType HostType)> Blocks(
        ParsedModule module)
    {
        if (VariantDomains.TryModuleSyntax(module) is not { } syntax)
            yield break;
        foreach (var declaration in syntax.Declarations)
        {
            var (host, transitions) = declaration switch
            {
                RecordDeclarationSyntax r => (r.Name, r.Transitions),
                UnionDeclarationSyntax u => (u.Name, u.Transitions),
                _ => (null, null),
            };
            if (host is not null && transitions is not null)
                yield return (declaration, host, transitions, WrittenType.Simple(host, declaration.Location));
        }
    }
}
