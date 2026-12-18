using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr;

/// <summary>The lowered core IR of one module, lowered from <see cref="Source"/>.</summary>
internal sealed record CoreModule(string Name, BoundModule Source, ImmutableArray<CoreDecl> Declarations)
{
    public System.Collections.Generic.IEnumerable<T> DeclarationsOf<T>() where T : CoreDecl => Declarations.OfType<T>();
}

internal abstract record CoreDecl(CoreOrigin Origin, string Name, Visibility Visibility) : CoreNode(Origin);

/// <summary>A field of a record, a case, a trait or a tag, with its default value.</summary>
internal sealed record CoreField(CoreOrigin Origin, string Name, BoundType? Type, CoreExpr? Default) : CoreNode(Origin);

/// <summary>A function. <see cref="Locals"/> are every local its checks and body declare, ordered by id, parameters
/// first; ids are unique within the function.</summary>
internal sealed record CoreFunction(
    CoreOrigin Origin,
    string Name,
    Visibility Visibility,
    FunctionKind Kind,
    ImmutableArray<CoreLocal> Parameters,
    ImmutableArray<string> Capabilities,
    BoundType? ReturnType,
    ImmutableArray<BoundType?> Rejects,
    ImmutableArray<CoreCheck> Checks,
    CoreBody? Body,
    ImmutableArray<CoreLocal> Locals,
    ImmutableArray<CoreVerifyBlock> Verify,
    ImmutableArray<CoreForallBlock> Forall) : CoreDecl(Origin, Name, Visibility)
{
    /// <summary>The checks run in one frame, which needs the landing catch when one of them does.</summary>
    public bool ChecksNeedLandingCatch => Checks.Any(check => check.NeedsLandingCatch);
}

/// <summary>A module constant: the value its initializer gives, once.</summary>
internal sealed record CoreConstant(
    CoreOrigin Origin, string Name, Visibility Visibility, BoundType? Type, CoreExpr Value, ImmutableArray<CoreLocal> Locals)
    : CoreDecl(Origin, Name, Visibility);

/// <summary>A type alias: its base, and the checks a value of the base passes to enter it, which read the value as
/// <see cref="Value"/>.</summary>
internal sealed record CoreTypeAlias(
    CoreOrigin Origin,
    string Name,
    Visibility Visibility,
    BoundType? Base,
    CoreLocal Value,
    ImmutableArray<CoreCheck> Checks,
    ImmutableArray<CoreLocal> Locals,
    ImmutableArray<CoreVerifyBlock> Verify) : CoreDecl(Origin, Name, Visibility);

/// <summary>A shape or an entity: fields, the checks a value passes (reading its fields through
/// <see cref="CoreSelf"/>), examples, and its lowered transitions.</summary>
internal abstract record CoreRecordDecl(
    CoreOrigin Origin,
    string Name,
    Visibility Visibility,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<CoreField> Fields,
    ImmutableArray<CoreCheck> Checks,
    ImmutableArray<CoreLocal> Locals,
    CoreStateMachine? Transitions,
    ImmutableArray<CoreExample> Examples) : CoreDecl(Origin, Name, Visibility);

internal sealed record CoreShape(
    CoreOrigin Origin,
    string Name,
    Visibility Visibility,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<CoreField> Fields,
    ImmutableArray<CoreCheck> Checks,
    ImmutableArray<CoreLocal> Locals,
    CoreStateMachine? Transitions,
    ImmutableArray<CoreExample> Examples)
    : CoreRecordDecl(Origin, Name, Visibility, TypeParameters, Fields, Checks, Locals, Transitions, Examples);

internal sealed record CoreEntity(
    CoreOrigin Origin,
    string Name,
    Visibility Visibility,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<CoreField> Fields,
    ImmutableArray<CoreCheck> Checks,
    ImmutableArray<CoreLocal> Locals,
    CoreStateMachine? Transitions,
    ImmutableArray<CoreExample> Examples,
    ImmutableArray<string> Identity)
    : CoreRecordDecl(Origin, Name, Visibility, TypeParameters, Fields, Checks, Locals, Transitions, Examples);

internal sealed record CoreVariant(CoreOrigin Origin, string Name, ImmutableArray<CoreField> Fields) : CoreNode(Origin);

internal sealed record CoreUnion(
    CoreOrigin Origin,
    string Name,
    Visibility Visibility,
    ImmutableArray<string> TypeParameters,
    ImmutableArray<CoreVariant> Variants,
    ImmutableArray<BoundType?> TypeCases,
    CoreStateMachine? Transitions) : CoreDecl(Origin, Name, Visibility);

/// <summary>An <c>error</c> declaration and its cases.</summary>
internal sealed record CoreError(CoreOrigin Origin, string Name, Visibility Visibility, ImmutableArray<CoreVariant> Variants)
    : CoreDecl(Origin, Name, Visibility);

/// <summary>A member of an enum. <paramref name="Alias"/> is its declared wire string, when it has one.</summary>
internal sealed record CoreEnumMember(CoreOrigin Origin, string Name, long Value, string? Alias) : CoreNode(Origin)
{
    /// <summary>The text of the member: its alias, else its name.</summary>
    public string WireString => Alias ?? Name;
}

internal sealed record CoreEnum(CoreOrigin Origin, string Name, Visibility Visibility, ImmutableArray<CoreEnumMember> Members)
    : CoreDecl(Origin, Name, Visibility);

internal sealed record CoreTrait(CoreOrigin Origin, string Name, Visibility Visibility, ImmutableArray<CoreField> Fields)
    : CoreDecl(Origin, Name, Visibility);

internal sealed record CoreTag(CoreOrigin Origin, string Name, bool Propagates, ImmutableArray<CoreField> Fields)
    : CoreDecl(Origin, Name, Visibility.Public);

/// <summary>A projection: the state <see cref="Init"/> builds, and the handler each event case runs.</summary>
internal sealed record CoreProjection(
    CoreOrigin Origin,
    string Name,
    BoundType? EventUnion,
    CoreBody Init,
    ImmutableArray<CoreProjectionHandler> Handlers,
    ImmutableArray<CoreLocal> Locals,
    ImmutableArray<CoreVerifyBlock> Verify) : CoreDecl(Origin, Name, Visibility.Public);

internal sealed record CoreProjectionHandler(CoreOrigin Origin, string Case, CoreLocal Event, CoreBody Body) : CoreNode(Origin);

/// <summary>A named <c>example</c> value.</summary>
internal sealed record CoreExample(CoreOrigin Origin, string Name, BoundType? Type, ImmutableArray<CoreFieldValue> Fields)
    : CoreNode(Origin);

/// <summary>A <c>verify</c> block.</summary>
internal sealed record CoreVerifyBlock(CoreOrigin Origin, string Name, ImmutableArray<CoreVerifyRow> Rows, ImmutableArray<string> Fulfills)
    : CoreNode(Origin);

/// <summary>A row: each input with the slot it binds into, and the expectation. <see cref="Locals"/> are the locals
/// its values declare, such as lambda parameters.</summary>
internal sealed record CoreVerifyRow(
    CoreOrigin Origin,
    ImmutableArray<CoreRowInput> Inputs,
    CoreExpectation Expectation,
    bool SubjectExplicit,
    bool StartsFromState,
    ImmutableArray<CoreLocal> Locals) : CoreNode(Origin)
{
    /// <summary>Every slot the row fills, in declaration order: each parameter, the receiver, and each capability,
    /// whether an input is written for it or not.</summary>
    public ImmutableArray<BoundRowSlot> Slots { get; init; } = [];
}

internal sealed record CoreRowInput(CoreOrigin Origin, BoundRowSlot? Slot, CoreExpr Value) : CoreNode(Origin);

/// <summary>What a row expects: a value under <see cref="Comparison"/>, the fields of an <c>is { … }</c> pattern, a
/// rejection, emitted events, or tags.</summary>
internal sealed record CoreExpectation(
    CoreOrigin Origin,
    CoreExpr? Value,
    string Comparison,
    ImmutableArray<CoreExpectationItem>? Items,
    CoreExpr? Rejects,
    ImmutableArray<CoreExpr>? Emits,
    ImmutableArray<string>? TaggedWith,
    bool NotTagged) : CoreNode(Origin)
{
    /// <summary>The Boolean condition of an <c>assert</c> law, which applies the subject itself; null for every
    /// other row.</summary>
    public CoreExpr? Law { get; init; }
}

/// <summary>One item of an <c>is { … }</c> expectation: the field at <see cref="Path"/> equals <see cref="Value"/>, or
/// <see cref="Predicate"/> holds.</summary>
internal sealed record CoreExpectationItem(
    CoreOrigin Origin, ImmutableArray<string> Path, CoreExpr? Value, CoreExpr? Predicate) : CoreNode(Origin)
{
    /// <summary>The read of <see cref="Path"/> on the row's subject, each part a field or a built-in member, when the
    /// item states a field.</summary>
    public CoreExpr? Read { get; init; }
}

/// <summary>A <c>forall</c> block: its binders, the <c>where</c> filter, and rows that hold for every binding.
/// <see cref="Locals"/> are the binders and every local its rows declare.</summary>
internal sealed record CoreForallBlock(
    CoreOrigin Origin,
    string Name,
    ImmutableArray<CoreLocal> Binders,
    CoreExpr? Where,
    ImmutableArray<CoreVerifyRow> Rows,
    ImmutableArray<string> Fulfills,
    ImmutableArray<CoreLocal> Locals) : CoreNode(Origin);
