using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Lowering.ConstructorPolicy;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the conversions, the landings and the built-in operations of the core IR.</summary>
internal sealed partial class ExpressionEmitSession
{
    private string ConversionValue(CoreConversion conversion)
    {
        if (conversion.Type is { } target && BranchesReach(conversion.Operand, target))
            return Value(conversion.Operand);
        if (conversion.Conversion is BoundConversionKind.Contents && conversion.Type is { } slot
            && ContainerLiteralAt(conversion.Operand, slot) is { } literal)
            return literal;
        if (conversion.Conversion is BoundConversionKind.Contents && conversion.Type is { } listSlot
            && BuiltAt(conversion.Operand, listSlot) is { } built)
            return built;
        return Converted(conversion.Operand, conversion.Operand.Type, conversion.Conversion, conversion.Type);
    }

    /// <summary>Whether every value a branching node gives is already of <paramref name="target"/>, so the conversion
    /// of the node as a whole is the conversion of each branch.</summary>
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

    /// <summary>A list or an option built in place at a slot of wider element types: built at the slot's element type
    /// directly.</summary>
    private string? ContainerLiteralAt(CoreExpr operand, BoundType slot) => operand switch
    {
        CoreListLiteral list when ListElementOf(slot) is not null && BuiltInNameOf(slot) == "List" =>
            ListValue(list with { Type = slot }),
        CoreSome some when BaseOf(slot) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } } =>
            SomeValue(some with { Type = slot }),
        _ => null,
    };

    /// <summary><paramref name="operand"/>, of <paramref name="from"/>, converted by <paramref name="kind"/> to
    /// <paramref name="to"/>.</summary>
    private string Converted(CoreExpr operand, BoundType? from, BoundConversionKind kind, BoundType? to)
    {
        switch (kind)
        {
            case BoundConversionKind.ToBase toBase:
                return UnwrapAlias(Value(operand), toBase.Hops);
            case BoundConversionKind.ToAlias toAlias:
                return ToAliasValue(operand, toAlias.Hops, to);
            case BoundConversionKind.Widen widen:
                return WidenedValue(operand, widen.To, to);
            case BoundConversionKind.ToTrait:
                return Value(operand);
            case BoundConversionKind.ToCase toCase:
                return ToCaseValue(operand, toCase);
            case BoundConversionKind.Contents:
                return ContentsValue(Value(operand), from, to);
            case BoundConversionKind.Path path:
                return PathValue(operand, from, path, to);
            default:
                return Value(operand);
        }
    }

    private string PathValue(CoreExpr operand, BoundType? from, BoundConversionKind.Path path, BoundType? to)
    {
        switch (path.First, path.Then)
        {
            case (BoundConversionKind.Widen widen, BoundConversionKind.ToAlias toAlias):
                return AliasedFrom(WidenedValue(operand, widen.To, BuiltIn(widen.To, operand)), toAlias.Hops, to);
            case (BoundConversionKind.Widen widen, BoundConversionKind.ToCase toCase):
                return TypeCaseHolding(toCase.Union, toCase.Case) is null
                    ? WidenedValue(operand, widen.To, BuiltIn(widen.To, operand))
                    : ToCaseValue(WidenedValue(operand, widen.To, BuiltIn(widen.To, operand)), toCase.Union, toCase.Case);
            case (BoundConversionKind.ToAlias toAlias, BoundConversionKind.ToCase toCase):
                var held = _typeAnalysis?.CaseTypeOf(BaseOf(toCase.Union) ?? toCase.Union, toCase.Case, _typeAnalysis.VariantInjectionScope());
                return TypeCaseHolding(toCase.Union, toCase.Case) is null
                    ? ToAliasValue(operand, toAlias.Hops, held)
                    : ToCaseValue(ToAliasValue(operand, toAlias.Hops, held), toCase.Union, toCase.Case);
            case (BoundConversionKind.ToTrait, BoundConversionKind.ToCase toCase):
                return ToCaseValue(operand, toCase);
            case (BoundConversionKind.ToBase toBase, var then):
                return Converted(new CoreConversion(operand.Origin, AliasPathAt(from, toBase.Hops), operand, toBase), AliasPathAt(from, toBase.Hops), then, to);
            default:
                return Converted(operand, from, path.Then, to);
        }
    }

    private BoundType? BuiltIn(string name, CoreExpr at) => _typeAnalysis?.BuiltInType(name, at.Origin.Location);

    private BoundType? AliasPathAt(BoundType? type, int hops) =>
        type is not null && _typeAnalysis?.ResolveBaseType(type) is { } resolved && hops < resolved.AliasPath.Count
            ? resolved.AliasPath[hops]
            : null;

    /// <summary>A number at a wider number type: a literal is written at that type, any other value converts.</summary>
    private string WidenedValue(CoreExpr operand, string to, BoundType? target)
    {
        if (LiteralDigits(operand) is { } digits && to is "Decimal" or "Rational")
            return NumberAt(to, digits);
        var value = Value(operand);
        var host = target is not null ? Spelled(BaseOf(target)!) : Common.MapType(to);
        if (operand.Type is { } own && SameHostTypes(own, target))
            return value;
        return $"(({host})({ScalarRead(operand.Type, value)}))";
    }

    private bool SameHostTypes(BoundType own, BoundType? target) =>
        target is not null && own.Identity is BoundTypeIdentity.BuiltIn && target.Identity is BoundTypeIdentity.BuiltIn
        && string.Equals(Spelled(own), Spelled(target), StringComparison.Ordinal);

    /// <summary>The exact decimal digits of a number literal, negated or not, a whole number written in hex included.</summary>
    private static string? LiteralDigits(CoreExpr value) => value switch
    {
        CoreLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte } literal => ExactDigits(literal.Value),
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: CoreLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal or LiteralKind.HexByte } literal } =>
            Negated(ExactDigits(literal.Value)),
        CoreConversion { Conversion: BoundConversionKind.Widen } conversion => LiteralDigits(conversion.Operand),
        _ => null,
    };

    private static string Negated(string digits) =>
        digits.StartsWith("-", StringComparison.Ordinal) ? digits.Substring(1) : "-" + digits;

    /// <summary>The decimal digits <paramref name="written"/> spells: a hex whole number in decimal, any other as written.</summary>
    private static string ExactDigits(string written) =>
        written.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? System.Numerics.BigInteger.Parse("0" + written.Substring(2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture).ToString(System.Globalization.CultureInfo.InvariantCulture)
            : written;

    /// <summary>A whole number at an <c>Integer</c>: <c>long.MinValue</c> for the one value C# cannot write as a negated
    /// literal, any other in decimal.</summary>
    private static string WholeAtInteger(string digits) =>
        digits == "-9223372036854775808" ? "long.MinValue"
        : digits.StartsWith("-", StringComparison.Ordinal) ? $"checked(-({EmitIntegerLiteral(digits.Substring(1))}))"
        : EmitIntegerLiteral(digits);

    /// <summary><paramref name="operand"/> wrapped in the <paramref name="hops"/> alias layers of
    /// <paramref name="alias"/>: a literal is written at the alias's base type first.</summary>
    private string ToAliasValue(CoreExpr operand, int hops, BoundType? alias)
    {
        var resolved = alias is null ? null : _typeAnalysis?.ResolveBaseType(alias);
        var baseType = resolved?.Base;
        string inner;
        if (operand is CoreLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } or CoreUnary { Operand: CoreLiteral }
            && BuiltInNameOf(baseType) is "Decimal" or "Rational" && LiteralDigits(operand) is { } digits)
            inner = NumberAt(BuiltInNameOf(baseType)!, digits);
        else if (operand is CoreLiteral { Kind: LiteralKind.String } text && BuiltInNameOf(baseType) is { } scalar and not "String"
                 && HostTypeMapping.EmitStringLiteralScalar(scalar, StringLiteral(text.Value)) is { } host)
            inner = host;
        else if (operand is CoreNone && baseType is not null)
            inner = NoneOf(baseType);
        else
            inner = Value(operand);
        return AliasedFrom(inner, hops, alias);
    }

    /// <summary><paramref name="value"/> cast up through the last <paramref name="hops"/> alias layers of
    /// <paramref name="alias"/>.</summary>
    private string AliasedFrom(string value, int hops, BoundType? alias)
    {
        if (alias is null || _typeAnalysis?.ResolveBaseType(alias) is not { } resolved)
            return value;
        var start = Math.Min(hops, resolved.AliasPath.Count - 1) - 1;
        for (var i = start; i >= 0; i--)
            value = $"({Spelled(resolved.AliasPath[i])})({value})";
        return value;
    }

    private string ToCaseValue(string value, BoundType union, string? caseName = null)
    {
        var resolved = BaseOf(union) ?? union;
        if (caseName is not null
            && resolved.Identity is BoundTypeIdentity.Declared declared
            && _typeAnalysis?.ResolvedDeclarationOf(resolved)?.Declaration is Syntax.Views.UnionDeclarationSyntax { Transitions: not null })
        {
            var inOwn = _transitionOwner is { } to
                && string.Equals(to.Name, declared.Name, StringComparison.Ordinal)
                && (to.Module is null || string.Equals(to.Module, declared.ModuleName, StringComparison.Ordinal));
            var safeCase = EmittedTypeNames.SafeCaseMethodSuffix(caseName);
            if (inOwn)
                return $"__New_{safeCase}({value})";
            if (_row is not null)
                return $"{Spelled(resolved)}.__VerifyCase_{safeCase}({EmittedTypeNames.VerificationContext}.RequireToken(), {value})";
        }
        return $"new {Spelled(resolved)}({value})";
    }

    /// <summary>Whether a value of <paramref name="type"/> already is a value of <paramref name="union"/>: the union
    /// itself or one of its variants.</summary>
    private bool IsValueOf(BoundType? type, BoundType union) =>
        type is not null && BaseOf(union) is { Identity: BoundTypeIdentity.Declared owner }
        && (type.Identity is BoundTypeIdentity.Case @case && @case.UnionName == owner.Name && @case.ModuleName == owner.ModuleName
            || BaseOf(type)?.Identity is BoundTypeIdentity.Declared same && same == owner);

    /// <summary>A value entering a case of a union: a type case wraps it, and a variant already is a value of its
    /// union.</summary>
    private string ToCaseValue(CoreExpr operand, BoundConversionKind.ToCase toCase) =>
        TypeCaseHolding(toCase.Union, toCase.Case) is null || IsValueOf(operand.Type, toCase.Union)
            ? Value(operand)
            : ToCaseValue(Value(operand), toCase.Union, toCase.Case);

    /// <summary>A stored container, rebuilt with each value it holds at the type the slot gives it.</summary>
    private string ContentsValue(string value, BoundType? from, BoundType? to) =>
        from is not null && to is not null && _typeAnalysis is { } analysis
            ? ConvertContainerValue(value, from, to, analysis, depth: 0) ?? value
            : value;

    /// <summary>A value entering the aliases of a landing: a failed check throws, or rejects through the caller when
    /// the caller's channels take the alias's kinds.</summary>
    private string LandingValue(CoreLanding landing)
    {
        if (landing.ContainerElements)
            return landing.Type is { } slot && BuiltAt(landing.Operand, slot) is { } built
                ? built
                : ContentsValue(Value(landing.Operand), landing.Operand.Type, landing.Type);
        if (landing.Operand is CoreConversion conversion
            && landing.Type is { } alias && _typeAnalysis?.ResolveBaseType(alias) is { } resolved
            && BelowAliasEntry(conversion.Operand, conversion.Operand.Type, conversion.Conversion, alias) is { } entry)
        {
            var value = entry.Value;
            var start = Math.Min(entry.Hops, resolved.AliasPath.Count - 1) - 1;
            for (var i = start; i >= 0; i--)
                value = landing.Failure == CoreCheckFailure.RejectsToCaller
                    ? LandAt(resolved.AliasPath[i], value)
                    : $"({Spelled(resolved.AliasPath[i])})({value})";
            return value;
        }
        return Value(landing.Operand);
    }

    /// <summary>The value a conversion that ends by entering <paramref name="alias"/> gives below the alias layers it
    /// enters, and how many layers that is: a number widened or an alias unwrapped first is converted up to those
    /// layers. Null when the conversion enters no alias.</summary>
    private (string Value, int Hops)? BelowAliasEntry(CoreExpr operand, BoundType? from, BoundConversionKind kind, BoundType alias)
    {
        switch (kind)
        {
            case BoundConversionKind.ToAlias toAlias:
                return (ToAliasValue(operand, 0, alias), toAlias.Hops);
            case BoundConversionKind.Path { Then: BoundConversionKind.ToAlias toAlias } path:
                return (Converted(operand, from, path.First, AliasPathAt(alias, toAlias.Hops)), toAlias.Hops);
            case BoundConversionKind.Path { Then: BoundConversionKind.Path then } path when StepTarget(from, path.First, operand) is { } step:
                return BelowAliasEntry(new CoreConversion(operand.Origin, step, operand, path.First), step, then, alias);
            // A stored container whose contents widen to the alias's base, such as a List<Integer> that lands in an
            // alias over List<Decimal>: the contents convert to the base, and the value enters every layer.
            case BoundConversionKind.Contents when _typeAnalysis?.ResolveBaseType(alias) is { AliasHops: > 0 and var hops }
                                                   && AliasPathAt(alias, hops) is { } @base:
                return (ConversionValue(new CoreConversion(operand.Origin, @base, operand, kind)), hops);
            default:
                return null;
        }
    }

    /// <summary>The type a value of <paramref name="from"/> has after the single step <paramref name="kind"/>, where
    /// the step names it.</summary>
    private BoundType? StepTarget(BoundType? from, BoundConversionKind kind, CoreExpr at) => kind switch
    {
        BoundConversionKind.ToBase toBase => AliasPathAt(from, toBase.Hops),
        BoundConversionKind.Widen widen => BuiltIn(widen.To, at),
        _ => null,
    };

    /// <summary>A built-in operation: a member of a built-in type, an operation of a collection, a temporal
    /// operation, or a built-in constructor.</summary>
    private string IntrinsicValue(CoreIntrinsicCall call)
    {
        if (call.Form == CoreCallForm.Direct)
            return IntrinsicConstructorValue(call);
        var receiver = call.Arguments[0];
        var arguments = call.Arguments.RemoveAt(0);
        var owner = BuiltInNameOf(call.Owner) ?? BuiltInNameOf(receiver.Type);
        if (owner is not null && TemporalMembers.Of(owner, call.Name) is { } temporal && temporal.Arity == arguments.Length)
        {
            var shaped = FormatTemporal(temporal.Shape, Value(receiver), arguments.Length == 1 ? ScalarValue(arguments[0]) : null);
            return call.Rejection is { Failure: CoreCheckFailure.None } ? $"({shaped}).Value" : shaped;
        }
        if (owner == "Bytes" && BytesMembers.Of(call.Name) is { } bytes && bytes.Arity == arguments.Length && call.Name != "Length")
            return FormatTemporal("({0})" + bytes.Call, Value(receiver), arguments.Length == 1 ? Value(arguments[0]) : null);
        switch (call.Name)
        {
            case "Length" when arguments.Length == 0:
                return EmitLength(Value(receiver), receiver.Type);
            case "Text" when arguments.Length == 0:
                return EmitTextProjection(Value(receiver), call.Owner ?? receiver.Type);
            case "Key" or "Value" when owner is Analysis.MapEntry.TypeName or "Option" && arguments.Length == 0:
                return $"{ReceiverValue(receiver)}.{call.Name}";
            // The value an alias holds, which a replacement whose reads share one span types at its base: the read
            // takes the receiver as it is, below the conversion to that base.
            case "Value" when arguments.Length == 0:
                return $"{ReceiverValue(receiver is CoreConversion { Conversion: BoundConversionKind.ToBase or BoundConversionKind.Contents } below ? below.Operand : receiver)}.Value";
        }
        var types = CoreIntrinsicTypes(call, receiver, arguments);
        // The receiver is written once: writing a value records its branch sites.
        var written = Value(receiver);
        var value = StaysBare(receiver) || IsHoisted(receiver) ? written : $"({written})";
        switch (call.Name)
        {
            case "toDecimalExact": return $"((global::Trulic.Runtime.Rational)({written})).ToDecimalExact()";
            case "toIntegerExact": return $"((global::Trulic.Runtime.Rational)({written})).ToIntegerExact()";
            case "mod": return $"{EmittedTypeNames.TrulicMath}.ModInteger({written}, {Value(arguments[0])})";
            case "rem": return $"{EmittedTypeNames.TrulicMath}.RemInteger({written}, {Value(arguments[0])})";
            case "Values" when owner == "Set": return $"{value}.Values";
            case "Entries": return $"{value}.Entries";
            case "IsAsciiDigit" or "IsAsciiLetter" or "IsAsciiLetterOrDigit" or "IsAsciiHexDigit":
                return $"{EmittedTypeNames.TrulicString}.{call.Name}({written})";
            case "indexOf" when owner == "String":
                return $"{EmittedTypeNames.TrulicString}.IndexOf({written}, {Value(arguments[0])})";
            case "startsWith": return $"{EmittedTypeNames.TrulicString}.StartsWith({written}, {Value(arguments[0])})";
            case "endsWith": return $"{EmittedTypeNames.TrulicString}.EndsWith({written}, {Value(arguments[0])})";
            case "slice": return $"{EmittedTypeNames.TrulicString}.Slice({written}, {Value(arguments[0])}, {Value(arguments[1])})";
            case "Trim": return $"{EmittedTypeNames.TrulicString}.Trim({written})";
            case "replace": return $"{EmittedTypeNames.TrulicString}.Replace({written}, {Value(arguments[0])}, {Value(arguments[1])})";
            case "equalsIgnoringCase": return $"{EmittedTypeNames.TrulicString}.EqualsIgnoringCase({written}, {Value(arguments[0])})";
            case "join": return $"{EmittedTypeNames.TrulicString}.Join({written}, {Value(arguments[0])})";
            case "FirstOrNone": return EmitOptionWrapped(value, "First", types.HostResultElement);
            case "LastOrNone": return EmitOptionWrapped(value, "Last", types.HostResultElement);
            case "Flatten":
                return types.ResultElement is { } flat
                    ? $"{EmittedTypeNames.TrulicList}.Flatten<{flat}>({written})"
                    : $"{EmittedTypeNames.TrulicList}.Flatten({written})";
            case "toLower" or "toUpper":
                return $"{EmittedTypeNames.TrulicCase}.{(call.Name == "toLower" ? "ToLower" : "ToUpper")}((string)({written}), {string.Join(", ", arguments.Select(Value))})";
            case "split":
                return $"{EmittedTypeNames.TrulicList}.From<string>(((string)({written})).Split({string.Join(", ", arguments.Select(Value))}))";
            case "contains" when owner == "String":
                return $"{value}.Contains({Value(arguments[0])})";
        }
        var lowering = MemberLowerings.FirstOrDefault(candidate => candidate.Suffix == "." + call.Name)
            ?? throw new InvalidOperationException($"the built-in `{call.Name}` of {owner ?? "an unknown type"} has no C# form");
        var obj = CallbackReceiver(lowering, value, types.Receiver);
        var typeArguments = lowering.HostMember is null ? "" : types.ArgumentsOf(lowering.HostMember, arguments.Length);
        var args = lowering is { Route: MemberLoweringRoute.Scalar, HostMember: ".Aggregate" }
            ? CoreAggregateArguments(arguments, types, call.Type)
            : string.Join(", ", arguments.Select(Value));
        switch (lowering.Route)
        {
            case MemberLoweringRoute.Native or MemberLoweringRoute.Scalar:
                return $"{obj}{lowering.HostMember}{typeArguments}({args})";
            case MemberLoweringRoute.Materialized:
            {
                var materialized = types.ResultElement is { } produced ? $"<{produced}>" : "";
                return $"{EmittedTypeNames.TrulicList}.From{materialized}({obj}{lowering.HostMember}{typeArguments}({args}))";
            }
            case MemberLoweringRoute.Sequence:
            {
                var sequence = types.Receiver is { Element: { } element, Text: false } ? $"<{element}>" : "";
                return string.IsNullOrEmpty(args)
                    ? $"{EmittedTypeNames.TrulicSequence}.{lowering.HostMember}{sequence}({obj})"
                    : $"{EmittedTypeNames.TrulicSequence}.{lowering.HostMember}{sequence}({obj}, {args})";
            }
            default:
                throw new InvalidOperationException($"the built-in `{call.Name}` has no C# form");
        }
    }

    /// <summary>The seed and the step of a <c>fold</c>, or the step of a <c>reduce</c>, as <c>Aggregate</c> takes
    /// them: the step's two parameters in one lambda.</summary>
    private string CoreAggregateArguments(ImmutableArray<CoreExpr> arguments, IntrinsicTypes types, BoundType? accumulator)
    {
        var parts = new List<string>();
        for (var i = 0; i < arguments.Length; i++)
        {
            if (i == 0 && arguments.Length == 2 && accumulator is not null)
            {
                parts.Add(FoldSeed(arguments[0], accumulator));
                continue;
            }
            parts.Add(Value(arguments[i]));
        }
        return string.Join(", ", parts);
    }

    /// <summary>The list an operation builds at the element type of <paramref name="slot"/>, entered into the aliases of
    /// the slot. Null when the operation does not build the list the slot holds.</summary>
    private string? BuiltAt(CoreExpr operand, BoundType slot) =>
        BuildsTheSlot(operand, slot) ? AliasedFrom(Value(operand), AliasHopsOf(slot), slot) : null;

    /// <summary>Whether <paramref name="operand"/> is an operation that already gives each element at the element type of
    /// <paramref name="slot"/>, by its callback, its repeated value or the list it adds to, so the list it builds is the
    /// slot's.</summary>
    private bool BuildsTheSlot(CoreExpr operand, BoundType slot) =>
        ListElementOf(slot) is { } element
        && (operand is CoreIntrinsicCall { Arguments: [.., var callback] } mapped
            && GivesEveryElement(mapped.Name, mapped.Arguments.Length - 2)
            && ConvertedResult(callback) is { } produced
            && ModuleAnalysis.SameType(element, produced)
            || operand is CoreIntrinsicCall repeat && RepeatedAt(repeat) is { } repeated && ModuleAnalysis.SameType(element, repeated)
            || operand is CoreIntrinsicCall { Name: "add", Owner: { } added } && ListElementOf(added) is { } held && ModuleAnalysis.SameType(element, held));

    /// <summary>The type a <c>List.Repeat</c> repeats its value at when the value converts to the slot it fills.</summary>
    private static BoundType? RepeatedAt(CoreIntrinsicCall call) =>
        call is { Form: CoreCallForm.Direct, Name: "List.Repeat", Arguments: [var repeated, _] } ? repeated.Type : null;

    /// <summary>The type a callback's result converts to, when its body converts the value it gives.</summary>
    private static BoundType? ConvertedResult(CoreExpr callback) => (callback as CoreLambda)?.ConvertedResult;

    /// <summary>The seed of a <c>fold</c>, at the fold's accumulator: a seed that already has its type stays as it is, a
    /// container converts to it, and a whole-number literal takes its host width.</summary>
    private string FoldSeed(CoreExpr seed, BoundType accumulator)
    {
        seed = AtAccumulator(seed, accumulator);
        if (seed is CoreConversion { Conversion: BoundConversionKind.Contents, Operand: { Type: { } own } operand })
            return BuiltAt(operand, accumulator)
                ?? ContainerLiteralAt(operand, accumulator)
                ?? ContentsValue(Value(operand), own, accumulator);
        if (seed is CoreLiteral { Kind: LiteralKind.Integer } or CoreUnary { Operand: CoreLiteral { Kind: LiteralKind.Integer } }
            && BuiltInNameOf(accumulator) is "Integer" or "Decimal" && BuiltInNameOf(seed.Type) is "Integer" or null)
            return $"({Common.MapType(BuiltInNameOf(accumulator)!)})({Value(seed)})";
        // A whole number converts to a Rational accumulator as it is.
        if (seed is CoreLiteral { Kind: LiteralKind.Integer, Value: var whole } && BuiltInNameOf(accumulator) == "Rational"
            && !whole.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return EmitIntegerLiteral(whole);
        return Value(seed);
    }

    /// <summary>A <c>fold</c> types its seed at a slot without aliases, so a value of the alias that the accumulator holds
    /// converts to its base there. This drops that conversion, and enters any other value of the base into the alias.</summary>
    private CoreExpr AtAccumulator(CoreExpr seed, BoundType accumulator)
    {
        switch (seed)
        {
            case CoreConversion { Operand: var operand }
                when AtAccumulator(operand, accumulator) is { Type: { } held } entered && ModuleAnalysis.SameType(held, accumulator):
                return entered;
            case CoreConditional conditional:
                return conditional with
                {
                    Type = accumulator,
                    Then = AtAccumulator(conditional.Then, accumulator),
                    Else = AtAccumulator(conditional.Else, accumulator),
                };
            case CoreDecision decision:
                return decision with
                {
                    Type = accumulator,
                    Branches = [.. decision.Branches.Select(branch => branch with { Body = AtAccumulator(branch.Body, accumulator) })],
                };
            case CoreBlock { Statements.Length: 0, Result: { } result } block:
                return block with { Type = accumulator, Result = AtAccumulator(result, accumulator) };
            case CoreSome some when BaseOf(accumulator) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }:
                return some with { Type = accumulator, Value = AtAccumulator(some.Value, payload) };
            case CoreListLiteral list when ListElementOf(accumulator) is { } element && BuiltInNameOf(accumulator) == "List":
                return list with { Type = accumulator, Elements = [.. list.Elements.Select(item => AtAccumulator(item, element))] };
        }
        if (seed.Type is not { } given || ModuleAnalysis.SameType(given, accumulator)) return seed;
        var path = _typeAnalysis?.ResolveBaseType(accumulator)?.AliasPath;
        for (var hops = 1; hops < path?.Count; hops++)
            if (ModuleAnalysis.SameType(path[hops], given))
                return new CoreConversion(seed.Origin, accumulator, seed, new BoundConversionKind.ToAlias(hops));
        return seed;
    }

    /// <summary>The C# types an operation of a collection names: its receiver's elements, its result, and the key a
    /// callback answers.</summary>
    private IntrinsicTypes CoreIntrinsicTypes(CoreIntrinsicCall call, CoreExpr receiver, ImmutableArray<CoreExpr> arguments)
    {
        var result = call.Type;
        // A callback that gives every element of the result, converted to the slot it fills, sets the element type.
        if (arguments.Length > 0 && GivesEveryElement(call.Name, arguments.Length - 1)
            && ConvertedResult(arguments[^1]) is { } produced
            && _typeAnalysis?.BuiltInType("List", [produced], call.Origin.Location) is { } list)
            result = list;
        var resultElement = result is not null
            && BaseOf(result) is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var element] }
            ? Common.ResolveType(element)
            : null;
        var selectorResult = arguments.Length > 0 && arguments[^1] is CoreLambda { ResultType: { } selected }
            ? Common.ResolveType(selected)
            : null;
        return new IntrinsicTypes(
            CollectionTypes.Of(this, receiver.Type),
            result is null ? null : Common.ResolveType(result),
            resultElement,
            selectorResult,
            result,
            call.Name == "zip" && arguments is [var right, _] && ListElementOf(right.Type) is { } other
                ? Common.ResolveType(other) : null);
    }

    /// <summary>A built-in constructor: a literal of a scalar type, or a constructor of a list, bytes, a zone or a
    /// calendar duration.</summary>
    private string IntrinsicConstructorValue(CoreIntrinsicCall call)
    {
        var dot = call.Name.IndexOf('.');
        if (dot > 0)
        {
            var head = call.Name.Substring(0, dot);
            var member = call.Name.Substring(dot + 1);
            if (IntrinsicConstructorTable.SignatureOf(head, member, call.Arguments.Length) is { } signature)
            {
                if (signature.Kind == IntrinsicConstructorKind.ListRepeat
                    && (RepeatedAt(call) ?? ListElementOf(call.Type)) is { } item)
                    return $"{EmittedTypeNames.TrulicList}.Repeat<{Spelled(item)}>({Value(call.Arguments[0])}, {Value(call.Arguments[1])})";
                return LowerIntrinsicConstructor(signature.Kind, [.. call.Arguments.Select(Value)]);
            }
        }
        if (call.Arguments is [CoreLiteral { Kind: LiteralKind.String } literal]
            && HostTypeMapping.EmitStringLiteralScalar(call.Name, StringLiteral(literal.Value)) is { } scalar)
            return scalar;
        throw new InvalidOperationException($"the built-in constructor `{call.Name}` has no C# form");
    }
}
