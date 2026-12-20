using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr;

/// <summary>A lowered value. <see cref="Type"/> is the type of the value at this node, after any conversion the node
/// makes; it is null where the typed IR has no type.</summary>
internal abstract record CoreExpr(CoreOrigin Origin, BoundType? Type) : CoreNode(Origin);

internal sealed record CoreLiteral(CoreOrigin Origin, BoundType? Type, LiteralKind Kind, string Value) : CoreExpr(Origin, Type);

/// <summary>A read of a local of the enclosing body.</summary>
internal sealed record CoreLocalRef(CoreOrigin Origin, BoundType? Type, CoreLocal Local) : CoreExpr(Origin, Type);

/// <summary>The value of the declaration a check or a record-level rule reads its fields from.</summary>
internal sealed record CoreSelf(CoreOrigin Origin, BoundType? Type) : CoreExpr(Origin, Type);

/// <summary>The subject value of a row. A function application lowers to a <see cref="CoreCall"/>.</summary>
internal sealed record CoreIt(CoreOrigin Origin, BoundType? Type) : CoreExpr(Origin, Type);

/// <summary>A capability the enclosing function or transition block takes.</summary>
internal sealed record CoreCapabilityRef(CoreOrigin Origin, BoundType? Type, string Name) : CoreExpr(Origin, Type);

/// <summary>What a <see cref="CoreSymbolRef"/> names.</summary>
internal enum CoreSymbolKind
{
    Function,
    TypeName,
    Variant,
    EnumMember,
    Example,
    Member,
    Transition,
    Intrinsic,
    Constant,
}

/// <summary>A name of a declaration-level thing used as a value: a function, a nullary case, an enum member, an
/// example, a module constant, or a built-in.</summary>
internal sealed record CoreSymbolRef(CoreOrigin Origin, BoundType? Type, CoreSymbolKind Kind, string Name, BoundSymbol Symbol)
    : CoreExpr(Origin, Type);

/// <summary>A read of <see cref="Member"/> on <see cref="Object"/>: a field, a <c>self.Field</c>, or the <c>Value</c>
/// of an alias.</summary>
internal sealed record CoreMember(CoreOrigin Origin, BoundType? Type, CoreExpr Object, string Member) : CoreExpr(Origin, Type);

internal sealed record CoreIndex(CoreOrigin Origin, BoundType? Type, CoreExpr Collection, CoreExpr Index) : CoreExpr(Origin, Type);

internal enum CoreBinaryOperator
{
    Add,
    Subtract,
    Multiply,
    Divide,
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    And,
    Or,
}

internal enum CoreUnaryOperator
{
    Negate,
    Not,
}

/// <summary>The exact arithmetic an operator runs in, from the base type of its operands.</summary>
internal enum CoreNumericMode
{
    /// <summary>Not arithmetic over numbers, such as a comparison of strings or a logical operator.</summary>
    None,
    Integer,
    Decimal,
    Rational,
}

internal sealed record CoreBinary(
    CoreOrigin Origin, BoundType? Type, CoreBinaryOperator Operator, CoreExpr Left, CoreExpr Right, CoreNumericMode Mode)
    : CoreExpr(Origin, Type);

internal sealed record CoreUnary(CoreOrigin Origin, BoundType? Type, CoreUnaryOperator Operator, CoreExpr Operand, CoreNumericMode Mode)
    : CoreExpr(Origin, Type);

internal enum CoreRoundingMode
{
    HalfUp,
    HalfDown,
    HalfEven,
    Floor,
    Ceiling,
    Truncate,
    Away,
}

/// <summary><c>operand rounded Mode</c>, to <see cref="DecimalPlaces"/> places or to the grid <see cref="Increment"/>.</summary>
internal sealed record CoreRounding(
    CoreOrigin Origin, BoundType? Type, CoreExpr Operand, CoreRoundingMode Mode, int DecimalPlaces, CoreExpr? Increment)
    : CoreExpr(Origin, Type);

/// <summary>The implicit conversion of <see cref="Operand"/> to the slot it fills. <see cref="CoreExpr.Type"/> is the
/// slot's type.</summary>
internal sealed record CoreConversion(CoreOrigin Origin, BoundType? Type, CoreExpr Operand, BoundConversionKind Conversion)
    : CoreExpr(Origin, Type);

/// <summary>What a failed check does where a value enters a checked type.</summary>
internal enum CoreCheckFailure
{
    /// <summary>The type has no check that can fail here.</summary>
    None,

    /// <summary>A failed check throws; nothing at this position takes its rejection.</summary>
    Throws,

    /// <summary>A failed check rejects through the enclosing function's channels.</summary>
    RejectsToCaller,

    /// <summary>A <c>match</c> over the value takes the rejection.</summary>
    Handled,
}

/// <summary>An alias a value enters, with the rejection kinds of its checks the enclosing function's channels take.</summary>
internal sealed record CoreLandingAlias(string Module, string Alias, ImmutableArray<string> AcceptedKinds);

/// <summary>A landing: <see cref="Operand"/> enters <see cref="Aliases"/>, whose checks run here. <see cref="Failure"/>
/// says whether a failed check throws or rejects through the caller. When <see cref="ContainerElements"/> is true,
/// the aliases are landed per element while converting a stored container.</summary>
internal sealed record CoreLanding(
    CoreOrigin Origin, BoundType? Type, CoreExpr Operand, ImmutableArray<CoreLandingAlias> Aliases,
    CoreCheckFailure Failure, bool ContainerElements = false)
    : CoreExpr(Origin, Type);

/// <summary>A value built by calling an alias as a constructor, such as <c>Email(text)</c>. Its checks run here.</summary>
internal sealed record CoreAliasCreate(
    CoreOrigin Origin, BoundType? Type, CoreLandingAlias Alias, CoreExpr Argument, CoreCheckFailure Failure)
    : CoreExpr(Origin, Type);

/// <summary>How a call reaches its target.</summary>
internal enum CoreCallForm
{
    /// <summary><c>F(x, y)</c>.</summary>
    Direct,

    /// <summary><c>x.F(y)</c>: the receiver is the first argument.</summary>
    Receiver,

    /// <summary><c>x.P</c>: a member read written without arguments; the receiver is the only argument.</summary>
    Property,
}

/// <summary>What a called function takes and answers: its kind, the capabilities a call passes on to it, the error
/// type of each channel it rejects through (a member channel such as <c>rejects E.Bad</c> names its owner
/// <c>E</c>), each kind those channels carry as <c>Owner.Case</c>, and whether it emits events.</summary>
internal sealed record CoreCallee(
    FunctionKind Kind, ImmutableArray<string> Capabilities, ImmutableArray<BoundType> Rejects, ImmutableArray<string> Kinds, bool Emits)
{
    public bool Equals(CoreCallee? other) =>
        other is not null && Kind == other.Kind && Capabilities.SequenceEqual(other.Capabilities)
        && Rejects.Length == other.Rejects.Length && Rejects.Zip(other.Rejects, ModuleAnalysis.SameType).All(same => same)
        && Kinds.SequenceEqual(other.Kinds) && Emits == other.Emits;

    public override int GetHashCode() => (Kind, Capabilities.Length, Rejects.Length, Kinds.Length, Emits).GetHashCode();
}

/// <summary>The rejection a built-in operation can answer with: the kinds of the built-in error union
/// <see cref="Error"/>. <see cref="Failure"/> is <see cref="CoreCheckFailure.None"/> when an argument rules every kind
/// out, <see cref="CoreCheckFailure.Handled"/> when a <c>match</c> over the call takes them, and
/// <see cref="CoreCheckFailure.RejectsToCaller"/> otherwise.</summary>
internal sealed record CoreIntrinsicRejection(string Error, CoreCheckFailure Failure);

/// <summary>A call of a declared function. <see cref="Arguments"/> holds every argument, a receiver first.</summary>
internal sealed record CoreCall(
    CoreOrigin Origin, BoundType? Type, BoundDeclarationSymbol? Target, string Name, ImmutableArray<CoreExpr> Arguments, CoreCallForm Form)
    : CoreExpr(Origin, Type)
{
    /// <summary>What the called function takes and answers, or null when the target declares no function.</summary>
    public CoreCallee? Callee { get; init; }

    public ImmutableArray<CallInput> Inputs { get; init; } = [];

    public int SlotAt(int position) => Inputs.IsEmpty ? position : Inputs[position].Slot;

    public ImmutableArray<string> CapabilityLabels { get; init; } = [];

    public IEnumerable<(string Name, CoreExpr Value)> Overrides()
    {
        for (var i = 0; i < CapabilityLabels.Length; i++)
            yield return (CapabilityLabels[i], Arguments[Arguments.Length - CapabilityLabels.Length + i]);
    }
}

/// <summary>A call whose target is no declared function: a value of function type, such as a lambda parameter.</summary>
internal sealed record CoreIndirectCall(CoreOrigin Origin, BoundType? Type, CoreExpr Callee, ImmutableArray<CoreExpr> Arguments)
    : CoreExpr(Origin, Type);

/// <summary>A call of a built-in operation, or a read of a member of a built-in type such as <c>s.Length</c> in
/// <see cref="CoreCallForm.Property"/> form. <see cref="Owner"/> is the type the operation belongs to when it is a
/// member, such as <c>List</c> for <c>xs.Count()</c>, past any alias of the receiver; <see cref="IsTemporal"/> holds for
/// an operation of the time model.</summary>
internal sealed record CoreIntrinsicCall(
    CoreOrigin Origin, BoundType? Type, string Name, BoundType? Owner, ImmutableArray<CoreExpr> Arguments, CoreCallForm Form)
    : CoreExpr(Origin, Type)
{
    /// <summary>What the operation can reject with, or null when it is total.</summary>
    public CoreIntrinsicRejection? Rejection { get; init; }

    public bool IsTemporal => CoreTemporal.IsTemporal(Owner) || (Owner is null && CoreTemporal.IsConstructorName(Name));
}

/// <summary>A call of a transition, such as a decorated transition delegating to the transition of its union.</summary>
internal sealed record CoreTransitionCall(
    CoreOrigin Origin, BoundType? Type, BoundType? Owner, string Name, ImmutableArray<CoreExpr> Arguments)
    : CoreExpr(Origin, Type);

/// <summary>A construction of a case of a union or an error, with its payload in declaration order or by name.</summary>
internal sealed record CoreCaseConstruct(
    CoreOrigin Origin, BoundType? Type, BoundType? Owner, string Case, ImmutableArray<CoreFieldValue> Payload)
    : CoreExpr(Origin, Type)
{
    /// <summary>The <c>is { … }</c> items of an expected event or rejection, which read the held case as
    /// <c>it</c>; empty for every other construction.</summary>
    public ImmutableArray<CoreExpectationItem> Items { get; init; } = [];
}

/// <summary>A field of a construction or an update: <see cref="Field"/> takes <see cref="Value"/>. <see cref="Field"/>
/// is null for a positional payload argument.</summary>
internal sealed record CoreFieldValue(CoreOrigin Origin, string? Field, BoundType? FieldType, CoreExpr Value) : CoreNode(Origin);

/// <summary>A construction of a shape or an entity. <see cref="Recheck"/> says what its checks do when they fail.</summary>
internal sealed record CoreRecord(
    CoreOrigin Origin, BoundType? Type, ImmutableArray<CoreFieldValue> Fields, bool Bare, CoreRecheck Recheck)
    : CoreExpr(Origin, Type);

/// <summary>The checks a record construction or update re-runs, and what a failure does.</summary>
internal sealed record CoreRecheck(CoreCheckFailure Failure, ImmutableArray<string> AcceptedKinds)
{
    public static CoreRecheck None { get; } = new(CoreCheckFailure.None, []);
}

/// <summary><c>receiver with { … }</c> as an explicit copy: <see cref="Updates"/> are the top-level fields it replaces,
/// in written order, a nested or indexed update lowered to an update of its own; <see cref="Copied"/> are the fields of
/// the record's declaration it keeps from <see cref="Receiver"/>, in declaration order. <see cref="Written"/> holds the
/// values and indexes it reads, in written order, when a nested or indexed path rebuilds them in another order.</summary>
internal sealed record CoreRecordUpdate(
    CoreOrigin Origin,
    BoundType? Type,
    CoreExpr Receiver,
    ImmutableArray<CoreFieldValue> Updates,
    ImmutableArray<string> Copied,
    CoreRecheck Recheck) : CoreExpr(Origin, Type)
{
    public ImmutableArray<CoreExpr> Written { get; init; } = [];
}

/// <summary>The list <see cref="List"/> with the element at <see cref="Index"/> replaced by <see cref="Value"/>.</summary>
internal sealed record CoreListUpdate(CoreOrigin Origin, BoundType? Type, CoreExpr List, CoreExpr Index, CoreExpr Value)
    : CoreExpr(Origin, Type);

/// <summary>The map <see cref="Map"/> with the entry for <see cref="Key"/> set to <see cref="Value"/>.</summary>
internal sealed record CoreMapUpdate(CoreOrigin Origin, BoundType? Type, CoreExpr Map, CoreExpr Key, CoreExpr Value)
    : CoreExpr(Origin, Type);

internal sealed record CoreMapEntry(CoreOrigin Origin, CoreExpr Key, CoreExpr Value) : CoreNode(Origin);

internal sealed record CoreMapLiteral(CoreOrigin Origin, BoundType? Type, ImmutableArray<CoreMapEntry> Entries) : CoreExpr(Origin, Type);

internal sealed record CoreListLiteral(CoreOrigin Origin, BoundType? Type, ImmutableArray<CoreExpr> Elements) : CoreExpr(Origin, Type);

internal sealed record CoreSome(CoreOrigin Origin, BoundType? Type, CoreExpr Value) : CoreExpr(Origin, Type);

internal sealed record CoreNone(CoreOrigin Origin, BoundType? Type) : CoreExpr(Origin, Type);

/// <summary><c>condition ? whenTrue : whenFalse</c>. <see cref="DecisionLocation"/> keys its branch site, apart from
/// the origin, so a guard or check that is a conditional keeps its own site.</summary>
internal sealed record CoreConditional(
    CoreOrigin Origin, BoundType? Type, CoreExpr Condition, CoreExpr Then, CoreExpr Else, SourceLocation DecisionLocation)
    : CoreExpr(Origin, Type);

/// <summary>A lambda. When <see cref="BlockBody"/> holds, <see cref="Body"/> is a <see cref="CoreBlock"/> of
/// statements, and a <see cref="CoreReturn"/> in it gives the lambda's value.</summary>
internal sealed record CoreLambda(
    CoreOrigin Origin, BoundType? Type, ImmutableArray<CoreLocal> Parameters, CoreExpr Body, bool BlockBody)
    : CoreExpr(Origin, Type)
{
    /// <summary>The type of the lambda's value: the type of an expression body, or the type a block body's returns
    /// convert to, else the last type argument of its <c>Func</c> type.</summary>
    public BoundType? ResultType =>
        (BlockBody ? Returned(Body).Select(value => value.Type).FirstOrDefault(type => type is not null) : Body.Type)
        ?? (Type is { TypeArguments.Count: > 1 } func ? func.TypeArguments[func.TypeArguments.Count - 1] : null);

    /// <summary>The type the lambda's value converts to, when the value it gives converts to the slot it fills.</summary>
    public BoundType? ConvertedResult
    {
        get
        {
            if (BlockBody)
                return Returned(Body).Any(value => value is CoreConversion or CoreLanding) ? ResultType : null;
            var value = Body is CoreBlock { Statements.Length: 0, Result: { } result } ? result : Body;
            return value is CoreConversion or CoreLanding ? value.Type : null;
        }
    }

    /// <summary>The value of each <c>return</c> in a block body, without those of a lambda nested in it.</summary>
    private static IEnumerable<CoreExpr> Returned(CoreNode node)
    {
        if (node is CoreReturn @return)
        {
            yield return @return.Value;
            yield break;
        }
        foreach (var child in CoreWalk.Children(node))
            if (child is not CoreLambda)
                foreach (var value in Returned(child))
                    yield return value;
    }
}

/// <summary>A block in a value position: its statements, then the value it ends with.</summary>
internal sealed record CoreBlock(CoreOrigin Origin, BoundType? Type, ImmutableArray<CoreStmt> Statements, CoreExpr? Result)
    : CoreExpr(Origin, Type);

/// <summary>The value of a case's payload field: <see cref="Index"/> is its position, <see cref="Field"/> its declared
/// name when known. The value is known to be <see cref="Case"/> by an enclosing test.</summary>
internal sealed record CorePayload(
    CoreOrigin Origin, BoundType? Type, CoreExpr Value, BoundType? Owner, string Case, int Index, string? Field)
    : CoreExpr(Origin, Type);

/// <summary>The value inside an option known to be <c>Some</c>.</summary>
internal sealed record CoreOptionValue(CoreOrigin Origin, BoundType? Type, CoreExpr Option) : CoreExpr(Origin, Type);

/// <summary>The success value of a result known to be ok.</summary>
internal sealed record CoreResultValue(CoreOrigin Origin, BoundType? Type, CoreExpr Result) : CoreExpr(Origin, Type);

/// <summary>The rejection of a result known to be an error.</summary>
internal sealed record CoreResultError(CoreOrigin Origin, BoundType? Type, CoreExpr Result) : CoreExpr(Origin, Type);

/// <summary>The contained error kind of a multi-owner rejection wrapper (<c>Error.Kind</c>).</summary>
internal sealed record CoreRejectionKind(CoreOrigin Origin, BoundType? Type, CoreExpr Rejection) : CoreExpr(Origin, Type);

/// <summary>A value known to be of <see cref="CoreExpr.Type"/> by an enclosing type-case test.</summary>
internal sealed record CoreNarrowed(CoreOrigin Origin, BoundType? Type, CoreExpr Value) : CoreExpr(Origin, Type);

/// <summary>A decision: <see cref="Scrutinees"/> are evaluated once, in order, and the first branch whose test and guard
/// hold gives the value. A <c>match</c> has one scrutinee and a <c>table</c> one per column.</summary>
internal sealed record CoreDecision(
    CoreOrigin Origin,
    BoundType? Type,
    CoreDecisionKind Kind,
    ImmutableArray<CoreScrutinee> Scrutinees,
    ImmutableArray<CoreBranch> Branches,
    CoreHandling? Handled) : CoreExpr(Origin, Type);

internal enum CoreDecisionKind
{
    Match,
    Table,
}

/// <summary>A value a decision tests, bound once to <see cref="Local"/>.</summary>
internal sealed record CoreScrutinee(CoreOrigin Origin, CoreLocal Local, CoreExpr Value) : CoreNode(Origin);

/// <summary>A branch of a decision: <see cref="SourceIndex"/> is the arm or row it lowers, <see cref="Bindings"/> bind
/// the values its pattern extracts before <see cref="Guard"/> and <see cref="Body"/> run.</summary>
internal sealed record CoreBranch(
    CoreOrigin Origin,
    int SourceIndex,
    CoreTest Test,
    ImmutableArray<CoreBinding> Bindings,
    CoreExpr? Guard,
    CoreExpr Body) : CoreNode(Origin)
{
    /// <summary>A branch that takes every value: no test and no guard.</summary>
    public bool IsDefault => Test is CoreTrue && Guard is null;

    /// <summary>An earlier branch already takes every value this branch takes, so it never runs.</summary>
    public bool Shadowed { get; init; }

    /// <summary>The <c>reject</c> a value-position branch leaves with, as in <c>(_, 0) => reject E.Empty</c>, or null
    /// when the branch gives a value.</summary>
    public CoreReject? Rejection() => Unwrap(Body) is CoreBlock { Statements: [CoreReject reject], Result: null } ? reject : null;

    private static CoreExpr Unwrap(CoreExpr core) => core switch
    {
        CoreConversion conversion => Unwrap(conversion.Operand),
        CoreLanding landing => Unwrap(landing.Operand),
        _ => core,
    };
}

internal sealed record CoreBinding(CoreOrigin Origin, CoreLocal Local, CoreExpr Value) : CoreNode(Origin);

/// <summary>The rejection handling of a <c>match</c> over a call that rejects: the scrutinee is the call's result, and
/// each branch tests whether it is ok or an error first. <see cref="Owners"/> holds the per-owner channels when an alias
/// constructor combines checks from more than one error owner.</summary>
internal sealed record CoreHandling(
    BoundType? Success,
    BoundType? Errors,
    ImmutableArray<string> Kinds,
    bool SubjectEmits,
    ImmutableArray<CoreHandling> Owners);

/// <summary>A node the lowering could not give an explicit form, with the reason.</summary>
internal sealed record CoreUnresolved(CoreOrigin Origin, BoundType? Type, string Reason, ImmutableArray<CoreExpr> Children)
    : CoreExpr(Origin, Type);

/// <summary>The time-model owners and constructors a <see cref="CoreIntrinsicCall"/> may belong to.</summary>
internal static class CoreTemporal
{
    private static readonly ImmutableHashSet<string> Types = ImmutableHashSet.Create(
        System.StringComparer.Ordinal, "Date", "Time", "Instant", "LocalDateTime", "Duration", "CalendarDuration", "Zone", "DayOfWeek");

    public static bool IsTemporal(BoundType? type) =>
        type?.Identity is BoundTypeIdentity.BuiltIn { Name: var name } && Types.Contains(name);

    public static bool IsConstructorName(string name) => Types.Contains(name);
}
