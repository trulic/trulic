using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a record update from the <see cref="CoreRecordUpdate"/> it lowers to: the fields it replaces, the
/// nested records and the list items and map entries it rebuilds, the alias layers it unwraps and lands again, and the
/// checks each rebuilt record re-runs.</summary>
internal sealed partial class ExpressionEmitSession
{
    /// <summary>How one update writes the values it sets and the indexes it reads, and the values its rebuilt parts
    /// hold.</summary>
    internal sealed class UpdateScope
    {
        private readonly Func<CoreExpr, BoundType?, string> _write;
        private readonly Dictionary<CoreNode, string> _bound = new(ReferenceComparer.Instance);
        private readonly Dictionary<CoreLocal, CoreExpr> _temporaries = [];

        private UpdateScope(Func<CoreExpr, BoundType?, string> write) => _write = write;

        /// <summary>A scope that writes each value with <paramref name="write"/>: a value an update sets has an origin
        /// of its own, while a value the update rebuilds shares the origin of the field or the item it rebuilds.</summary>
        public static UpdateScope ForCore(Func<CoreExpr, BoundType?, string> write) => new(write);

        /// <summary>Whether an update sets <paramref name="value"/> as it is: it has an origin of its own, or no form an
        /// update rebuilds.</summary>
        private static bool SetsAsIs(CoreExpr value, CoreNode container) =>
            value.Origin != container.Origin || !Rebuilds(value);

        /// <summary>Whether <paramref name="value"/> has the form of a value an update rebuilds: a record, a list item or a
        /// map entry it updates in place, under the alias layers it re-enters.</summary>
        private static bool Rebuilds(CoreExpr value) => value switch
        {
            CoreRecordUpdate or CoreListUpdate or CoreMapUpdate => true,
            CoreBlock { Result: { } result } block => block.Statements.All(statement => statement is CoreLet) && Rebuilds(result),
            CoreLanding landing => Rebuilds(landing.Operand),
            CoreConversion { Conversion: BoundConversionKind.ToAlias } conversion => Rebuilds(conversion.Operand),
            _ => false,
        };

        /// <summary>The C# value an update sets at <paramref name="value"/>, or null when the update rebuilds it.</summary>
        public string? Leaf(CoreExpr value, CoreNode container, BoundType? slot) =>
            SetsAsIs(value, container) ? _write(value, slot) : null;

        /// <summary>Whether the update sets <paramref name="value"/> as it is, rather than rebuilding it.</summary>
        public static bool IsLeaf(CoreExpr value, CoreNode container) => SetsAsIs(value, container);

        /// <summary>The C# index or key <paramref name="core"/>, at <paramref name="key"/> when given.</summary>
        public string Index(CoreExpr core, BoundType? key) => _write(Held(core), key);

        public void Bind(CoreNode node, string text) => _bound[node] = text;

        public bool TryBound(CoreNode node, out string text) => _bound.TryGetValue(node, out text!);

        public void Hold(CoreLocal local, CoreExpr value) => _temporaries[local] = value;

        /// <summary><paramref name="core"/>, or the value the temporary it reads holds.</summary>
        public CoreExpr Held(CoreExpr core) =>
            core is CoreLocalRef { Local: var local } && _temporaries.TryGetValue(local, out var value) ? Held(value) : core;

        private sealed class ReferenceComparer : IEqualityComparer<CoreNode>
        {
            public static readonly ReferenceComparer Instance = new();

            public bool Equals(CoreNode? x, CoreNode? y) => ReferenceEquals(x, y);

            public int GetHashCode(CoreNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    /// <summary>The fields <paramref name="update"/> sets on <paramref name="root"/>, each as <c>Field = value</c>; a
    /// field <paramref name="skip"/> names is left out.</summary>
    internal IReadOnlyList<string> EmitUpdatedFields(
        CoreRecordUpdate update, string root, UpdateScope scope, BoundType? type, string? skip = null)
    {
        scope.Bind(update.Receiver, root);
        return [.. update.Updates
            .Where(field => skip is null || !string.Equals(field.Field, skip, StringComparison.Ordinal))
            .Select(field => $"{field.Field} = {EmitUpdatedField(field, scope, type)}")];
    }

    /// <summary>The fields <paramref name="update"/> sets on <paramref name="root"/>, each as named call argument
    /// <c>Field: value</c>; used for <c>__WithChecked</c>, <c>__TransitionCopy</c>, and <c>__VerifyWith</c>.</summary>
    internal IReadOnlyList<string> EmitUpdatedFieldArguments(
        CoreRecordUpdate update, string root, UpdateScope scope, BoundType? type, string? skip = null)
    {
        scope.Bind(update.Receiver, root);
        return [.. update.Updates
            .Where(field => skip is null || !string.Equals(field.Field, skip, StringComparison.Ordinal))
            .Select(field => $"{CSharpSpelling.EscapeCSharpIdentifier(field.Field!)}: {EmitUpdatedField(field, scope, type)}")];
    }

    /// <summary>Whether <paramref name="type"/> resolves to a checked or governed record (emitted as a sealed class
    /// rather than a C# record).</summary>
    private (bool IsClosedClass, bool IsGoverned, Syntax.Views.RecordDeclarationSyntax? Decl) RecordGovernanceOf(BoundType? type)
    {
        if (type is null || _typeAnalysis is null)
            return (false, false, null);
        if (_typeAnalysis.ResolvedDeclarationOf(type)?.Declaration is Syntax.Views.RecordDeclarationSyntax decl)
        {
            var isGoverned = decl.Transitions is not null;
            var isClosed = decl.Checks.Count > 0 || isGoverned;
            return (isClosed, isGoverned, decl);
        }
        return (false, false, null);
    }

    /// <summary><c>(root with { … })</c> for unconstrained records, or validated <c>__WithChecked</c>/<c>__WithLanded</c>/
    /// <c>__VerifyWith</c> for checked and governed records (#1764, #1765).</summary>
    private string EmitRecordUpdate(CoreRecordUpdate update, string root, UpdateScope scope, BoundType? type, bool parenthesize)
    {
        var (isClosedClass, isGoverned, _) = RecordGovernanceOf(type ?? update.Type);
        if (!isClosedClass)
        {
            var fields = string.Join(", ", EmitUpdatedFields(update, root, scope, type));
            return Rechecked(parenthesize ? $"({root} with {{ {fields} }})" : $"{root} with {{ {fields} }}", update.Recheck, type);
        }

        var args = EmitUpdatedFieldArguments(update, root, scope, type);
        if (isGoverned)
        {
            var verifyArgs = args.Count == 0
                ? $"{EmittedTypeNames.VerificationContext}.RequireToken()"
                : $"{EmittedTypeNames.VerificationContext}.RequireToken(), {string.Join(", ", args)}";
            return $"({root}).__VerifyWith({verifyArgs})";
        }

        if (update.Recheck.Failure == CoreCheckFailure.RejectsToCaller
            && AcceptedRecordPatterns(type ?? update.Type) is { Count: > 0 } accepted)
        {
            var accepts = $"static (object __k) => __k is {string.Join(" or ", accepted)}";
            var landArgs = args.Count == 0 ? accepts : $"{accepts}, {string.Join(", ", args)}";
            return $"({root}).__WithLanded({landArgs})";
        }
        return $"({root}).__WithChecked({string.Join(", ", args)})";
    }

    /// <summary><paramref name="built"/>, re-running the checks of <paramref name="type"/> when
    /// <paramref name="recheck"/> says a failure throws or rejects through the caller.</summary>
    internal string Rechecked(string built, CoreRecheck recheck, BoundType? type) =>
        recheck.Failure switch
        {
            CoreCheckFailure.None => built,
            CoreCheckFailure.RejectsToCaller when AcceptedRecordPatterns(type) is { Count: > 0 } accepted =>
                $"{built}.__Landed(static (object __k) => __k is {string.Join(" or ", accepted)})",
            _ => $"{built}.__Rechecked()",
        };

    private string EmitUpdatedField(CoreFieldValue field, UpdateScope scope, BoundType? owner)
    {
        var slot = owner is null || field.Field is null ? null : _typeAnalysis?.MemberTypeOf(owner, field.Field);
        return scope.Leaf(field.Value, field, slot)
            ?? EmitRebuilt(field.Value, field.Field ?? throw Unpaired(field.Value), scope);
    }

    /// <summary>The value a field takes when an update rebuilds it rather than setting it: a nested record, the items
    /// of a list or the entries of a map, with the alias layers it unwraps and lands again.</summary>
    private string EmitRebuilt(CoreExpr core, string field, UpdateScope scope)
    {
        switch (core)
        {
            case CoreBlock { Result: { } result } block:
                foreach (var statement in block.Statements)
                {
                    if (statement is not CoreLet let)
                        throw Unpaired(core);
                    scope.Hold(let.Local, let.Value);
                }
                return EmitRebuilt(result, field, scope);
            case CoreLanding landing:
                // Casting to the alias runs its checks.
                return EmitRebuilt(landing.Operand, field, scope);
            case CoreConversion { Conversion: BoundConversionKind.ToAlias } conversion:
            {
                var inner = EmitRebuilt(conversion.Operand, field, scope);
                return conversion.Type is { } alias && _typeAnalysis?.ResolveBaseType(alias) is { } resolution
                    ? RewrapAlias(inner, resolution)
                    : inner;
            }
            case CoreRecordUpdate nested:
                return EmitRecordUpdate(nested, EmitUpdateRead(nested.Receiver, scope), scope, nested.Type, parenthesize: true);
            case CoreListUpdate or CoreMapUpdate:
                return EmitCollectionUpdate(core, field, scope);
            default:
                return EmitUpdateRead(core, scope);
        }
    }

    /// <summary>A value an update reads: the record it starts from, a field of it, or an item it rebuilds.</summary>
    private static string EmitUpdateRead(CoreExpr core, UpdateScope scope)
    {
        if (scope.TryBound(core, out var bound))
            return bound;
        var held = scope.Held(core);
        if (!ReferenceEquals(held, core))
            return EmitUpdateRead(held, scope);
        return core switch
        {
            CoreConversion { Conversion: BoundConversionKind.ToBase toBase } conversion =>
                UnwrapAlias(EmitUpdateRead(conversion.Operand, scope), toBase.Hops),
            CoreMember member => $"{EmitUpdateRead(member.Object, scope)}.{member.Member}",
            _ => throw Unpaired(core),
        };
    }

    /// <summary>The index or key <paramref name="core"/> an update writes, coerced to <paramref name="key"/> when
    /// given.</summary>
    private static string EmitUpdateIndex(CoreExpr core, UpdateScope scope, BoundType? key) => scope.Index(core, key);

    /// <summary>The items of a list, or the entries of a map, an update replaces in written order. Each item it
    /// rebuilds reads the collection the update starts from.</summary>
    private string EmitCollectionUpdate(CoreExpr top, string field, UpdateScope scope)
    {
        var links = new List<CoreExpr>();
        var node = top;
        while (node is CoreListUpdate or CoreMapUpdate)
        {
            links.Insert(0, node);
            node = node is CoreListUpdate list ? list.List : ((CoreMapUpdate)node).Map;
        }
        var start = node;
        var receiver = EmitUpdateRead(start, scope);
        var collection = links[0].Type;
        var updated = receiver;
        foreach (var link in links)
        {
            var (index, value) = link switch
            {
                CoreListUpdate list => (list.Index, list.Value),
                CoreMapUpdate map => (map.Key, map.Value),
                _ => throw Unpaired(link),
            };
            var leaf = UpdateScope.IsLeaf(value, link);
            switch (link, collection)
            {
                case (CoreMapUpdate, { TypeArguments: [var keyType, var entryType] }):
                {
                    var key = EmitUpdateIndex(index, scope, keyType);
                    if (!leaf)
                        scope.Bind(ItemRead(value, start, index), $"{receiver}.Get({key}).Value");
                    updated += $".Set({key}, {(leaf ? scope.Leaf(value, link, entryType) : EmitRebuilt(value, field, scope))})";
                    break;
                }
                case (CoreListUpdate, { TypeArguments: [var element] }):
                {
                    var position = EmitUpdateIndex(index, scope, key: null);
                    if (leaf)
                    {
                        updated += $".SetItem({position}, {scope.Leaf(value, link, element)})";
                        break;
                    }
                    if (links.Count == 1)
                    {
                        var parameter = $"__{field.ToLowerInvariant()}";
                        scope.Bind(ItemRead(value, start, index), parameter);
                        updated += $".UpdateItem({position}, ({Common.ResolveType(element)} {parameter}) => {EmitRebuilt(value, field, scope)})";
                        break;
                    }
                    scope.Bind(ItemRead(value, start, index), $"{receiver}[{position}]");
                    updated += $".SetItem({position}, {EmitRebuilt(value, field, scope)})";
                    break;
                }
                default:
                {
                    // A collection of no known type: each item rebuilds through a lambda the host types.
                    var position = EmitUpdateIndex(index, scope, key: null);
                    if (leaf)
                    {
                        updated += $".SetItem({position}, {scope.Leaf(value, link, null)})";
                        break;
                    }
                    var parameter = $"__{field.ToLowerInvariant()}";
                    scope.Bind(ItemRead(value, start, index), parameter);
                    updated += $".UpdateItem({position}, {parameter} => {EmitRebuilt(value, field, scope)})";
                    break;
                }
            }
        }
        return updated;
    }

    /// <summary>The read of the item at <paramref name="index"/> of <paramref name="start"/> that the rebuilt
    /// <paramref name="value"/> starts from.</summary>
    private static CoreIndex ItemRead(CoreExpr value, CoreExpr start, CoreExpr index) =>
        CoreWalk.DescendantsAndSelf(value).OfType<CoreIndex>().FirstOrDefault(read =>
            SameValue(read.Collection, start) && SameValue(read.Index, index))
        ?? throw Unpaired(value);

    private static bool SameValue(CoreExpr a, CoreExpr b) =>
        ReferenceEquals(a, b) || a is CoreLocalRef { Local: var left } && b is CoreLocalRef { Local: var right } && left == right;

    /// <summary><c>receiver with { … }</c>, written from its core IR alone. The values it rebuilds out of written order
    /// run first, in a lambda that holds each in a temporary (<see cref="CoreEvaluationOrder.RunsFirst"/>).</summary>
    private string UpdateValue(CoreRecordUpdate update) => InWrittenOrder(update, Value, () => UpdateText(update));

    /// <summary><paramref name="build"/>, with the values <paramref name="update"/> rebuilds out of written order first
    /// held in temporaries that <paramref name="write"/> fills, in a lambda the update returns from.</summary>
    internal string InWrittenOrder(CoreRecordUpdate update, Func<CoreExpr, string> write, Func<string> build)
    {
        var first = CoreEvaluationOrder.RunsFirst(update, IsHoisted);
        if (first.Count == 0)
            return build();
        var registered = new List<CoreExpr>();
        var sb = new StringBuilder();
        sb.Append($"((global::System.Func<{CoreTypeName(update.Type)}>)(() =>\n");
        sb.AppendLine("        {");
        try
        {
            foreach (var value in first)
            {
                var temp = $"@__trulic_w{_writtenTemps++}";
                sb.AppendLine($"            {CoreTypeName(value.Type)} {temp} = {write(value)};");
                Hold(value, temp, registered);
            }
            sb.AppendLine($"            return {build()};");
        }
        finally
        {
            ReleaseCoreHoisted(registered);
        }
        sb.Append("        }))()");
        return sb.ToString();
    }

    private int _writtenTemps;

    private string UpdateText(CoreRecordUpdate update)
    {
        var scope = UpdateScope.ForCore((value, _) => Value(value));
        return EmitRecordUpdate(update, ReceiverValue(update.Receiver), scope, update.Type, parenthesize: true);
    }

    private static InvalidOperationException Unpaired(CoreNode core) =>
        new($"the {core.GetType().Name} at {core.Origin.Location} has no form a record update writes");
}
