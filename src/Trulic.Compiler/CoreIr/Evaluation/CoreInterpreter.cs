using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Runtime.Internal.Verification;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>
/// Runs pure Trulic over its lowered core IR (ADR-0049). Each value of the core IR evaluates to the value its emitted C#
/// would hold: a built-in value is the host value the runtime uses (<c>long</c>, <see cref="Rational"/>,
/// <see cref="TrulicList{T}"/> of <c>object</c>, ...), and a value of a declared type is an evaluated object that
/// renders, compares and names its type as the emitted type does. The calls, checks and branches it runs record
/// through <see cref="VerificationContext"/>, as emitted code does, so a row's evidence is the same.
/// <para>What the evaluator does not cover it refuses with <see cref="CoreEvaluationRefusal"/>; a caller then runs
/// the emitted C# instead.</para>
/// </summary>
internal sealed partial class CoreInterpreter
{
    private readonly CoreProgram _program;
    private readonly CoreEvaluationBudget _budget;
    private readonly CoreBranchSites _sites;

    public CoreInterpreter(CoreProgram program, CoreEvaluationBudget budget, CoreBranchSites sites)
    {
        _program = program;
        _budget = budget;
        _sites = sites;
    }

    public CoreProgram Program => _program;

    internal void BeginRun(CancellationToken cancellationToken = default)
    {
        _examples?.Clear();
        _budget.Reset();
        _budget.CancellationToken = cancellationToken;
    }

    internal static CoreEvaluationRefusal Refuse(string reason) => new(reason);

    internal static CoreEvaluationRefusal Refuse(CoreNode node, string reason) =>
        new($"{reason} at line {node.Origin.Location.Line}, column {node.Origin.Location.Column}");

    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;
    private static object BoxBool(bool value) => value ? BoxedTrue : BoxedFalse;

    private Stack<Frame>? _framePool;

    internal Frame RentFrame(CoreProgramModule module, int size)
    {
        if (_framePool is { Count: > 0 })
        {
            var frame = _framePool.Pop();
            frame.Reset(module, size);
            return frame;
        }
        return new Frame(module, size);
    }

    internal void ReturnFrame(Frame frame)
    {
        if (frame.Escaped)
            return;
        var pool = _framePool ??= new Stack<Frame>(8);
        if (pool.Count < 16)
        {
            frame.Clear();
            pool.Push(frame);
        }
    }

    // ── Frames ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The state one body runs in: its locals by id, its module, the call record it reports through, and
    /// the values its statement's prelude hoisted.</summary>
    internal sealed class Frame
    {
        public Frame(CoreProgramModule module, int size)
        {
            Module = module;
            Locals = new object?[Math.Max(size, 1)];
        }

        public CoreProgramModule Module { get; private set; }

        public ModuleAnalysis Analysis => Module.Analysis;

        public object?[] Locals { get; private set; }

        internal void Reset(CoreProgramModule module, int size)
        {
            Module = module;
            if (size > Locals.Length)
                Locals = new object?[size];
            else
                Array.Clear(Locals, 0, Locals.Length);
            Function = null;
            HasErrorType = false;
            Call = -1;
            Stage = 0;
            Line = 0;
            RecordsLines = false;
            Intents = null;
            Self = null;
            SelfField = null;
            Capabilities = null;
            It = null;
            HasIt = false;
            LambdaDepth = 0;
            BranchTarget = null;
            Bindings = null;
            InRow = false;
            UnwrapsCalls = false;
            Escaped = false;
            Hoisted?.Clear();
        }

        internal void Clear()
        {
            Array.Clear(Locals, 0, Locals.Length);
            Function = null;
            Intents = null;
            Self = null;
            SelfField = null;
            Capabilities = null;
            It = null;
            BranchTarget = null;
            Bindings = null;
            Hoisted?.Clear();
        }

        /// <summary>The function the body belongs to, when it is a function's.</summary>
        public CoreProgramFunction? Function { get; set; }

        /// <summary>Set when a closure captures this frame beyond the current call so it is not pooled or cleared.</summary>
        public bool Escaped { get; set; }

        /// <summary>Whether a rejection the body propagates returns as an error result.</summary>
        public bool HasErrorType { get; set; }

        /// <summary>The call record, stage and line the body reports, as the emitted body's <c>__call</c>,
        /// <c>__stage</c> and <c>__line</c>.</summary>
        public long Call { get; set; } = -1;

        public long Stage { get; set; }

        public long Line { get; set; }

        public bool RecordsLines { get; set; }

        /// <summary>The events the body gathers, when it emits.</summary>
        public List<IDomainIntent>? Intents { get; set; }

        /// <summary>The record whose checks run, read by <see cref="CoreSelf"/>.</summary>
        public object? Self { get; set; }

        /// <summary>How a check reads a field of the record it checks, before the record exists.</summary>
        public Func<string, object?>? SelfField { get; set; }

        /// <summary>The capabilities the body reads, by name.</summary>
        public IReadOnlyDictionary<string, object?>? Capabilities { get; set; }

        /// <summary>The subject a row reads as <c>it</c>.</summary>
        public object? It { get; set; }

        public bool HasIt { get; set; }

        public int LambdaDepth { get; set; }

        /// <summary>The branch table the body records its sites in, by target.</summary>
        public string? BranchTarget { get; set; }

        /// <summary>The binding id each local takes when the body records bindings.</summary>
        public IReadOnlyDictionary<CoreLocal, int>? Bindings { get; set; }

        /// <summary>Whether the body is a row's: calls go through each function's entry.</summary>
        public bool InRow { get; set; }

        /// <summary>Whether a call this frame makes gives its success value: a <c>forall</c> block reads a call of a
        /// rejecting function as the value it returns, and a rejection says nothing about the binding.</summary>
        public bool UnwrapsCalls { get; set; }

        public Dictionary<CoreExpr, object?>? Hoisted { get; set; }

        public void Ensure(int id)
        {
            if (id < Locals.Length)
                return;
            var grown = new object?[Math.Max(id + 1, Locals.Length * 2)];
            Array.Copy(Locals, grown, Locals.Length);
            Locals = grown;
        }

        public object? Read(CoreLocal local) =>
            local.Id < Locals.Length ? Locals[local.Id] : throw Refuse($"the local {local} is read before it is bound");

        public void Bind(CoreLocal local, object? value)
        {
            Ensure(local.Id);
            Locals[local.Id] = value;
        }
    }

    internal sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public static readonly ReferenceComparer<T> Instance = new();

        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    // ── Types ───────────────────────────────────────────────────────────────────────────────────────────────────

    private readonly Dictionary<BoundType, ResolvedBoundType?> _resolved = new(ReferenceComparer<BoundType>.Instance);

    internal ResolvedBoundType? Resolve(BoundType? type, ModuleAnalysis analysis)
    {
        if (type is null)
            return null;
        if (_resolved.TryGetValue(type, out var known))
            return known;
        var resolved = analysis.ResolveBaseType(type);
        _resolved[type] = resolved;
        return resolved;
    }

    internal BoundType? BaseOf(BoundType? type, ModuleAnalysis analysis) =>
        type is null ? null : Resolve(type, analysis)?.Base ?? type;

    internal string? BuiltInNameOf(BoundType? type, ModuleAnalysis analysis) =>
        BaseOf(type, analysis)?.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    internal int AliasHopsOf(BoundType? type, ModuleAnalysis analysis) =>
        type is null ? 0 : Resolve(type, analysis)?.AliasHops ?? 0;

    private static bool IsContainerType(BoundType? type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: > 0 };

    // ── Values ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The value <paramref name="value"/> holds in <paramref name="frame"/>.</summary>
    internal object? Eval(CoreExpr value, Frame frame)
    {
        try
        {
            return Evaluate(value, frame);
        }
        catch (Exception error) when (error is ArithmeticException or ArgumentException or InvalidOperationException or LandingRejectionException
            && FaultSite(error) is null)
        {
            error.Data[typeof(CoreInterpreter)] = $"{frame.Module.Name}:{value.Origin.Location}:{value.Origin.End}";
            throw;
        }
    }

    internal static string? FaultSite(Exception error) => error.Data[typeof(CoreInterpreter)] as string;

    private object? Evaluate(CoreExpr value, Frame frame)
    {
        _budget.Step();
        if (frame.Hoisted is { } hoisted && hoisted.TryGetValue(value, out var held))
            return held;
        switch (value)
        {
            case CoreLiteral literal:
                return LiteralValue(literal, frame);
            case CoreLocalRef local:
                return frame.Read(local.Local);
            case CoreSelf:
                return frame.Self ?? throw Refuse(value, "`self` is read with no record");
            case CoreCapabilityRef capability:
                return frame.Capabilities is { } capabilities && capabilities.TryGetValue(capability.Name, out var given)
                    ? given
                    : throw Refuse(value, "a capability is read");
            case CoreSymbolRef symbol:
                return SymbolValue(symbol, frame);
            case CoreMember member:
                return MemberValue(member, frame);
            case CoreIndex index:
                return IndexValue(index, frame);
            case CoreBinary binary:
                return BinaryValue(binary, frame);
            case CoreUnary unary:
                return UnaryValue(unary, frame);
            case CoreRounding rounding:
                return RoundingValue(rounding, frame);
            case CoreConversion conversion:
                return ConversionValue(conversion, frame);
            case CoreLanding landing:
                return LandingValue(landing, frame);
            case CoreAliasCreate create:
                return AliasCreateValue(create, frame);
            case CoreCall call:
                return CallValue(call, frame);
            case CoreIndirectCall indirect:
            {
                var callee = Eval(indirect.Callee, frame) as EvaluatedFunction
                    ?? throw Refuse(value, "a call of a value that is no function");
                var arguments = new object?[indirect.Arguments.Length];
                for (var i = 0; i < arguments.Length; i++)
                    arguments[i] = Eval(indirect.Arguments[i], frame);
                return callee.Invoke(arguments);
            }
            case CoreIntrinsicCall intrinsic:
                return IntrinsicValue(intrinsic, frame);
            case CoreTransitionCall:
                throw Refuse(value, "a transition is called");
            case CoreCaseConstruct construct:
                return CaseValue(construct, frame);
            case CoreRecord record:
                return RecordValue(record, frame);
            case CoreRecordUpdate update:
                return UpdateInWrittenOrder(update, frame);
            case CoreListUpdate update:
            {
                var list = AsList(Eval(update.List, frame), update);
                var index = Eval(update.Index, frame);
                var item = Eval(update.Value, frame);
                return list.SetItem(AsLong(index, update), item);
            }
            case CoreMapUpdate update:
            {
                var map = AsMap(Eval(update.Map, frame), update);
                var key = Inspected(Eval(update.Key, frame));
                var item = Eval(update.Value, frame);
                return map.Set(key!, item);
            }
            case CoreSetLiteral set:
            {
                var element = set.Type!.TypeArguments[0];
                return TrulicSet.From(set.Elements.Select(item => Inspected(ElementAt(item, element, frame))!));
            }
            case CoreListLiteral list:
                return ListValue(list, list.Type, frame);
            case CoreMapLiteral map:
                return MapValue(map, frame);
            case CoreSome some:
                return SomeValue(some, some.Type, frame);
            case CoreNone none:
                return NoneOf(none.Type, none, frame);
            case CoreConditional conditional:
                return ConditionalValue(conditional, frame);
            case CoreLambda lambda:
                return LambdaValue(lambda, frame);
            case CoreBlock { Statements.Length: 0, Result: { } result }:
                return Eval(result, frame);
            case CoreBlock:
                throw Refuse(value, "a block of statements in a value position");
            case CoreDecision decision:
                return DecisionValue(decision, frame);
            case CoreOptionValue option:
                return AsOption(Eval(option.Option, frame), option).Value;
            case CoreResultValue result:
                return ResultOf(Eval(result.Result, frame), result).Value;
            case CoreResultError error:
                return ResultOf(Eval(error.Result, frame), error).Error;
            case CoreRejectionKind kind:
                return Eval(kind.Rejection, frame) is IRejectionUnion union
                    ? union.Kind
                    : throw Refuse(value, "the kind of a value that is no rejection union");
            case CoreNarrowed narrowed:
                return Eval(narrowed.Value, frame);
            case CorePayload payload:
                return PayloadValue(payload, frame);
            case CoreIt:
                return frame.HasIt ? frame.It : throw Refuse(value, "`it` is read outside a row");
            case CoreUnresolved unresolved:
                throw Refuse(value, $"the core IR has no form: {unresolved.Reason}");
            default:
                throw Refuse(value, $"a {value.GetType().Name} is no value the evaluator runs");
        }
    }

    // ── Host-value helpers ──────────────────────────────────────────────────────────────────────────────────────

    internal static TrulicList<object?> AsList(object? value, CoreNode at) =>
        value is TrulicList<object?> list ? list : throw Refuse(at, $"{Kind(value)} where a list goes");

    internal static TrulicSet<object> AsSet(object? value, CoreNode at) =>
        value is TrulicSet<object> set ? set : throw Refuse(at, $"{Kind(value)} where a set goes");

    internal static TrulicMap<object, object?> AsMap(object? value, CoreNode at) =>
        value is TrulicMap<object, object?> map ? map : throw Refuse(at, $"{Kind(value)} where a map goes");

    internal static Option<object?> AsOption(object? value, CoreNode at) =>
        value is Option<object?> option ? option : throw Refuse(at, $"{Kind(value)} where an option goes");

    internal static Result<object?, object?> ResultOf(object? value, CoreNode at) =>
        value is Result<object?, object?> result ? result : throw Refuse(at, $"{Kind(value)} where a result goes");

    internal static long AsLong(object? value, CoreNode at) => value switch
    {
        long whole => whole,
        int small => small,
        EvaluatedAlias alias => AsLong(alias.Value, at),
        _ => throw Refuse(at, $"{Kind(value)} where an Integer goes"),
    };

    internal static bool AsBool(object? value, CoreNode at) =>
        value is bool truth ? truth : throw Refuse(at, $"{Kind(value)} where a Boolean goes");

    /// <summary>What <paramref name="value"/> is, with its article, in the words of an author: a refusal shows it.</summary>
    internal static string Kind(object? value) => value switch
    {
        null => "a missing value",
        IEvaluatedValue declared => $"a `{declared.HostTypeName}`",
        string => "a String",
        bool => "a Boolean",
        long or int => "an Integer",
        decimal => "a Decimal",
        TrulicList<object?> => "a List",
        TrulicSet<object> => "a Set",
        TrulicMap<object, object?> => "a Map",
        Option<object?> => "an Option",
        Result<object?, object?> => "a Result",
        _ when TimeTypes.FirstOrDefault(type => IsTimeValueOf(type, value) == true) is { } time =>
            time == "Instant" ? "an Instant" : $"a {time}",
        TrulicBytes => "a Bytes value",
        Guid => "a Uuid",
        EvaluatedFunction => "a function",
        _ when !value.GetType().IsGenericType => $"a {value.GetType().Name}",
        _ => "a value of another form",
    };

    /// <summary><paramref name="value"/> below <paramref name="hops"/> alias layers.</summary>
    internal static object? UnwrapAlias(object? value, int hops)
    {
        for (var i = 0; i < hops; i++)
        {
            if (value is not EvaluatedAlias alias)
                throw Refuse($"an alias layer is read of {Kind(value)}");
            value = alias.Value;
        }
        return value;
    }

    /// <summary>An operand of an operator, read below the alias layers of a scalar type.</summary>
    private object? ScalarRead(BoundType? type, object? value, ModuleAnalysis analysis) =>
        type is not null
        && Resolve(type, analysis) is { AliasHops: > 0 and var hops, Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } }
            ? UnwrapAlias(value, hops)
            : value;

    private object? ScalarValue(CoreExpr operand, Frame frame) =>
        ScalarRead(operand.Type, Eval(operand, frame), frame.Analysis);

    internal static Rational ToRational(object? value, CoreNode? at) => value switch
    {
        Rational rational => rational,
        long whole => whole,
        int small => (long)small,
        decimal exact => exact,
        _ => throw (at is null ? Refuse($"{Kind(value)} where a number goes") : Refuse(at, $"{Kind(value)} where a number goes")),
    };

    /// <summary><paramref name="value"/> at the host type of the built-in number <paramref name="to"/>, as a C#
    /// cast to that type converts it.</summary>
    internal static object? CastNumber(object? value, string to, CoreNode? at) => to switch
    {
        "Integer" => value switch
        {
            long whole => (object)whole,
            int small => (long)small,
            decimal exact => checked((long)exact),
            _ => throw (at is null ? Refuse($"{Kind(value)} cast to Integer") : Refuse(at, $"{Kind(value)} cast to Integer")),
        },
        "Decimal" => value switch
        {
            decimal exact => (object)exact,
            long whole => (decimal)whole,
            int small => (decimal)small,
            Rational rational => rational.ToDecimalExact(),
            _ => throw (at is null ? Refuse($"{Kind(value)} cast to Decimal") : Refuse(at, $"{Kind(value)} cast to Decimal")),
        },
        "Rational" => (object)ToRational(value, at),
        _ => throw (at is null ? Refuse($"a cast to {to}") : Refuse(at, $"a cast to {to}")),
    };

    // ── Literals and names ──────────────────────────────────────────────────────────────────────────────────────

    private Dictionary<CoreLiteral, object?>? _literals;

    private object? LiteralValue(CoreLiteral literal, Frame frame)
    {
        if (_literals is not null && _literals.TryGetValue(literal, out var cached))
            return cached;
        var type = BuiltInNameOf(literal.Type, frame.Analysis);
        object? computed;
        switch (literal.Kind)
        {
            case LiteralKind.String:
                if (type is not null && type != "String" && !IsTextLike(type))
                    computed = TextLiteralScalar(type, literal.Value) ?? throw Refuse(literal, $"a text literal of a {type}");
                else
                    computed = literal.Value;
                break;
            case LiteralKind.Integer or LiteralKind.Decimal when type is "Rational" or "Decimal":
                computed = NumberAt(type, ExactDigits(literal.Value));
                break;
            case LiteralKind.Integer or LiteralKind.HexByte:
                computed = ParseWhole(literal.Value, literal);
                break;
            case LiteralKind.Decimal:
                computed = Rational.ParseExact(literal.Value);
                break;
            case LiteralKind.Boolean:
                computed = BoxBool(string.Equals(literal.Value, "true", StringComparison.OrdinalIgnoreCase));
                break;
            case LiteralKind.None:
                computed = NoneOf(literal.Type, literal, frame);
                break;
            default:
                throw Refuse(literal, $"a {literal.Kind} literal");
        }
        (_literals ??= new Dictionary<CoreLiteral, object?>(ReferenceComparer<CoreLiteral>.Instance))[literal] = computed;
        return computed;
    }

    private static bool IsTextLike(string type) => type is "String";

    /// <summary>The value a text literal of the scalar <paramref name="type"/> parses to, as
    /// <see cref="Naming.HostTypeMapping.EmitStringLiteralScalar"/> writes it in C#, or null.</summary>
    private static object? TextLiteralScalar(string type, string text) => type switch
    {
        "Uuid" => new Guid(text),
        "Instant" => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, HostInstantFormats.ParseStyles),
        "LocalDateTime" => DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.None),
        "Duration" => TrulicDuration.Parse(text),
        "Date" or "Time" => HostCalendar.Parse(type, text),
        "Collation" => Collation.For(text),
        _ => null,
    };

    private static object ParseWhole(string written, CoreNode at)
    {
        if (written.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            var parsed = BigInteger.Parse("0" + written.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return parsed >= long.MinValue && parsed <= long.MaxValue ? (long)parsed : throw Refuse(at, "a hex literal past Integer");
        }
        return long.TryParse(written, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)
            ? whole
            : throw Refuse(at, $"the whole number {written}");
    }

    internal static object NumberAt(string type, string digits) =>
        type == "Decimal" ? (object)Rational.ParseExact(digits).ToDecimalExact() : Rational.ParseExact(digits);

    /// <summary>The exact decimal digits of a number literal, negated or not, a whole number written in hex
    /// included.</summary>
    internal static string? LiteralDigits(CoreExpr value) => value switch
    {
        CoreLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte } literal => ExactDigits(literal.Value),
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: CoreLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte } literal } =>
            Negated(ExactDigits(literal.Value)),
        CoreConversion { Conversion: BoundConversionKind.Widen } conversion => LiteralDigits(conversion.Operand),
        _ => null,
    };

    private static string Negated(string digits) =>
        digits.StartsWith("-", StringComparison.Ordinal) ? digits.Substring(1) : "-" + digits;

    private static string ExactDigits(string written) =>
        written.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? BigInteger.Parse("0" + written.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                .ToString(CultureInfo.InvariantCulture)
            : written;

    private static object? NoneOf(BoundType? type, CoreNode at, Frame frame)
    {
        if (type is null)
            throw Refuse(at, "a `None` of no type");
        if (type.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" })
            return default(Option<object?>);
        throw Refuse(at, "a `None` of a type other than an option");
    }

    private object? SymbolValue(CoreSymbolRef symbol, Frame frame)
    {
        switch (symbol.Kind, symbol.Symbol)
        {
            case (CoreSymbolKind.EnumMember, BoundVariantSymbol variant):
                return MemberOfOwner(variant.Owner ?? symbol.Type, variant.Name, symbol, frame);
            case (CoreSymbolKind.Function, BoundDeclarationSymbol function):
            {
                var target = _program.Function(function.Module, function.Name)
                    ?? throw Refuse(symbol, $"the function {function.Module}.{function.Name} has no core IR");
                frame.Escaped = true;
                return new EvaluatedFunction(arguments => InvokeEntry(target, arguments, frame));
            }
            case (CoreSymbolKind.Constant, BoundDeclarationSymbol constant):
                return ConstantValue(constant.Module, constant.Name, symbol);
            case (CoreSymbolKind.Example, BoundExampleSymbol example):
                return ExampleValue(example.Owner, example.Name, symbol, frame);
            case (CoreSymbolKind.Member, BoundMemberSymbol { ExampleOwner: { } exampleOwner } member):
                return ExampleValue(exampleOwner, member.Name, symbol, frame);
            case (CoreSymbolKind.Intrinsic, _):
                return BuiltInNameOf(symbol.Type, frame.Analysis) switch
                {
                    "Integer" when symbol.Name == "MaxValue" => long.MaxValue,
                    "Integer" when symbol.Name == "MinValue" => long.MinValue,
                    "Bytes" when symbol.Name == "Empty" => TrulicBytes.Empty,
                    "Uuid" when symbol.Name == "Empty" => Guid.Empty,
                    "Zone" when symbol.Name == "Utc" => Zone.Utc,
                    _ => throw Refuse(symbol, $"the built-in value {symbol.Name}"),
                };
            default:
                throw Refuse(symbol, $"a {symbol.Kind} name");
        }
    }

    private object? MemberValue(CoreMember member, Frame frame)
    {
        if (member.Object is CoreSelf && frame.SelfField is { } field)
            return field(member.Member);
        if (member.Member == "Text" && IntrinsicMemberCalls.UniversalProjection(member.Member)
            && member.Object.Type is { } owner && frame.Analysis.DeclaresMember(owner, member.Member) != true)
            return TextOf(member.Object, member, frame);
        var receiver = Eval(member.Object, frame);
        return ReadMember(receiver, member.Member, member, member.Object.Type);
    }

    private object? ReadMember(object? receiver, string name, CoreNode at, BoundType? receiverType)
    {
        if (receiver is EvaluatedRecord record && receiverType?.Identity is BoundTypeIdentity.Declared trait
            && _records.TryGetValue(record.Declaration, out var info)
            && info.TraitFields?.TryGetValue((trait, name), out var path) == true)
        {
            var value = ReadMember(record, path[0], at);
            if (path.Length == 1) return value;
            var owner = info.Core.Fields[record.IndexOf(path[0])].Type;
            for (var i = 1; i < path.Length; i++)
            {
                value = ReadMember(value, path[i], at, owner);
                if (i + 1 < path.Length && owner is not null)
                    owner = info.Module.Analysis.MemberTypeOf(owner, path[i]);
            }
            return value;
        }
        return ReadMember(receiver, name, at);
    }

    internal static object? ReadMember(object? receiver, string name, CoreNode at) => receiver switch
    {
        EvaluatedRecord record => record.IndexOf(name) is >= 0 and var i ? record.Values[i] : throw Refuse(at, $"the record has no field {name}"),
        EvaluatedCase @case => @case.FieldNames.ToList().IndexOf(name) is >= 0 and var i ? @case.Values[i] : throw Refuse(at, $"the case has no field {name}"),
        EvaluatedAlias alias when name == "Value" => alias.Value,
        EvaluatedTypeUnion { Value: EvaluatedCase @case } when @case.FieldNames.Contains(name) => ReadMember(@case, name, at),
        EvaluatedTypeUnion union when name == "Value" => union.Value,
        _ => throw Refuse(at, $"the member {name} of {Kind(receiver)}"),
    };

    private object? IndexValue(CoreIndex index, Frame frame)
    {
        var collection = Eval(index.Collection, frame);
        var at = Eval(index.Index, frame);
        return collection switch
        {
            TrulicList<object?> list => list[AsLong(at, index)],
            _ => throw Refuse(index, $"an index into {Kind(collection)}"),
        };
    }

    private object? PayloadValue(CorePayload payload, Frame frame)
    {
        if (payload.Field is not { } field)
            throw Refuse(payload, "a payload read that names no field");
        return ReadMember(Eval(payload.Value, frame), field, payload);
    }

    // ── Operators ───────────────────────────────────────────────────────────────────────────────────────────────

    internal Action<CoreProgramModule, CoreBinary, object?, object?>? Compared { get; set; }

    private object? BinaryValue(CoreBinary binary, Frame frame)
    {
        var analysis = frame.Analysis;
        switch (binary.Operator)
        {
            case CoreBinaryOperator.And:
                return AsBool(Eval(binary.Left, frame), binary) && AsBool(Eval(binary.Right, frame), binary);
            case CoreBinaryOperator.Or:
                return AsBool(Eval(binary.Left, frame), binary) || AsBool(Eval(binary.Right, frame), binary);
            case CoreBinaryOperator.Equal or CoreBinaryOperator.NotEqual:
            {
                var type = EqualityTypeOf(binary.Left, binary.Right, analysis);
                var left = EqualityOperand(binary.Left, type, frame);
                var right = EqualityOperand(binary.Right, type, frame);
                Compared?.Invoke(frame.Module, binary, left, right);
                var same = EvaluatedObject.ValuesEqual(left, right);
                return binary.Operator == CoreBinaryOperator.Equal ? same : !same;
            }
        }
        var leftBase = BuiltInNameOf(binary.Left.Type, analysis);
        var rightBase = BuiltInNameOf(binary.Right.Type, analysis);
        if (binary.Operator is CoreBinaryOperator.Less or CoreBinaryOperator.LessOrEqual or CoreBinaryOperator.Greater
            or CoreBinaryOperator.GreaterOrEqual)
        {
            int order;
            if (BaseOf(binary.Left.Type ?? binary.Right.Type, analysis) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } })
            {
                var l = UnwrapAlias(Eval(binary.Left, frame), AliasHopsOf(binary.Left.Type, analysis));
                var r = UnwrapAlias(Eval(binary.Right, frame), AliasHopsOf(binary.Right.Type, analysis));
                order = EvaluatedObject.CompareValues(AsOption(l, binary), AsOption(r, binary));
            }
            else if (leftBase == "String" && rightBase == "String")
            {
                order = TrulicOrdering.Compare((string?)ScalarValue(binary.Left, frame), (string?)ScalarValue(binary.Right, frame));
            }
            else if (leftBase is not null && rightBase is not null && leftBase != rightBase
                     && ConversionLattice.IsNumeric(leftBase) && ConversionLattice.IsNumeric(rightBase)
                     && ConversionLattice.NumericJoin(leftBase, rightBase) is { } common)
            {
                var l = CastNumber(ScalarValue(binary.Left, frame), common, binary);
                var r = CastNumber(ScalarValue(binary.Right, frame), common, binary);
                Compared?.Invoke(frame.Module, binary, l, r);
                order = CompareHost(l, r, binary);
            }
            else
            {
                var l = ScalarValue(binary.Left, frame);
                var r = ScalarValue(binary.Right, frame);
                Compared?.Invoke(frame.Module, binary, l, r);
                order = CompareHost(l, r, binary);
            }
            return binary.Operator switch
            {
                CoreBinaryOperator.Less => order < 0,
                CoreBinaryOperator.LessOrEqual => order <= 0,
                CoreBinaryOperator.Greater => order > 0,
                _ => order >= 0,
            };
        }
        var resultBase = BuiltInNameOf(binary.Type, analysis);
        if (binary.Operator == CoreBinaryOperator.Divide || resultBase == "Rational" || binary.Mode == CoreNumericMode.Rational)
        {
            var l = ToRational(ScalarValue(binary.Left, frame), binary);
            var r = ToRational(ScalarValue(binary.Right, frame), binary);
            if (_budget.ChargeExpansion)
                _budget.Expand((long)l.Numerator.ToByteArray().Length + l.Denominator.ToByteArray().Length
                    + r.Numerator.ToByteArray().Length + r.Denominator.ToByteArray().Length);
            return binary.Operator switch
            {
                CoreBinaryOperator.Add => l + r,
                CoreBinaryOperator.Subtract => l - r,
                CoreBinaryOperator.Multiply => l * r,
                _ => l / r,
            };
        }
        if (resultBase == "Integer")
        {
            var l = AsLong(ScalarValue(binary.Left, frame), binary);
            var r = AsLong(ScalarValue(binary.Right, frame), binary);
            return binary.Operator switch
            {
                CoreBinaryOperator.Add => TrulicMath.AddInteger(l, r),
                CoreBinaryOperator.Subtract => TrulicMath.SubtractInteger(l, r),
                _ => TrulicMath.MultiplyInteger(l, r),
            };
        }
        {
            var l = ScalarValue(binary.Left, frame);
            var r = ScalarValue(binary.Right, frame);
            if (binary.Operator == CoreBinaryOperator.Add && (l is string || r is string))
            {
                _budget.Expand((long)((l as string)?.Length ?? 0) + ((r as string)?.Length ?? 0));
                return string.Concat(l, r);
            }
            if (l is decimal || r is decimal)
            {
                var dl = (decimal)CastNumber(l, "Decimal", binary)!;
                var dr = (decimal)CastNumber(r, "Decimal", binary)!;
                return binary.Operator switch
                {
                    CoreBinaryOperator.Add => dl + dr,
                    CoreBinaryOperator.Subtract => dl - dr,
                    _ => dl * dr,
                };
            }
            if (l is long ll && r is long lr)
            {
                return binary.Operator switch
                {
                    CoreBinaryOperator.Add => checked(ll + lr),
                    CoreBinaryOperator.Subtract => checked(ll - lr),
                    _ => checked(ll * lr),
                };
            }
            return TemporalArithmeticValue(binary.Operator, l, r)
                ?? throw Refuse(binary, $"the operator {binary.Operator} over {Kind(l)} and {Kind(r)}");
        }
    }

    /// <summary>The order of two host values, as the C# operators of their type order them.</summary>
    internal static int CompareHost(object? left, object? right, CoreNode at) => (left, right) switch
    {
        (long l, long r) => l.CompareTo(r),
        (decimal l, decimal r) => l.CompareTo(r),
        (Rational l, Rational r) => l.CompareTo(r),
        (IComparable l, { } r) when IsTimeValue(l) && l.GetType() == r.GetType() => l.CompareTo(r),
        (string l, string r) => TrulicOrdering.Compare(l, r),
        (EvaluatedObject l, _) => l.CompareTo(right),
        _ => throw Refuse(at, $"an ordering of {Kind(left)} and {Kind(right)}"),
    };

    /// <summary>The type both sides of an equality compare as.</summary>
    private BoundType? EqualityTypeOf(CoreExpr left, CoreExpr right, ModuleAnalysis analysis)
    {
        var l = left.Type;
        var r = right.Type;
        if (l is null || r is null)
            return l ?? r;
        if (ModuleAnalysis.SameType(l, r))
            return l;
        if (ConversionLattice.ComparisonJoin(l, r, analysis) is { } joined)
            return joined;
        return Resolve(l, analysis)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var ln } } lb
            && Resolve(r, analysis)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var rn } } rb
            && ConversionLattice.NumericJoin(ln, rn) is { } numeric
                ? numeric == ln ? lb : rb
                : l;
    }

    private object? EqualityOperand(CoreExpr side, BoundType? type, Frame frame)
    {
        var value = Eval(side, frame);
        if (type is null || side.Type is not { } own || ModuleAnalysis.SameType(own, type))
            return value;
        if (type.Identity is BoundTypeIdentity.BuiltIn { Name: var numeric } && type.TypeArguments.Count == 0
            && ConversionLattice.IsNumeric(numeric))
            return CastNumber(ScalarRead(own, value, frame.Analysis), numeric, side);
        return ConvertContainer(value, own, type, frame, depth: 0, side) is { } converted ? converted.Value : value;
    }

    private object? UnaryValue(CoreUnary unary, Frame frame)
    {
        if (unary.Operator == CoreUnaryOperator.Not)
            return !AsBool(Eval(unary.Operand, frame), unary);
        var analysis = frame.Analysis;
        if (LiteralDigits(unary) is { } digits)
        {
            var exact = BuiltInNameOf(unary.Type, analysis);
            var operandType = BuiltInNameOf(unary.Operand.Type, analysis);
            if (exact is "Decimal" or "Rational")
                return NumberAt(exact, digits);
            if (operandType is "Decimal" or "Rational")
            {
                var positive = NumberAt(operandType, Negated(digits));
                return positive is decimal d ? (object)(-d) : -(Rational)positive;
            }
            return digits == "-9223372036854775808"
                ? long.MinValue
                : digits.StartsWith("-", StringComparison.Ordinal)
                    ? checked(-(long)ParseWhole(digits.Substring(1), unary))
                    : ParseWhole(digits, unary);
        }
        var operand = ScalarValue(unary.Operand, frame);
        if (BuiltInNameOf(unary.Type, analysis) == "Rational")
            return -ToRational(operand, unary);
        return operand switch
        {
            long whole => (object)checked(-whole),
            decimal exact => -exact,
            Rational rational => -rational,
            _ => throw Refuse(unary, $"a negation of {Kind(operand)}"),
        };
    }

    private Rational RoundingValue(CoreRounding rounding, Frame frame)
    {
        var mode = rounding.Mode switch
        {
            CoreRoundingMode.HalfUp => TrulicRounding.HalfUp,
            CoreRoundingMode.HalfDown => TrulicRounding.HalfDown,
            CoreRoundingMode.HalfEven => TrulicRounding.HalfEven,
            CoreRoundingMode.Floor => TrulicRounding.Floor,
            CoreRoundingMode.Ceiling => TrulicRounding.Ceiling,
            CoreRoundingMode.Truncate => TrulicRounding.Truncate,
            CoreRoundingMode.Away => TrulicRounding.Away,
            _ => (TrulicRounding)Enum.Parse(typeof(TrulicRounding), rounding.Mode.ToString()),
        };
        var value = ToRational(ScalarValue(rounding.Operand, frame), rounding);
        if (rounding.Increment is { } increment)
            return value.Round(ToRational(Eval(increment, frame), rounding), mode);
        if (_budget.AllowsDecimalGrid?.Invoke(rounding.DecimalPlaces) == false
            && !TrulicMath.IsOnDecimalGrid(value, rounding.DecimalPlaces))
            throw new CoreEvaluationRefusal("decimal grid exceeds the sampling budget") { ResourceLimit = true };
        return TrulicMath.Round(value, rounding.DecimalPlaces, mode);
    }

    // ── Containers ──────────────────────────────────────────────────────────────────────────────────────────────

    private BoundType? ListElementOf(BoundType? slot, ModuleAnalysis analysis) =>
        slot is not null && Resolve(slot, analysis)?.Base is
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [{ } element] }
            ? element
            : null;

    /// <summary>A <c>Bytes</c> literal: each element is cast to a byte, and one out of range throws as in the
    /// emitted C#.</summary>
    private TrulicBytes BytesLiteral(CoreListLiteral list, Frame frame)
    {
        var content = new byte[list.Elements.Length];
        for (var i = 0; i < content.Length; i++)
        {
            var element = list.Elements[i];
            var value = element is CoreLiteral { Kind: LiteralKind.HexByte } hex ? ParseWhole(hex.Value, hex) : ScalarValue(element, frame);
            content[i] = checked((byte)AsLong(value, element));
        }
        return TrulicBytes.From(content);
    }

    private object? ListValue(CoreListLiteral list, BoundType? type, Frame frame)
    {
        if (BuiltInNameOf(type, frame.Analysis) == "Bytes")
            return BytesLiteral(list, frame);
        var element = ListElementOf(type, frame.Analysis);
        var items = new object?[list.Elements.Length];
        for (var i = 0; i < items.Length; i++)
            items[i] = ElementAt(list.Elements[i], element, frame);
        object? landed = TrulicList.Of(items);
        return type is not null && Resolve(type, frame.Analysis) is { AliasHops: > 0 } resolved
            ? LandUpThePath(landed, resolved, frame, list)
            : landed;
    }

    /// <summary>An element of a list or an option built in place, at the element type of the container.</summary>
    private object? ElementAt(CoreExpr item, BoundType? element, Frame frame)
    {
        var analysis = frame.Analysis;
        if (element is not null && item is CoreConversion { Conversion: BoundConversionKind.Widen, Operand: { Type: { } from } operand }
            && LiteralDigits(operand) is null
            && NumericPayloadTarget(from, element) is { } widenTo)
            return CastNumber(Eval(operand, frame), widenTo, item);
        if (element is null || item.Type is not { } own || ModuleAnalysis.SameType(own, element)
            || item is CoreConversion or CoreLanding || Stripped(item) is CoreNone)
            return Eval(item, frame);
        if (LiteralDigits(item) is { } digits && BuiltInNameOf(element, analysis) is { } exact && exact is "Decimal" or "Rational")
            return NumberAt(exact, digits);
        if (ContainerLiteralAt(item, element, frame, out var nested))
            return nested;
        var value = Eval(item, frame);
        if (NumericPayloadTarget(own, element) is { } to)
            return CastNumber(value, to, item);
        return ConvertContainer(value, own, element, frame, depth: 0, item) is { } converted ? converted.Value : value;
    }

    /// <summary>The number a numeric payload converts to between two built-in numbers of different host types.</summary>
    private static string? NumericPayloadTarget(BoundType source, BoundType target)
    {
        if (source is not { Identity: BoundTypeIdentity.BuiltIn { Name: var from }, TypeArguments.Count: 0 }
            || target is not { Identity: BoundTypeIdentity.BuiltIn { Name: var to }, TypeArguments.Count: 0 }
            || !ConversionLattice.IsNumeric(from) || !ConversionLattice.IsNumeric(to) || !ConversionLattice.Accepts(from, to))
            return null;
        return HostNumber(from) == HostNumber(to) ? null : to;
    }

    private static string HostNumber(string name) => name switch
    {
        "Integer" => "long",
        "Decimal" => "decimal",
        "Rational" => "Rational",
        _ => name,
    };

    private bool ContainerLiteralAt(CoreExpr operand, BoundType slot, Frame frame, out object? value)
    {
        switch (operand)
        {
            case CoreListLiteral list when ListElementOf(slot, frame.Analysis) is not null && BuiltInNameOf(slot, frame.Analysis) == "List":
                value = ListValue(list, slot, frame);
                return true;
            case CoreSome some when BaseOf(slot, frame.Analysis) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } }:
                value = SomeValue(some, slot, frame);
                return true;
            default:
                value = null;
                return false;
        }
    }

    private TrulicMap<object, object?> MapValue(CoreMapLiteral map, Frame frame)
    {
        var built = TrulicMap.Empty<object, object?>();
        foreach (var entry in map.Entries)
        {
            var key = Inspected(Eval(entry.Key, frame));
            var value = Eval(entry.Value, frame);
            built = built.Set(key!, value);
        }
        return built;
    }

    private object? SomeValue(CoreSome some, BoundType? type, Frame frame)
    {
        var element = type is not null && BaseOf(type, frame.Analysis) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            ? payload
            : some.Value.Type;
        var value = element is null ? Eval(some.Value, frame) : ElementAt(some.Value, element, frame);
        object? written = Option.Some<object?>(value);
        return type is not null && Resolve(type, frame.Analysis) is { AliasHops: > 0 } resolved
            ? LandUpThePath(written, resolved, frame, some)
            : written;
    }

    /// <summary>A value a branch gives, at the type the branching node joins its branches at.</summary>
    internal object? BranchAt(CoreExpr value, BoundType? join, Frame frame)
    {
        var written = Eval(value, frame);
        var given = value;
        while (given is CoreBlock { Statements.Length: 0, Result: { } result })
            given = result;
        if (join is null || given.Type is not { } own || ModuleAnalysis.SameType(own, join)
            || given is CoreConversion or CoreLanding or CoreBlock
            || Stripped(given) is CoreNone or CoreLiteral { Kind: LiteralKind.None })
            return written;
        return ConvertContainer(written, own, join, frame, depth: 0, value) is { } converted ? converted.Value : written;
    }

    private object? ConditionalValue(CoreConditional conditional, Frame frame)
    {
        var site = _sites.Of(conditional);
        var condition = Condition(conditional.Condition, frame);
        if (condition)
        {
            RecordBranch(site, 1);
            return BranchAt(conditional.Then, conditional.Type, frame);
        }
        RecordBranch(site, 0);
        return BranchAt(conditional.Else, conditional.Type, frame);
    }

    private EvaluatedFunction? LambdaValue(CoreLambda lambda, Frame frame)
    {
        frame.Escaped = true;
        return new EvaluatedFunction(arguments =>
        {
            if (arguments.Length != lambda.Parameters.Length)
                throw Refuse(lambda, $"a lambda of {lambda.Parameters.Length} parameters called with {arguments.Length} arguments");
            return InvokeLambda(lambda, arguments, frame);
        });
    }

    private object? InvokeLambda(CoreLambda lambda, object?[] arguments, Frame frame)
    {
        _budget.Enter();
        var parameters = lambda.Parameters;
        var saved = new object?[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            frame.Ensure(parameters[i].Id);
            saved[i] = frame.Locals[parameters[i].Id];
        }
        var hoisted = frame.Hoisted;
        // A `return` in a block body records its line; the function's exit line stays the caller's.
        var (hasErrorType, intents, line) = (frame.HasErrorType, frame.Intents, frame.Line);
        frame.Hoisted = null;
        frame.LambdaDepth++;
        try
        {
            for (var i = 0; i < parameters.Length; i++)
                frame.Locals[parameters[i].Id] = arguments[i];
            if (!lambda.BlockBody)
                return Eval(lambda.Body, frame);
            // A `return` in the block gives the lambda's value, never the function's result.
            frame.HasErrorType = false;
            frame.Intents = null;
            return ExecBlock((CoreBlock)lambda.Body, frame) is { } done
                ? done.Value
                : throw Refuse(lambda, "a lambda body that ends without `return`");
        }
        finally
        {
            frame.LambdaDepth--;
            frame.Hoisted = hoisted;
            (frame.HasErrorType, frame.Intents, frame.Line) = (hasErrorType, intents, line);
            for (var i = 0; i < parameters.Length; i++)
                frame.Locals[parameters[i].Id] = saved[i];
            _budget.Exit();
        }
    }

    /// <summary><paramref name="core"/> without the conversion or the landing of the slot it fills.</summary>
    internal static CoreExpr Stripped(CoreExpr core) => core switch
    {
        CoreConversion conversion => Stripped(conversion.Operand),
        CoreLanding landing => Stripped(landing.Operand),
        _ => core,
    };

    // ── Conversions ─────────────────────────────────────────────────────────────────────────────────────────────

    private object? ConversionValue(CoreConversion conversion, Frame frame)
    {
        if (conversion.Type is { } target && BranchesReach(conversion.Operand, target))
            return Eval(conversion.Operand, frame);
        if (conversion.Conversion is BoundConversionKind.Contents && conversion.Type is { } slot
            && ContainerLiteralAt(conversion.Operand, slot, frame, out var literal))
            return literal;
        if (conversion.Conversion is BoundConversionKind.Contents && conversion.Type is { } listSlot
            && BuildsTheSlot(conversion.Operand, listSlot, frame.Analysis))
            return AliasedFrom(Eval(conversion.Operand, frame), AliasHopsOf(listSlot, frame.Analysis), listSlot, frame, conversion);
        return Converted(conversion.Operand, conversion.Operand.Type, conversion.Conversion, conversion.Type, frame);
    }

    private static bool BranchesReach(CoreExpr node, BoundType target) => node switch
    {
        CoreConditional conditional => Reaches(conditional.Then, target) && Reaches(conditional.Else, target),
        CoreDecision decision => decision.Branches.All(branch => branch.Shadowed || Reaches(branch.Body, target)),
        _ => false,
    };

    private static bool Reaches(CoreExpr value, BoundType target) =>
        value.Type is { } own && ModuleAnalysis.SameType(own, target)
        || value is CoreBlock { Statements.Length: 0, Result: { } result } && Reaches(result, target)
        || BranchesReach(value, target);

    private bool BuildsTheSlot(CoreExpr operand, BoundType slot, ModuleAnalysis analysis) =>
        ListElementOf(slot, analysis) is { } element
        && (operand is CoreIntrinsicCall { Arguments: [.., var callback] } mapped
            && GivesEveryElement(mapped.Name, mapped.Arguments.Length - 2)
            && ConvertedResult(callback) is { } produced
            && ModuleAnalysis.SameType(element, produced)
            || operand is CoreIntrinsicCall repeat && RepeatedAt(repeat) is { } repeated && ModuleAnalysis.SameType(element, repeated)
            || operand is CoreIntrinsicCall { Name: "add", Owner: { } added } && ListElementOf(added, analysis) is { } held && ModuleAnalysis.SameType(element, held));

    private static bool GivesEveryElement(string member, int index) =>
        IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var callback }
        && callback == index;

    private static BoundType? RepeatedAt(CoreIntrinsicCall call) =>
        call is { Form: CoreCallForm.Direct, Name: "List.Repeat", Arguments: [var repeated, _] } ? repeated.Type : null;

    private static BoundType? ConvertedResult(CoreExpr callback) => (callback as CoreLambda)?.ConvertedResult;

    private object? Converted(CoreExpr operand, BoundType? from, BoundConversionKind kind, BoundType? to, Frame frame)
    {
        switch (kind)
        {
            case BoundConversionKind.ToBase toBase:
                return UnwrapAlias(Eval(operand, frame), toBase.Hops);
            case BoundConversionKind.ToAlias toAlias:
                return ToAliasValue(operand, toAlias.Hops, to, frame);
            case BoundConversionKind.Widen widen:
                return WidenedValue(operand, widen.To, to, frame);
            case BoundConversionKind.ToTrait:
                return Eval(operand, frame);
            case BoundConversionKind.ToCase toCase:
                return ToCaseValue(operand, toCase, frame);
            case BoundConversionKind.Contents:
            {
                var value = Eval(operand, frame);
                return from is not null && to is not null && ConvertContainer(value, from, to, frame, depth: 0, operand) is { } converted
                    ? converted.Value
                    : value;
            }
            case BoundConversionKind.Path path:
                return PathValue(operand, from, path, to, frame);
            default:
                return Eval(operand, frame);
        }
    }

    private object? PathValue(CoreExpr operand, BoundType? from, BoundConversionKind.Path path, BoundType? to, Frame frame)
    {
        var analysis = frame.Analysis;
        switch (path.First, path.Then)
        {
            case (BoundConversionKind.Widen widen, BoundConversionKind.ToAlias toAlias):
                return AliasedFrom(WidenedValue(operand, widen.To, analysis.BuiltInType(widen.To, operand.Origin.Location), frame), toAlias.Hops, to, frame, operand);
            case (BoundConversionKind.Widen widen, BoundConversionKind.ToCase toCase):
            {
                var widened = WidenedValue(operand, widen.To, analysis.BuiltInType(widen.To, operand.Origin.Location), frame);
                return TypeCaseHolding(toCase.Union, toCase.Case, analysis) is null ? widened : IntoTypeUnion(widened, toCase.Union, toCase.Case, frame, operand);
            }
            case (BoundConversionKind.ToAlias toAlias, BoundConversionKind.ToCase toCase):
            {
                var aliased = ToAliasValue(operand, toAlias.Hops, null, frame);
                return TypeCaseHolding(toCase.Union, toCase.Case, analysis) is null ? aliased : IntoTypeUnion(aliased, toCase.Union, toCase.Case, frame, operand);
            }
            case (BoundConversionKind.ToTrait, BoundConversionKind.ToCase toCase):
                return ToCaseValue(operand, toCase, frame);
            case (BoundConversionKind.ToBase toBase, var then):
            {
                var step = AliasPathAt(from, toBase.Hops, analysis);
                return Converted(new CoreConversion(operand.Origin, step, operand, toBase), step, then, to, frame);
            }
            default:
                return Converted(operand, from, path.Then, to, frame);
        }
    }

    private BoundType? AliasPathAt(BoundType? type, int hops, ModuleAnalysis analysis) =>
        type is not null && Resolve(type, analysis) is { } resolved && hops < resolved.AliasPath.Count
            ? resolved.AliasPath[hops]
            : null;

    private object? WidenedValue(CoreExpr operand, string to, BoundType? target, Frame frame)
    {
        if (LiteralDigits(operand) is { } digits && to is "Decimal" or "Rational")
            return NumberAt(to, digits);
        var value = Eval(operand, frame);
        var hostTarget = target is not null ? BuiltInNameOf(target, frame.Analysis) ?? to : to;
        if (operand.Type is { Identity: BoundTypeIdentity.BuiltIn { Name: var own } } && target?.Identity is BoundTypeIdentity.BuiltIn
            && HostNumber(own) == HostNumber(hostTarget))
            return value;
        return CastNumber(ScalarRead(operand.Type, value, frame.Analysis), hostTarget, operand);
    }

    private object? ToAliasValue(CoreExpr operand, int hops, BoundType? alias, Frame frame)
    {
        var resolved = alias is null ? null : Resolve(alias, frame.Analysis);
        var baseName = BuiltInNameOf(resolved?.Base, frame.Analysis);
        object? inner;
        if (operand is CoreLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } or CoreUnary { Operand: CoreLiteral }
            && baseName is "Decimal" or "Rational" && LiteralDigits(operand) is { } digits)
            inner = NumberAt(baseName, digits);
        else if (operand is CoreLiteral { Kind: LiteralKind.String } text && baseName is not null and not "String")
            inner = TextLiteralScalar(baseName, text.Value) ?? throw Refuse(operand, $"a text literal of a {baseName} alias");
        else if (operand is CoreNone && resolved?.Base is { } baseType)
            inner = NoneOf(baseType, operand, frame);
        else
            inner = Eval(operand, frame);
        return AliasedFrom(inner, hops, alias, frame, operand);
    }

    /// <summary><paramref name="value"/> cast up through the last <paramref name="hops"/> alias layers of
    /// <paramref name="alias"/>: each cast runs that alias's checks.</summary>
    private object? AliasedFrom(object? value, int hops, BoundType? alias, Frame frame, CoreNode at)
    {
        if (alias is null || Resolve(alias, frame.Analysis) is not { } resolved)
            return value;
        var start = Math.Min(hops, resolved.AliasPath.Count - 1) - 1;
        for (var i = start; i >= 0; i--)
            value = CastToAlias(resolved.AliasPath[i], value, frame, at);
        return value;
    }

    private object? ToCaseValue(CoreExpr operand, BoundConversionKind.ToCase toCase, Frame frame)
    {
        if (TypeCaseHolding(toCase.Union, toCase.Case, frame.Analysis) is null || IsValueOf(operand.Type, toCase.Union, frame.Analysis))
            return Eval(operand, frame);
        return IntoTypeUnion(Eval(operand, frame), toCase.Union, toCase.Case, frame, operand);
    }

    private bool IsValueOf(BoundType? type, BoundType union, ModuleAnalysis analysis) =>
        type is not null && BaseOf(union, analysis) is { Identity: BoundTypeIdentity.Declared owner }
        && (type.Identity is BoundTypeIdentity.Case @case && @case.UnionName == owner.Name && @case.ModuleName == owner.ModuleName
            || BaseOf(type, analysis)?.Identity is BoundTypeIdentity.Declared same && same == owner);

    private BoundType? TypeCaseHolding(BoundType owner, string caseName, ModuleAnalysis analysis)
    {
        if (Resolve(owner, analysis)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { } domain
            || domain.TypeCaseOf(caseName) is null)
            return null;
        return union;
    }

    private object? LandingValue(CoreLanding landing, Frame frame)
    {
        var analysis = frame.Analysis;
        if (landing.ContainerElements)
        {
            if (landing.Type is { } slot && BuildsTheSlot(landing.Operand, slot, analysis))
                return Eval(landing.Operand, frame);
            var value = Eval(landing.Operand, frame);
            return landing.Operand.Type is { } from && landing.Type is { } to
                && ConvertContainer(value, from, to, frame, depth: 0, landing) is { } converted
                    ? converted.Value
                    : value;
        }
        if (landing.Operand is CoreConversion conversion
            && landing.Type is { } alias && Resolve(alias, analysis) is { } resolved
            && BelowAliasEntry(conversion.Operand, conversion.Operand.Type, conversion.Conversion, alias, frame) is { } entry)
        {
            var value = entry.Value;
            var start = Math.Min(entry.Hops, resolved.AliasPath.Count - 1) - 1;
            for (var i = start; i >= 0; i--)
                value = landing.Failure == CoreCheckFailure.RejectsToCaller
                    ? LandAt(resolved.AliasPath[i], value, frame, landing)
                    : CastToAlias(resolved.AliasPath[i], value, frame, landing);
            return value;
        }
        return Eval(landing.Operand, frame);
    }

    private (object? Value, int Hops)? BelowAliasEntry(CoreExpr operand, BoundType? from, BoundConversionKind kind, BoundType alias, Frame frame)
    {
        switch (kind)
        {
            case BoundConversionKind.ToAlias toAlias:
                return (ToAliasValue(operand, 0, alias, frame), toAlias.Hops);
            case BoundConversionKind.Path { Then: BoundConversionKind.ToAlias toAlias } path:
                return (Converted(operand, from, path.First, AliasPathAt(alias, toAlias.Hops, frame.Analysis), frame), toAlias.Hops);
            case BoundConversionKind.Path { Then: BoundConversionKind.Path then } path when StepTarget(from, path.First, operand, frame.Analysis) is { } step:
                return BelowAliasEntry(new CoreConversion(operand.Origin, step, operand, path.First), step, then, alias, frame);
            // A stored container whose contents widen to the alias's base, such as a List<Integer> that lands in an
            // alias over List<Decimal>: the contents convert to the base, and the value enters every layer.
            case BoundConversionKind.Contents when Resolve(alias, frame.Analysis) is { AliasHops: > 0 and var hops }
                                                   && AliasPathAt(alias, hops, frame.Analysis) is { } @base:
                return (ConversionValue(new CoreConversion(operand.Origin, @base, operand, kind), frame), hops);
            default:
                return null;
        }
    }

    private BoundType? StepTarget(BoundType? from, BoundConversionKind kind, CoreExpr at, ModuleAnalysis analysis) => kind switch
    {
        BoundConversionKind.ToBase toBase => AliasPathAt(from, toBase.Hops, analysis),
        BoundConversionKind.Widen widen => analysis.BuiltInType(widen.To, at.Origin.Location),
        _ => null,
    };

    /// <summary>A value of <paramref name="value"/>'s layers landed up the alias path of
    /// <paramref name="resolution"/>, the innermost alias first.</summary>
    private object? LandUpThePath(object? value, ResolvedBoundType resolution, Frame frame, CoreNode at)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = LandAt(resolution.AliasPath[i], value, frame, at);
        return value;
    }

    /// <summary>A value of a stored container, rebuilt with each value it holds at the type
    /// <paramref name="target"/> gives it; null when no conversion is written between the two types.</summary>
    private Box? ConvertContainer(object? value, BoundType source, BoundType target, Frame frame, int depth, CoreNode at)
    {
        var analysis = frame.Analysis;
        if (ModuleAnalysis.SameType(source, target) || SameHostType(source, target))
            return new Box(value);
        if (depth > 256)
            throw Refuse(at, "a container conversion that recurses");
        if (analysis.UnionOfCase(source) is { } instance)
            return ConvertContainer(value, instance, target, frame, depth, at);
        var sourceResolution = Resolve(source, analysis);
        var targetResolution = Resolve(target, analysis);
        var sourceBase = sourceResolution?.Base;
        var targetBase = targetResolution?.Base;
        if ((depth > 0 || IsContainerType(sourceBase)) && TypeUnionAt(target, analysis) is { } union
            && ConversionLattice.ElementCase(source, target, analysis) is { } caseType
            && ConvertContainer(value, source, caseType, frame, depth, at) is { } entered)
        {
            return new Box(LandUpThePath(IntoTypeUnion(entered.Value, union, UnionCases.NameOf(caseType.Name), frame, at), targetResolution!, frame, at));
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && sourceResolution is not null && targetResolution is not null
            && ThroughAliases(value, sourceResolution, targetResolution, frame, at) is { } aliased)
        {
            return aliased;
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && ConversionLattice.Spelled(source, target, analysis) is { } conversion)
        {
            var converted = UnwrapAlias(value, conversion.SourceUnwrapHops);
            if (sourceBase is not null && targetBase is not null && NumericPayloadTarget(sourceBase, targetBase) is { } widenTo)
                converted = CastNumber(converted, widenTo, at);
            foreach (var landing in conversion.TargetLandings)
                converted = LandAt(landing, converted, frame, at);
            return new Box(WidenedNumber(converted, sourceBase, targetBase, conversion.TargetLandings.Count, at));
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && sourceResolution is { AliasHops: > 0 } && sourceBase is not null
            && ConversionLattice.Spelled(sourceBase, target, analysis) is { TargetLandings.Count: 0 })
        {
            return new Box(WidenedNumber(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, 0, at));
        }
        var instances = sourceBase is not null && targetBase is not null
            && ConversionLattice.IsGenericInstancePair(sourceBase, targetBase, analysis);
        var sourceName = (sourceBase?.Identity as BoundTypeIdentity.BuiltIn)?.Name;
        if (sourceBase is null || targetBase is null || !instances
            && (sourceName is null
                || sourceName != (targetBase.Identity as BoundTypeIdentity.BuiltIn)?.Name
                || sourceBase.TypeArguments.Count != targetBase.TypeArguments.Count))
        {
            return null;
        }
        if (sourceResolution!.AliasHops > 0 || targetResolution!.AliasHops > 0)
        {
            return ConvertContainer(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, frame, depth, at) is { } inner
                ? new Box(LandUpThePath(inner.Value, targetResolution!, frame, at))
                : null;
        }
        if (instances)
            return new Box(RebuiltInstance(value, sourceBase, targetBase, frame, depth, at));
        if (sourceName == "List" && sourceBase.TypeArguments is [var sourceElement] && targetBase.TypeArguments is [var targetElement])
        {
            var list = AsList(value, at);
            if (ConvertContainerProbe(sourceElement, targetElement, frame, depth + 1, at) is false)
                return null;
            _budget.Expand(list.Length);
            var items = new object?[list.Length];
            var i = 0;
            foreach (var item in list)
                items[i++] = ConvertContainer(item, sourceElement, targetElement, frame, depth + 1, at)!.Value;
            return new Box(TrulicList.From(items));
        }
        if (sourceName == "Option" && sourceBase.TypeArguments is [var sourcePayload] && targetBase.TypeArguments is [var targetPayload])
        {
            var option = AsOption(value, at);
            var entersCase = depth == 0 && ConversionLattice.PayloadConvertsWhole(sourcePayload, analysis)
                && TypeUnionAt(targetPayload, analysis) is not null
                && ConversionLattice.PayloadCase(sourcePayload, targetPayload, analysis) is not null;
            if (!entersCase && ConvertContainerProbe(sourcePayload, targetPayload, frame, depth + 1, at) is false)
                return null;
            if (option.IsNone)
                return new Box(default(Option<object?>));
            object? payload;
            if (entersCase)
            {
                var payloadCase = ConversionLattice.PayloadCase(sourcePayload, targetPayload, analysis)!;
                var enteredPayload = ConvertContainer(option.Value, sourcePayload, payloadCase, frame, depth + 1, at)
                    ?? throw Refuse(at, "an option payload that enters no case");
                payload = IntoTypeUnion(enteredPayload.Value, TypeUnionAt(targetPayload, analysis)!, UnionCases.NameOf(payloadCase.Name), frame, at);
            }
            else
            {
                payload = ConvertContainer(option.Value, sourcePayload, targetPayload, frame, depth + 1, at)!.Value;
            }
            return new Box(Option.Some<object?>(payload));
        }
        if (sourceName == "Map" && sourceBase.TypeArguments is [var sourceKey, var sourceValue]
            && targetBase.TypeArguments is [var targetKey, var targetValue])
        {
            if (ConvertContainerProbe(sourceKey, targetKey, frame, depth + 1, at) is false
                || ConvertContainerProbe(sourceValue, targetValue, frame, depth + 1, at) is false)
                return null;
            var map = AsMap(value, at);
            _budget.Expand(2L * map.Length);
            return new Box(TrulicMap.Of(map
                .Select(entry => (ConvertContainer(entry.Key, sourceKey, targetKey, frame, depth + 1, at)!.Value!,
                    ConvertContainer(entry.Value, sourceValue, targetValue, frame, depth + 1, at)!.Value))
                .ToArray()));
        }
        if (sourceName == "Result")
            throw Refuse(at, "a Result converted by its arms");
        return null;
    }

    /// <summary>A record or a union value of one instance of a generic declaration, rebuilt part by part at another
    /// instance.</summary>
    private object RebuiltInstance(object? value, BoundType source, BoundType target, Frame frame, int depth, CoreNode at)
    {
        var analysis = frame.Analysis;
        object? Part(object? held, string name, BoundType? from, BoundType? to) =>
            from is not null && to is not null && ConvertContainer(held, from, to, frame, depth + 1, at) is { } converted
                ? converted.Value
                : throw Refuse(at, $"the field {name} with no conversion");
        if (value is EvaluatedRecord record)
        {
            var info = RecordOf(target, analysis, at);
            _budget.Expand(record.Values.Length);
            return Construct(info, [.. record.Values.Select((part, i) => Part(part, info.FieldNames[i],
                analysis.MemberTypeOf(source, info.FieldNames[i]), analysis.MemberTypeOf(target, info.FieldNames[i])))], frame, at);
        }
        var union = UnionOf(target, analysis) ?? throw Refuse(at, $"a conversion of {Kind(value)} between instances of a generic declaration");
        if ((value is EvaluatedTypeUnion inline ? inline.Value : value) is EvaluatedCase @case && @case.Owner == union.Key)
        {
            _budget.Expand(@case.Values.Length);
            return NewCase(union, @case.Rank, [.. @case.Values.Select((part, i) => Part(part, @case.FieldNames[i],
                PayloadTypeOf(union, source, @case.Rank, i, analysis).Type, PayloadTypeOf(union, target, @case.Rank, i, analysis).Type))]);
        }
        return value is EvaluatedTypeUnion held && union.TypeCases[held.CaseIndex] is { } listed
            ? IntoTypeUnion(
                Part(held.Value, held.CaseTag, analysis.Instantiated(listed, source), analysis.Instantiated(listed, target)),
                target, held.CaseTag, frame, at)
            : throw Refuse(at, $"a conversion of {Kind(value)} between instances of a generic declaration");
    }

    /// <summary>Whether a conversion between two element types is written at all, without running it.</summary>
    private bool? ConvertContainerProbe(BoundType source, BoundType target, Frame frame, int depth, CoreNode at)
    {
        var analysis = frame.Analysis;
        if (ModuleAnalysis.SameType(source, target) || SameHostType(source, target))
            return true;
        if (analysis.UnionOfCase(source) is { } instance)
            return ConvertContainerProbe(instance, target, frame, depth, at);
        var sourceBase = Resolve(source, analysis)?.Base;
        var targetBase = Resolve(target, analysis)?.Base;
        if (sourceBase is not null && targetBase is not null && ConversionLattice.IsGenericInstancePair(sourceBase, targetBase, analysis))
            return null;
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase))
            return ConversionLattice.Spelled(source, target, analysis) is not null
                || TypeUnionAt(target, analysis) is not null && ConversionLattice.ElementCase(source, target, analysis) is not null
                || Resolve(source, analysis) is { AliasHops: > 0 } && sourceBase is not null
                    && ConversionLattice.Spelled(sourceBase, target, analysis) is { TargetLandings.Count: 0 }
                || ThroughAliasesProbe(Resolve(source, analysis), Resolve(target, analysis));
        return null;
    }

    private static bool ThroughAliasesProbe(ResolvedBoundType? source, ResolvedBoundType? target) =>
        source is not null && target is not null
        && source.AliasPath.Any(s => target.AliasPath.Any(t => ModuleAnalysis.SameType(s, t)));

    internal sealed class Box(object? value)
    {
        public object? Value { get; } = value;
    }

    private Box? ThroughAliases(object? value, ResolvedBoundType source, ResolvedBoundType target, Frame frame, CoreNode at)
    {
        for (var hops = 0; hops < source.AliasPath.Count; hops++)
        {
            for (var landing = 0; landing < target.AliasPath.Count; landing++)
            {
                if (!ModuleAnalysis.SameType(source.AliasPath[hops], target.AliasPath[landing]))
                    continue;
                var converted = UnwrapAlias(value, hops);
                for (var i = landing - 1; i >= 0; i--)
                    converted = CastToAlias(target.AliasPath[i], converted, frame, at);
                return new Box(converted);
            }
        }
        return null;
    }

    private static object? WidenedNumber(object? value, BoundType? source, BoundType? target, int landings, CoreNode at) =>
        landings == 0
        && source is { Identity: BoundTypeIdentity.BuiltIn { Name: var from }, TypeArguments.Count: 0 }
        && target is { Identity: BoundTypeIdentity.BuiltIn { Name: var to }, TypeArguments.Count: 0 }
        && HostNumber(from) != HostNumber(to) && ConversionLattice.IsNumeric(to)
            ? CastNumber(value, to, at)
            : value;

    private static bool SameHostType(BoundType source, BoundType target) =>
        source.Identity is BoundTypeIdentity.BuiltIn && target.Identity is BoundTypeIdentity.BuiltIn
        && HostSpelling(source) == HostSpelling(target);

    private static string HostSpelling(BoundType type) =>
        type.TypeArguments.Count == 0
            ? HostNumber(type.Name.Head)
            : $"{type.Name.Head}<{string.Join(",", type.TypeArguments.Select(HostSpelling))}>";

    private BoundType? TypeUnionAt(BoundType? target, ModuleAnalysis analysis)
    {
        if (target is null || Resolve(target, analysis)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { HasTypeCases: true })
            return null;
        return union;
    }
}
