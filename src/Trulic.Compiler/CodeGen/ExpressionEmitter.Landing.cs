using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    private ChannelSet? _callerChannels;

    private bool _callerIsUnion;

    private int _lambdaDepth;

    private string? _emittingModuleName;

    internal VariantDomainIndex? EmittingDomains => _emittingDomains;

    internal string? EmittingModuleName => _emittingModuleName;

    internal string QualifiedInEmittingModule(string typeSpelling) =>
        _emittingModuleName is not { } module
            ? typeSpelling
            : BoundTypeNamespace(module) switch
            {
                null => typeSpelling,
                "" => $"global::{typeSpelling}",
                var ns => $"global::{ns}.{typeSpelling}",
            };

    internal string FunctionsClassSpelling(string module)
    {
        var name = EmittedTypeNames.FunctionsClass(module);
        return BoundTypeNamespace(module) switch
        {
            null => name,
            "" => $"global::{name}",
            var ns => $"global::{ns}.{name}",
        };
    }

    internal void SetCallerChannels(ChannelSet? channels, bool isUnion)
    {
        _callerChannels = channels;
        _callerIsUnion = isUnion;
    }

    internal string LandAt(BoundType landing, string converted)
    {
        var alias = Common.SpellBoundType(landing, BoundTypeNamespace);
        var cast = $"({alias})({converted})";
        var accepted = AcceptedLandingPatterns(landing);
        if (accepted.Count == 0)
            return cast;
        var value = _typeAnalysis?.ResolveBaseType(landing) is { } resolved
            ? Common.SpellBoundType(resolved.Base, BoundTypeNamespace)
            : null;
        return value is null
            ? $"{EmittedTypeNames.Landing}.Land({converted}, static __v => ({alias})__v, "
                + $"static __k => __k is {string.Join(" or ", accepted)})"
            : $"{EmittedTypeNames.Landing}.Land<{value}, {alias}>({converted}, static ({value} __v) => ({alias})__v, "
                + $"static (object __k) => __k is {string.Join(" or ", accepted)})";
    }

    private string? OwnedValue(RejectionKind? kind) =>
        kind is null ? null : $"{OwnerTypeName(kind.Group, null)}.{CSharpSpelling.EscapeCSharpIdentifier(kind.Variant.Name)}";

    /// <summary>The kind of an alias's own rejection union that <paramref name="check"/> rejects with when it builds
    /// it with a message, <c>Owner.Kind("…")</c>; null for any other rejection.</summary>
    internal string? OwnedAliasRejectionWithMessage(Hir.BoundCheck check) =>
        check.RejectsCall
        && _emittingScope is { } scope
        && check.RejectionForm is { Owner: not null } form
        && RejectionHeads.JudgeUnclosed(form, scope)
            is { Verdict: HeadVerdict.Resolved, Kind: { Group.IsAliasRejection: true } kind }
            ? OwnedValue(kind)
            : null;

    private List<string> AcceptedLandingPatterns(BoundType landing)
    {
        if (_lambdaDepth > 0
            || _callerChannels is not { Kinds.Count: > 0 } channels
            || _typeAnalysis is not { } analysis
            || analysis.DeclarationOf(landing) is not { Kind: TypeDeclarationKind.Alias, Checked: { } checkedType } declaration)
            return [];

        return RejectionChannels.AcceptedAt(channels, checkedType, declaration.Module, analysis)
            .Select(KindPatternType)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private List<string> AcceptedRecordPatterns(BoundType? record)
    {
        if (record is null
            || _lambdaDepth > 0
            || _callerChannels is not { Kinds.Count: > 0 } channels
            || _typeAnalysis is not { } analysis
            || analysis.DeclarationOf(record) is not { } declaration
            || CheckedType.OfRecord(declaration.Declaration) is not { } checkedRecord)
            return [];

        return RejectionChannels.AcceptedAt(channels, checkedRecord, declaration.Module, analysis)
            .Select(KindPatternType)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    internal string GroupTypeName(VariantDomain group, EmitContext? context = null, bool qualified = false)
    {
        if (group.IsAliasRejection)
            return OwnerTypeName(group, context) + ".Rejection";
        return qualified
            ? OwnerTypeName(group, context)
            : Common.ResolveTypeName(group.Name, context);
    }

    private string OwnerTypeName(VariantDomain group, EmitContext? context)
    {
        if (group.DeclaringModule is { } module
            && !VariantDomains.IsBuiltInErrorName(group.Name)
            && BoundTypeNamespace(module) is { } ns)
            return ns.Length == 0
                ? $"global::{group.Name}"
                : $"global::{ns}.{group.Name}";
        return Common.ResolveTypeName(group.Name, context);
    }

    internal string OwnerTypeName(string name, EmitContext? context = null) =>
        _emittingDomains is { } index
        && (RejectionForms.DeclaredErrorDomainFor(name, index) ?? index.AliasRejectionsOf(name)) is { } group
            ? OwnerTypeName(group, context)
            : Common.ResolveTypeName(name, context);

    internal string WrittenOwnerTypeName(RejectionForm form) =>
        (_emittingScope is { } scope ? RejectionForms.WrittenOwner(form, scope) : null) is { } group
            ? GroupTypeName(group, qualified: true)
            : OwnerTypeName(form.OwnerType!);

    internal string KindPatternType(RejectionKind kind) =>
        kind.Group.IsAliasRejection
            ? $"{OwnerTypeName(kind.Group, null)}.Variants.{kind.Variant.Name}"
            : CommonEmitter.VariantBackingType($"{OwnerTypeName(kind.Group, null)}.{kind.Variant.Name}");

    internal string PropagatedError(string error, string? resultErrorType) =>
        _callerIsUnion && resultErrorType is not null
            ? $"{resultErrorType}.From({error})"
            : error;

    private bool NeedsChannelConversion => _callerIsUnion;

    private bool? CalleeChannelsIncluded(string calleeName)
    {
        if (_callerChannels is not { HasProblem: false, Kinds.Count: > 0 } caller
            || _visibleRejects is null
            || !_visibleRejects.TryGetValue(calleeName, out var callee)
            || callee.Channels is not { HasProblem: false, Kinds.Count: > 0 } calleeChannels)
            return null;
        return caller.Missing(calleeChannels).Count == 0;
    }
}
