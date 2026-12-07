using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// A landing is a call that can reject (#751). A value landing in an alias
/// slot runs the alias's checks; inside a function whose <c>rejects</c> clause
/// carries the rejection a failed check names, the failure leaves the function
/// as that rejection instead of throwing:
/// <code>
/// WireId w = Landing.Land&lt;long, WireId&gt;(i, static (long __v) => (WireId)__v,
///     static (object __k) => __k is WireId.Variants.OutOfRange);
/// </code>
/// <see cref="FunctionEmitter"/> catches the <c>LandingRejectionException</c>
/// that <c>Land</c> throws at the function's own body and returns its kind as
/// the error. A failed check the clause does not carry throws as before, and
/// so does a landing inside a lambda, which may run after the function
/// returns. A callee's throw is never converted: only a <c>Land</c> this body
/// wrote raises the exception the body catches.
/// </summary>
public static partial class ExpressionEmitter
{
    /// <summary>The channels of the function whose body is being emitted, or
    /// null outside one.</summary>
    [System.ThreadStatic]
    private static ChannelSet? _callerChannels;

    /// <summary>Whether that function's error type is a generated union, so
    /// a rejection from another channel set converts through <c>From</c>.</summary>
    [System.ThreadStatic]
    private static bool _callerIsUnion;

    /// <summary>Whether the body emitted since the last
    /// <see cref="TakeLandingEmitted"/> wrote a <c>Land</c>.</summary>
    [System.ThreadStatic]
    private static bool _landingEmitted;

    /// <summary>How many lambdas enclose the expression being emitted.</summary>
    [System.ThreadStatic]
    private static int _lambdaDepth;

    /// <summary>The module whose emission set the callee registry.</summary>
    [System.ThreadStatic]
    private static string? _emittingModuleName;

    /// <summary>The variant domains the emitting module can name, alias
    /// rejections included, or null outside a module emission.</summary>
    internal static VariantDomainIndex? EmittingDomains => _emittingDomains;

    /// <summary>The module being emitted, or null outside a module emission.</summary>
    internal static string? EmittingModuleName => _emittingModuleName;

    /// <summary>A type the emitting module declares, qualified from
    /// <c>global::</c> where its namespace is known, so the spelling names the
    /// type even inside a class whose inherited members share its name
    /// (<c>GetType</c>).</summary>
    internal static string QualifiedInEmittingModule(string typeSpelling) =>
        _emittingModuleName is not { } module
            ? typeSpelling
            : BoundTypeNamespace(module) switch
            {
                null => typeSpelling,
                "" => $"global::{typeSpelling}",
                var ns => $"global::{ns}.{typeSpelling}",
            };

    /// <summary>The functions class of <paramref name="module"/>, qualified
    /// from <c>global::</c> where its namespace is known.</summary>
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

    /// <summary>Sets (or clears) the channels of the function whose body is
    /// emitted next.</summary>
    internal static void SetCallerChannels(ChannelSet? channels, bool isUnion)
    {
        _callerChannels = channels;
        _callerIsUnion = isUnion;
        _landingEmitted = false;
    }

    /// <summary>Whether the body wrote a <c>Land</c>, resetting the flag.</summary>
    internal static bool TakeLandingEmitted()
    {
        var emitted = _landingEmitted;
        _landingEmitted = false;
        return emitted;
    }

    /// <summary>The subject of the handling-form <c>match</c> being emitted:
    /// an alias call there reads as <c>Create</c>'s Result (#751).</summary>
    [System.ThreadStatic]
    private static AstNode? _handlingSubject;

    /// <summary>A <c>match</c> subject; over the handling form an alias call
    /// returns its rejection as a value for the arms to test.</summary>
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

    /// <summary>
    /// An explicit alias call, <c>WireId(i)</c>: a landing like any other,
    /// except as a handling-form subject, where it is <c>Create</c>, which
    /// returns the rejection instead of raising it.
    /// </summary>
    private static string EmitAliasCall(CallExpr call, BoundType aliasType, string argument)
    {
        if (ReferenceEquals(call, _handlingSubject))
        {
            _handlingSubject = null;
            return $"{CommonEmitter.SpellBoundType(aliasType, BoundTypeNamespace)}.Create({argument})";
        }
        // A call is a primary expression the source can read a member of
        // (`WireId(i).Value`), and a C# cast binds looser than member access,
        // so the landing is parenthesized whole.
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

    /// <summary>
    /// <paramref name="converted"/> landed at the alias <paramref name="landing"/>:
    /// the conversion, which runs the alias's checks, wrapped in <c>Land</c>
    /// when the enclosing function's clause carries a rejection those checks
    /// name.
    /// </summary>
    internal static string LandAt(BoundType landing, string converted)
    {
        var alias = CommonEmitter.SpellBoundType(landing, BoundTypeNamespace);
        var cast = $"({alias})({converted})";
        var accepted = AcceptedLandingPatterns(landing);
        if (accepted.Count == 0)
            return cast;
        _landingEmitted = true;
        // Every type is spelled, so the host infers none (the no-inference
        // gate): the value is the alias's underlying type, which the alias
        // converts from whatever its chain.
        var value = _typeAnalysis?.ResolveBaseType(landing) is { } resolved
            ? CommonEmitter.SpellBoundType(resolved.Base, BoundTypeNamespace)
            : null;
        return value is null
            ? $"{EmittedTypeNames.Landing}.Land({converted}, static __v => ({alias})__v, "
                + $"static __k => __k is {string.Join(" or ", accepted)})"
            : $"{EmittedTypeNames.Landing}.Land<{value}, {alias}>({converted}, static ({value} __v) => ({alias})__v, "
                + $"static (object __k) => __k is {string.Join(" or ", accepted)})";
    }

    /// <summary>
    /// The value of an alias's own rejection that a <c>reject</c> statement or
    /// a function's check names, read against the function's channels (#751):
    /// <c>reject OutOfRange;</c> in a function that <c>rejects
    /// WireId.OutOfRange</c> is <c>WireId.OutOfRange</c>
    /// (<see cref="RejectionHeads.OwnedRejectionAt"/>). Null for any other
    /// rejection, which emits as written, and for a braced head, which analysis
    /// refuses (TRULIC2172) and which is never emitted without its fields.
    /// </summary>
    private static string? AliasRejectionValue(AstNode error)
    {
        if (error is ConstructExpr || _callerChannels is not { } channels)
            return null;
        // Without the module's scope, the clause's own owners resolve an owner
        // written without a qualifier, and a qualified one names none.
        var scope = _emittingScope ?? new RejectionScope(
            new VariantDomainIndex(
                [.. channels.Groups.Where(g => !g.IsAliasRejection)], [.. channels.Groups.Where(g => g.IsAliasRejection)]),
            ImportBindings.Empty);
        return OwnedValue(RejectionHeads.OwnedRejectionAt(error, new RejectionHeadSite(Channels: channels), scope));
    }

    /// <summary>
    /// The value of an alias's or a record's rejection that a head names where
    /// no clause closes it (<see cref="RejectionHeads.OwnedRejectionAt"/>):
    /// <c>Worse</c> or <c>Code.Worse("x")</c> in the check of a function with no
    /// <c>rejects</c> clause is <c>Code.Worse</c>. Null for any other head, for
    /// a bare call to a function of that name, which emit as written, and for
    /// a braced head, as for <see cref="AliasRejectionValue"/>.
    /// </summary>
    private static string? UnclosedAliasRejectionValue(AstNode error) =>
        error is ConstructExpr || _emittingScope is not { } scope
            ? null
            : _typeAnalysis is { } analysis
                ? OwnedValue(analysis.ClauseFreeReject(error).OwnedRejection)
                : OwnedValue(RejectionHeads.OwnedRejectionAt(
                    error, new RejectionHeadSite(BareFunctions: new HashSet<string>(StringComparer.Ordinal)), scope));

    private static string? OwnedValue(RejectionKind? kind) =>
        kind is null ? null : $"{OwnerTypeName(kind.Group, null)}.{CommonEmitter.EscapeCSharpIdentifier(kind.Variant.Name)}";

    /// <summary>
    /// The value of another alias's or record's rejection that an alias's or
    /// a record's check names under its owner with a message,
    /// <c>Code.Worse("x")</c>: the owner's member <c>Code.Worse</c>, since the
    /// message is no argument. Null for any other head.
    /// </summary>
    internal static string? OwnedAliasRejectionWithMessage(AstNode head) =>
        head is CallExpr
        && _emittingScope is { } scope
        && RejectionForms.Resolve(head) is { Owner: not null } form
        && RejectionHeads.JudgeUnclosed(form, scope)
            is { Verdict: HeadVerdict.Resolved, Kind: { Group.IsAliasRejection: true } kind }
            ? OwnedValue(kind)
            : null;

    /// <summary>The C# types of the rejections a landing at
    /// <paramref name="landing"/> can raise that the enclosing function's
    /// clause carries; empty where the landing keeps its throw.</summary>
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

    /// <summary>The C# types of the rejections a record of
    /// <paramref name="record"/>'s type, built here, can raise that the
    /// enclosing function's clause carries (#751); empty where the
    /// construction keeps its throw: outside a function, in a lambda, or for
    /// a type that is no shape or entity with checks.</summary>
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

    /// <summary>The C# type of one owner's rejections: the error type, or
    /// <c>Alias.Rejection</c> for an alias's own (#751).</summary>
    /// <remarks>A declared error keeps the spelling a function signature has
    /// always had unless <paramref name="qualified"/> asks for the
    /// <c>global::</c> one.</remarks>
    internal static string GroupTypeName(VariantDomain group, EmitContext? context = null, bool qualified = false)
    {
        if (group.IsAliasRejection)
            return OwnerTypeName(group, context) + ".Rejection";
        return qualified
            ? OwnerTypeName(group, context)
            : CommonEmitter.ResolveType(TypeRef.Simple(group.Name), context);
    }

    /// <summary>
    /// The C# type that declares <paramref name="group"/>, qualified from
    /// <c>global::</c> where its namespace is known: a union variant record
    /// named after the owner would otherwise hide the owner's own type.
    /// </summary>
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

    /// <summary>The qualified C# type of the error or alias named
    /// <paramref name="name"/> in the emitting module's scope.</summary>
    internal static string OwnerTypeName(string name, EmitContext? context = null) =>
        _emittingDomains is { } index
        && (RejectionForms.DeclaredErrorDomainFor(name, index) ?? index.AliasRejectionsOf(name)) is { } group
            ? OwnerTypeName(group, context)
            : CommonEmitter.ResolveType(TypeRef.Simple(name), context);

    /// <summary>The C# type of the rejections of the owner
    /// <paramref name="form"/> writes, resolved in the emitting module's scope
    /// as analysis resolves it: the error type, or <c>Owner.Rejection</c>
    /// where the owner is another alias's or record's own rejections.</summary>
    internal static string WrittenOwnerTypeName(RejectionForm form) =>
        (_emittingScope is { } scope ? RejectionForms.WrittenOwner(form, scope) : null) is { } group
            ? GroupTypeName(group, qualified: true)
            : OwnerTypeName(form.OwnerType!);

    /// <summary>The C# record type of one rejection, for a type test.</summary>
    internal static string KindPatternType(RejectionKind kind) =>
        kind.Group.IsAliasRejection
            ? $"{OwnerTypeName(kind.Group, null)}.Variants.{kind.Variant.Name}"
            : CommonEmitter.VariantBackingType($"{OwnerTypeName(kind.Group, null)}.{kind.Variant.Name}");

    /// <summary>
    /// The error value a propagated rejection hands on, in the caller's error
    /// type: a union caller converts it through <c>From</c>, which also
    /// unwraps a callee's union. A caller of one owner shares its callee's
    /// type, because set inclusion leaves the callee no other owner.
    /// </summary>
    internal static string PropagatedError(string error, string? resultErrorType) =>
        _callerIsUnion && resultErrorType is not null
            ? $"{resultErrorType}.From({error})"
            : error;

    /// <summary>Whether a propagated call's Result is of another type than
    /// the caller's, so the statement rule cannot hand it on as it is.</summary>
    private static bool NeedsChannelConversion => _callerIsUnion;

    /// <summary>
    /// Whether the callee's rejections all travel the caller's channels (set
    /// inclusion, #751), or null when either side has no resolved channel
    /// set and the name comparison decides.
    /// </summary>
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
