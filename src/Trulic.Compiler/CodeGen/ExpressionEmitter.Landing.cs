using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static partial class ExpressionEmitter
{
    [System.ThreadStatic]
    private static ChannelSet? _callerChannels;

    [System.ThreadStatic]
    private static bool _callerIsUnion;

    [System.ThreadStatic]
    private static bool _landingEmitted;

    [System.ThreadStatic]
    private static int _lambdaDepth;

    [System.ThreadStatic]
    private static string? _emittingModuleName;

    internal static VariantDomainIndex? EmittingDomains => _emittingDomains;

    internal static string? EmittingModuleName => _emittingModuleName;

    internal static string QualifiedInEmittingModule(string typeSpelling) =>
        _emittingModuleName is not { } module
            ? typeSpelling
            : BoundTypeNamespace(module) switch
            {
                null => typeSpelling,
                "" => $"global::{typeSpelling}",
                var ns => $"global::{ns}.{typeSpelling}",
            };

    internal static string FunctionsClassSpelling(string module)
    {
        var name = EmittedTypeNames.FunctionsClass(module);
        return BoundTypeNamespace(module) switch
        {
            null => name,
            "" => $"global::{name}",
            var ns => $"global::{ns}.{name}",
        };
    }

    internal static void SetCallerChannels(ChannelSet? channels, bool isUnion)
    {
        _callerChannels = channels;
        _callerIsUnion = isUnion;
        _landingEmitted = false;
    }

    internal static bool TakeLandingEmitted()
    {
        var emitted = _landingEmitted;
        _landingEmitted = false;
        return emitted;
    }

    [System.ThreadStatic]
    private static AstNode? _handlingSubject;

    private static string EmitMatchSubject(MatchExpr match)
    {
        if (match.Handling is null)
        {
            var subject = Emit(match.Subject);
            if (match.EmissionSubjectAliasHops > 0)
                return UnwrapAlias(subject, match.EmissionSubjectAliasHops);
            return PatternSubjectTypeOf(match.Subject) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" } }
                ? $"((long)({subject}))" : subject;
        }
        var outer = _handlingSubject;
        _handlingSubject = match.Subject;
        try
        {
            return Emit(match.Subject);
        }
        finally
        {
            _handlingSubject = outer;
        }
    }

    private static string EmitAliasCall(CallExpr call, BoundType aliasType, string argument)
    {
        if (ReferenceEquals(call, _handlingSubject))
        {
            _handlingSubject = null;
            return $"{CommonEmitter.SpellBoundType(aliasType, BoundTypeNamespace)}.Create({argument})";
        }
        return $"({LandAt(aliasType, argument)})";
    }

    private static string EmitLambdaExpr(LambdaExpr lambda)
    {
        _lambdaDepth++;
        try
        {
            return $"({LambdaParameter(lambda)}) => {Emit(lambda.Body)}";
        }
        finally
        {
            _lambdaDepth--;
        }
    }

    internal static string LandAt(BoundType landing, string converted)
    {
        var alias = CommonEmitter.SpellBoundType(landing, BoundTypeNamespace);
        var cast = $"({alias})({converted})";
        var accepted = AcceptedLandingPatterns(landing);
        if (accepted.Count == 0)
            return cast;
        _landingEmitted = true;
        var value = _typeAnalysis?.ResolveBaseType(landing) is { } resolved
            ? CommonEmitter.SpellBoundType(resolved.Base, BoundTypeNamespace)
            : null;
        return value is null
            ? $"{EmittedTypeNames.Landing}.Land({converted}, static __v => ({alias})__v, "
                + $"static __k => __k is {string.Join(" or ", accepted)})"
            : $"{EmittedTypeNames.Landing}.Land<{value}, {alias}>({converted}, static ({value} __v) => ({alias})__v, "
                + $"static (object __k) => __k is {string.Join(" or ", accepted)})";
    }

    private static string? AliasRejectionValue(AstNode error)
    {
        if (error is ConstructExpr || _callerChannels is not { } channels)
            return null;
        var scope = _emittingScope ?? new RejectionScope(
            new VariantDomainIndex(
                [.. channels.Groups.Where(g => !g.IsAliasRejection)], [.. channels.Groups.Where(g => g.IsAliasRejection)]),
            ImportBindings.Empty);
        return OwnedValue(RejectionHeads.OwnedRejectionAt(error, new RejectionHeadSite(Channels: channels), scope));
    }

    private static string? UnclosedAliasRejectionValue(AstNode error) =>
        error is ConstructExpr || _emittingScope is not { } scope
            ? null
            : _typeAnalysis is { } analysis
                ? OwnedValue(analysis.ClauseFreeReject(error).OwnedRejection)
                : OwnedValue(RejectionHeads.OwnedRejectionAt(
                    error, new RejectionHeadSite(BareFunctions: new HashSet<string>(StringComparer.Ordinal)), scope));

    private static string? OwnedValue(RejectionKind? kind) =>
        kind is null ? null : $"{OwnerTypeName(kind.Group, null)}.{CommonEmitter.EscapeCSharpIdentifier(kind.Variant.Name)}";

    internal static string? OwnedAliasRejectionWithMessage(AstNode head) =>
        head is CallExpr
        && _emittingScope is { } scope
        && RejectionForms.Resolve(head) is { Owner: not null } form
        && RejectionHeads.JudgeUnclosed(form, scope)
            is { Verdict: HeadVerdict.Resolved, Kind: { Group.IsAliasRejection: true } kind }
            ? OwnedValue(kind)
            : null;

    private static List<string> AcceptedLandingPatterns(BoundType landing)
    {
        if (_lambdaDepth > 0
            || _callerChannels is not { Kinds.Count: > 0 } channels
            || _typeAnalysis is not { } analysis
            || analysis.DeclarationOf(landing) is not { Declaration: TypeAliasDecl alias } declaration)
            return [];

        return RejectionChannels.AcceptedAt(channels, alias, declaration.Module, analysis)
            .Select(KindPatternType)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static List<string> AcceptedRecordPatterns(BoundType? record)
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

    internal static string GroupTypeName(VariantDomain group, EmitContext? context = null, bool qualified = false)
    {
        if (group.IsAliasRejection)
            return OwnerTypeName(group, context) + ".Rejection";
        return qualified
            ? OwnerTypeName(group, context)
            : CommonEmitter.ResolveType(TypeRef.Simple(group.Name), context);
    }

    private static string OwnerTypeName(VariantDomain group, EmitContext? context)
    {
        if (group.DeclaringModule is { } module
            && !VariantDomains.IsBuiltInErrorName(group.Name)
            && BoundTypeNamespace(module) is { } ns)
            return ns.Length == 0
                ? $"global::{group.Name}"
                : $"global::{ns}.{group.Name}";
        return CommonEmitter.ResolveType(TypeRef.Simple(group.Name), context);
    }

    internal static string OwnerTypeName(string name, EmitContext? context = null) =>
        _emittingDomains is { } index
        && (RejectionForms.DeclaredErrorDomainFor(name, index) ?? index.AliasRejectionsOf(name)) is { } group
            ? OwnerTypeName(group, context)
            : CommonEmitter.ResolveType(TypeRef.Simple(name), context);

    internal static string WrittenOwnerTypeName(RejectionForm form) =>
        (_emittingScope is { } scope ? RejectionForms.WrittenOwner(form, scope) : null) is { } group
            ? GroupTypeName(group, qualified: true)
            : OwnerTypeName(form.OwnerType!);

    internal static string KindPatternType(RejectionKind kind) =>
        kind.Group.IsAliasRejection
            ? $"{OwnerTypeName(kind.Group, null)}.Variants.{kind.Variant.Name}"
            : CommonEmitter.VariantBackingType($"{OwnerTypeName(kind.Group, null)}.{kind.Variant.Name}");

    internal static string PropagatedError(string error, string? resultErrorType) =>
        _callerIsUnion && resultErrorType is not null
            ? $"{resultErrorType}.From({error})"
            : error;

    private static bool NeedsChannelConversion => _callerIsUnion;

    private static bool? CalleeChannelsIncluded(string calleeName)
    {
        if (_callerChannels is not { HasProblem: false, Kinds.Count: > 0 } caller
            || _visibleRejects is null
            || !_visibleRejects.TryGetValue(calleeName, out var callee)
            || callee.Channels is not { HasProblem: false, Kinds.Count: > 0 } calleeChannels)
            return null;
        return caller.Missing(calleeChannels).Count == 0;
    }
}
