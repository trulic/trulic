using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a value of the core IR as a C# expression. Each node states what it does: a conversion, a landing
/// and a read of an option's value are nodes of their own, a member of a built-in type is a built-in operation, and a
/// call names its target. The body being written names each local through <see cref="CoreBody"/>.</summary>
internal sealed partial class ExpressionEmitSession
{
    private CoreEmitContext? _coreBody;

    /// <summary>The body whose locals the values written now read.</summary>
    internal CoreEmitContext? CoreBody => _coreBody;

    /// <summary>Writes the values of <paramref name="body"/> until the result is disposed.</summary>
    internal IDisposable InBody(CoreEmitContext body)
    {
        var outer = _coreBody;
        _coreBody = body;
        return new Restore(() => _coreBody = outer);
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>How a <see cref="CoreSelf"/> field is read: by the name of the parameter a check takes for it, or as a
    /// member of the value the context names.</summary>
    private Func<string, string>? _selfField;

    internal IDisposable ReadingSelf(Func<string, string> field)
    {
        var outer = _selfField;
        _selfField = field;
        return new Restore(() => _selfField = outer);
    }

    /// <summary>Whether a call of a function of the emitting module is written bare: the code is written in that
    /// module's functions class.</summary>
    private bool _inFunctionsClass;

    internal IDisposable InFunctionsClass(bool inside = true)
    {
        var outer = _inFunctionsClass;
        _inFunctionsClass = inside;
        return new Restore(() => _inFunctionsClass = outer);
    }

    /// <summary>The values a statement's prelude already wrote into temporaries, by node.</summary>
    private Dictionary<CoreExpr, string>? _coreHoisted;

    /// <summary>The C# name of <paramref name="local"/> in the body being written.</summary>
    private string NameOfLocal(CoreLocal local) =>
        _localOverrides is { } overrides && overrides.TryGetValue(local, out var mapped) ? mapped
        : _coreBody?.NameOf(local) ?? CSharpSpelling.EscapeCSharpIdentifier(local.SourceName);

    /// <summary><paramref name="value"/> as a C# expression.</summary>
    internal string Value(CoreExpr value)
    {
        if (_coreHoisted is { } hoisted && hoisted.TryGetValue(value, out var held))
            return held;
        return value switch
        {
            CoreLiteral literal => CoreLiteralValue(literal),
            CoreLocalRef local => NameOfLocal(local.Local),
            CoreSelf => "this",
            CoreCapabilityRef capability => CapabilityValue(capability.Name),
            CoreSymbolRef symbol => SymbolValue(symbol),
            CoreMember member => MemberValue(member),
            CoreIndex index => $"{ReceiverValue(index.Collection)}[{Value(index.Index)}]",
            CoreBinary binary => BinaryValue(binary),
            CoreUnary unary => UnaryValue(unary),
            CoreRounding rounding => RoundingValue(rounding),
            CoreConversion conversion => ConversionValue(conversion),
            CoreLanding landing => LandingValue(landing),
            CoreAliasCreate create => AliasCreateValue(create),
            CoreCall call => CallValue(call),
            CoreIndirectCall indirect => $"{ReceiverValue(indirect.Callee)}({string.Join(", ", indirect.Arguments.Select(Value))})",
            CoreIntrinsicCall intrinsic => IntrinsicValue(intrinsic),
            CoreTransitionCall transition => TransitionCallValue(transition),
            CoreCaseConstruct construct => CaseValue(construct),
            CoreRecord record => RecordValue(record),
            CoreRecordUpdate update => UpdateValue(update),
            CoreListUpdate update => $"{ReceiverValue(update.List)}.SetItem({Value(update.Index)}, {Value(update.Value)})",
            CoreMapUpdate update => $"{ReceiverValue(update.Map)}.Set({Value(update.Key)}, {Value(update.Value)})",
            CoreSetLiteral set => SetValue(set),
            CoreListLiteral list => ListValue(list),
            CoreMapLiteral map => MapValue(map),
            CoreSome some => SomeValue(some),
            CoreNone none => NoneValue(none),
            // A choice of small literals otherwise has type int in a C# comparison or negation.
            CoreConditional { Type.Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" } } conditional =>
                $"((long){ConditionalValue(conditional)})",
            CoreConditional conditional => ConditionalValue(conditional),
            CoreLambda lambda => LambdaValue(lambda),
            CoreBlock { Statements.Length: 0, Result: { } result } => Value(result),
            CoreDecision decision => DecisionValue(decision),
            CoreOptionValue option => OptionReadValue(option),
            CoreResultValue result => $"{ReceiverValue(result.Result)}.Value",
            CoreResultError error => $"{ReceiverValue(error.Result)}.Error",
            CoreRejectionKind kind => $"{ReceiverValue(kind.Rejection)}.Kind",
            CoreNarrowed narrowed => Value(narrowed.Value),
            CorePayload payload => PayloadValue(payload),
            CoreIt => _row?.Subject ?? throw new InvalidOperationException("`it` is read outside a verify row"),
            CoreUnresolved unresolved => throw new InvalidOperationException(
                $"the core IR at {unresolved.Origin.Location} has no form to write: {unresolved.Reason}"),
            _ => throw new InvalidOperationException($"a {value.GetType().Name} is no value the C# writer writes"),
        };
    }

    /// <summary><paramref name="value"/> where a member read or an index follows it: parenthesized unless it is a
    /// name, a read or a call.</summary>
    private string ReceiverValue(CoreExpr value)
    {
        var written = Value(value);
        return StaysBare(value) || IsHoisted(value) || IsName(written) ? written : $"({written})";
    }

    // C# reads `(g) with` as a cast to a type `g`.
    private static bool IsName(string written) =>
        (char.IsLetter(written[0]) || written[0] is '_' or '@') && written.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_');

    private bool IsHoisted(CoreExpr value) => _coreHoisted?.ContainsKey(value) == true;

    private static bool StaysBare(CoreExpr value) => value is CoreLocalRef or CoreSelf or CoreIt or CoreCapabilityRef or CoreSymbolRef
        or CoreMember or CoreIndex or CoreCall or CoreIndirectCall or CoreRecord or CoreRecordUpdate
        or CoreListLiteral or CoreSetLiteral or CoreSome or CoreNone or CoreCaseConstruct or CoreLiteral { Kind: not LiteralKind.Decimal }
        or CoreConversion { Conversion: BoundConversionKind.ToBase } or CoreOptionValue or CoreResultValue;

    private BoundType? BaseOf(BoundType? type) =>
        type is null ? null : _typeAnalysis?.ResolveBaseType(type)?.Base ?? type;

    private string? BuiltInNameOf(BoundType? type) =>
        BaseOf(type)?.Identity is BoundTypeIdentity.BuiltIn { Name: var name } ? name : null;

    private int AliasHopsOf(BoundType? type) =>
        type is null ? 0 : _typeAnalysis?.ResolveBaseType(type)?.AliasHops ?? 0;

    private string Spelled(BoundType type) => Common.SpellBoundType(type, BoundTypeNamespace);

    private string CoreLiteralValue(CoreLiteral literal)
    {
        var type = BuiltInNameOf(literal.Type);
        switch (literal.Kind)
        {
            case LiteralKind.String:
                return type is not null && type != "String"
                       && HostTypeMapping.EmitStringLiteralScalar(type, StringLiteral(literal.Value)) is { } scalar
                    ? scalar
                    : StringLiteral(literal.Value);
            case LiteralKind.Integer or LiteralKind.Decimal when type is "Rational" or "Decimal":
                return NumberAt(type, ExactDigits(literal.Value));
            case LiteralKind.Integer when !literal.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase):
                return EmitIntegerLiteral(literal.Value);
            case LiteralKind.Decimal:
                return $"global::Trulic.Runtime.Rational.ParseExact(\"{literal.Value}\")";
            case LiteralKind.Boolean:
                return literal.Value.ToLowerInvariant();
            case LiteralKind.None:
                return NoneOf(literal.Type);
            default:
                return literal.Value;
        }
    }

    private static string StringLiteral(string raw) => $"\"{CSharpSpelling.EscapeStringLiteral(raw)}\"";

    private static string NumberAt(string type, string digits) =>
        type == "Decimal"
            ? $"global::Trulic.Runtime.Rational.ParseExact(\"{digits}\").ToDecimalExact()"
            : $"global::Trulic.Runtime.Rational.ParseExact(\"{digits}\")";

    private string NoneOf(BoundType? type) => type is null ? "default" : $"default({Spelled(type)})";

    private static string CapabilityValue(string name) =>
        Analysis.Capabilities.Resolve(name) is { } capability
            ? CSharpSpelling.CapabilityReference(capability)
            : CSharpSpelling.EscapeCSharpIdentifier(name);

    private string SymbolValue(CoreSymbolRef symbol)
    {
        switch (symbol.Kind, symbol.Symbol)
        {
            case (CoreSymbolKind.EnumMember, BoundVariantSymbol variant):
                return $"{OwnerSpelling(variant.Owner ?? symbol.Type)}.{CSharpSpelling.EscapeCSharpIdentifier(variant.Name)}";
            case (CoreSymbolKind.Function or CoreSymbolKind.Constant, BoundDeclarationSymbol function):
                return FunctionTarget(function.Module, function.Name);
            case (CoreSymbolKind.Example, BoundExampleSymbol example):
                return ExampleCall(example.Owner, example.Name);
            case (CoreSymbolKind.Member, BoundMemberSymbol member) when member.ExampleOwner is { } exampleOwner:
                return ExampleCall(exampleOwner, member.Name);
            case (CoreSymbolKind.Member, BoundMemberSymbol member) when member.Owner is { } owner:
                return $"{OwnerSpelling(owner)}.{CSharpSpelling.EscapeCSharpIdentifier(member.Name)}";
            case (CoreSymbolKind.Intrinsic, _) when IntrinsicValueOf(symbol) is { } builtIn:
                return builtIn;
            case (CoreSymbolKind.TypeName, BoundDeclarationSymbol declaration):
                return Common.ResolveEmissionTypeName(declaration.Module, declaration.Name);
            default:
                return CSharpSpelling.EscapeCSharpIdentifier(symbol.Name);
        }
    }

    /// <summary>A built-in value written as a name, such as <c>Bytes.Empty</c> or <c>Zone.Utc</c>.</summary>
    private string? IntrinsicValueOf(CoreSymbolRef symbol)
    {
        var owner = BuiltInNameOf(symbol.Type);
        if (owner is null)
            return null;
        return IntrinsicConstructorTable.BuiltInValueDenotes(owner, symbol.Name) is { } denotes
            ? denotes == "Bytes" ? EmittedTypeNames.TrulicBytes + ".Empty" : $"{Common.MapType(owner)}.{symbol.Name}"
            : null;
    }

    /// <summary>The C# spelling of the type a case, an enum member or an example belongs to.</summary>
    private string OwnerSpelling(BoundType? owner)
    {
        if (owner is null)
            throw new InvalidOperationException("a declared member is read with no owner");
        // A kind of an alias's checks belongs to the alias.
        if (AliasHopsOf(owner) > 0 && BaseOf(owner)?.Identity is BoundTypeIdentity.BuiltIn)
            return Spelled(owner);
        var resolved = BaseOf(owner) ?? owner;
        if (resolved.Identity is BoundTypeIdentity.BuiltIn { Name: var builtIn } && resolved.TypeArguments.Count == 0)
            return MapVariantOwner(builtIn);
        if (resolved.TypeArguments.Count > 0)
            return Spelled(resolved);
        return resolved.Identity is BoundTypeIdentity.Declared declared
            ? Common.ResolveEmissionTypeName(declared.ModuleName, DeclaredName(resolved, declared.Name))
            : Common.ResolveType(resolved);
    }

    /// <summary>Calls the verification-only example factory in the owner module's manifest (#1762).</summary>
    private string ExampleCall(BoundType? owner, string exampleName)
    {
        var resolved = BaseOf(owner) ?? owner;
        if (resolved?.Identity is not BoundTypeIdentity.Declared declared)
            throw new InvalidOperationException($"example '{exampleName}' has no declared owner");
        var ns = _boundTypeNamespaces is not null && _boundTypeNamespaces.TryGetValue(declared.ModuleName, out var found)
            ? found
            : declared.ModuleName;
        var manifest = $"global::{ns}.{EmittedTypeNames.ManifestSubNamespace}.{EmittedTypeNames.ManifestClass}";
        return $"{manifest}.{EmittedTypeNames.ExampleMethod(declared.Name, exampleName)}({EmittedTypeNames.VerificationContext}.RequireToken())";
    }

    private string DeclaredName(BoundType type, string name) =>
        _typeAnalysis?.DeclarationOf(type)?.Kind == TypeDeclarationKind.Trait ? EmittedTypeNames.ForTrait(name) : name;

    private string MemberValue(CoreMember member)
    {
        if (member.Object is CoreSelf && _selfField is { } field)
            return field(member.Member);
        if (member.Member == "Text" && Analysis.IntrinsicMemberCalls.UniversalProjection(member.Member)
            && member.Object.Type is { } owner && _typeAnalysis?.DeclaresMember(owner, member.Member) != true)
            return EmitTextProjection(Value(member.Object), owner);
        return $"{ReceiverValue(member.Object)}.{CSharpSpelling.EscapeCSharpIdentifier(member.Member)}";
    }

    private string PayloadValue(CorePayload payload) =>
        payload.Field is { } field
            ? $"{ReceiverValue(payload.Value)}.{CSharpSpelling.EscapeCSharpIdentifier(field)}"
            : throw new InvalidOperationException($"the payload at {payload.Origin.Location} names no field");

    private string OptionReadValue(CoreOptionValue option)
    {
        var read = ReceiverValue(option.Option);
        return $"{read}.Value";
    }

    private string BinaryValue(CoreBinary binary)
    {
        var op = binary.Operator switch
        {
            CoreBinaryOperator.Add => "+",
            CoreBinaryOperator.Subtract => "-",
            CoreBinaryOperator.Multiply => "*",
            CoreBinaryOperator.Divide => "/",
            CoreBinaryOperator.Equal => "==",
            CoreBinaryOperator.NotEqual => "!=",
            CoreBinaryOperator.Less => "<",
            CoreBinaryOperator.LessOrEqual => "<=",
            CoreBinaryOperator.Greater => ">",
            CoreBinaryOperator.GreaterOrEqual => ">=",
            CoreBinaryOperator.And => "&&",
            _ => "||",
        };
        switch (binary.Operator)
        {
            case CoreBinaryOperator.And or CoreBinaryOperator.Or:
                return $"({Value(binary.Left)} {op} {Value(binary.Right)})";
            case CoreBinaryOperator.Equal or CoreBinaryOperator.NotEqual:
            {
                var type = EqualityTypeOf(binary.Left, binary.Right);
                var lhs = EqualityOperand(binary.Left, type);
                var rhs = EqualityOperand(binary.Right, type);
                // Roslyn warns on self-comparisons and on code made unreachable by a constant condition.
                if (type is not null && (type.Identity is BoundTypeIdentity.BuiltIn scalar && ScalarMemberPatterns.IsScalar(scalar.Name)
                    || _typeAnalysis?.DeclarationOf(type)?.Kind == TypeDeclarationKind.Enum)
                    && lhs != rhs && !(MayBeConstant(binary.Left) && MayBeConstant(binary.Right)))
                    return $"({lhs} {op} {rhs})";
                var argument = type is null ? "" : $"<{Common.ResolveType(type)}>";
                var same = $"{CommonEmitter.RuntimeEquality}.AreEqual{argument}({lhs}, {rhs})";
                return binary.Operator == CoreBinaryOperator.Equal ? $"({same})" : $"(!{same})";
            }
        }
        var left = binary.Left;
        var right = binary.Right;
        var leftBase = BuiltInNameOf(left.Type);
        var rightBase = BuiltInNameOf(right.Type);
        if (binary.Operator is CoreBinaryOperator.Less or CoreBinaryOperator.LessOrEqual or CoreBinaryOperator.Greater
            or CoreBinaryOperator.GreaterOrEqual)
        {
            if (OptionOrderingValue(binary, op) is { } ordering)
                return ordering;
            if (leftBase == "String" && rightBase == "String")
                return $"({CSharpSpelling.OrderingCall(null, ScalarValue(left), ScalarValue(right))} {op} 0)";
            if (leftBase is not null && rightBase is not null && leftBase != rightBase
                && ConversionLattice.IsNumeric(leftBase) && ConversionLattice.IsNumeric(rightBase)
                && ConversionLattice.NumericJoin(leftBase, rightBase) is { } common)
            {
                var host = Common.MapType(common);
                return $"((({host})({ScalarValue(left)})) {op} (({host})({ScalarValue(right)})))";
            }
            return $"({ScalarValue(left)} {op} {ScalarValue(right)})";
        }
        if (binary.Operator == CoreBinaryOperator.Multiply && (leftBase == "Duration" || rightBase == "Duration"))
            return leftBase == "Duration"
                ? $"{EmittedFrameworkTypeNames.TimeSpan}.FromTicks(checked(({ScalarValue(left)}).Ticks * ({ScalarValue(right)})))"
                : $"{EmittedFrameworkTypeNames.TimeSpan}.FromTicks(checked(({ScalarValue(left)}) * ({ScalarValue(right)}).Ticks))";
        var resultBase = BuiltInNameOf(binary.Type);
        if (binary.Operator == CoreBinaryOperator.Divide || resultBase == "Rational" || binary.Mode == CoreNumericMode.Rational)
            return $"(((global::Trulic.Runtime.Rational)({ScalarValue(left)})) {op} ((global::Trulic.Runtime.Rational)({ScalarValue(right)})))";
        if (resultBase == "Integer")
        {
            var method = Analysis.ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.IntegerMethod(op);
            return $"{EmittedTypeNames.TrulicMath}.{method}({ScalarValue(left)}, {ScalarValue(right)})";
        }
        return $"checked({ScalarValue(left)} {op} {ScalarValue(right)})";
    }

    private static bool MayBeConstant(CoreExpr operand) => operand switch
    {
        CoreLiteral or CoreSymbolRef { Kind: CoreSymbolKind.EnumMember } => true,
        CoreUnary unary => MayBeConstant(unary.Operand),
        CoreConversion conversion => MayBeConstant(conversion.Operand),
        CoreBinary binary => MayBeConstant(binary.Left) && MayBeConstant(binary.Right),
        CoreConditional conditional => MayBeConstant(conditional.Condition) && MayBeConstant(conditional.Then) && MayBeConstant(conditional.Else),
        _ => false,
    };

    /// <summary>An operand of an operator, read below the alias layers of a scalar type.</summary>
    private string ScalarValue(CoreExpr operand) => ScalarRead(operand.Type, Value(operand));

    private string? OptionOrderingValue(CoreBinary binary, string op)
    {
        if (_typeAnalysis is not { } analysis)
            return null;
        var type = binary.Left.Type ?? binary.Right.Type;
        if (BaseOf(type) is not { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } } option)
            return null;
        string Operand(CoreExpr node) => UnwrapAlias(Value(node), AliasHopsOf(node.Type));
        var call = CSharpSpelling.OrderingCall(Spelled(option), Operand(binary.Left), Operand(binary.Right));
        return $"({call} {op} 0)";
    }

    /// <summary>The type both sides of an equality compare as. A value a pattern narrowed to a case compares
    /// as its union, the type of the case's constructor.</summary>
    private BoundType? EqualityTypeOf(CoreExpr left, CoreExpr right)
    {
        var l = AsUnion(left.Type);
        var r = AsUnion(right.Type);
        if (l is null || r is null)
            return l ?? r;
        if (ModuleAnalysis.SameType(l, r))
            return l;
        if (_typeAnalysis is not { } analysis)
            return l;
        if (ConversionLattice.ComparisonJoin(l, r, analysis) is { } joined)
            return joined;
        return analysis.ResolveBaseType(l)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var ln } } lb
            && analysis.ResolveBaseType(r)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var rn } } rb
            && ConversionLattice.NumericJoin(ln, rn) is { } numeric
                ? numeric == ln ? lb : rb
                : l;
    }

    private BoundType? AsUnion(BoundType? type) =>
        type is null ? null : _typeAnalysis?.AtItsUnion(type) ?? type;

    private string EqualityOperand(CoreExpr side, BoundType? type)
    {
        var written = Value(side);
        if (type is null || side.Type is not { } own || ModuleAnalysis.SameType(own, type) || _typeAnalysis is not { } analysis)
            return written;
        if (type.Identity is BoundTypeIdentity.BuiltIn { Name: var numeric } && type.TypeArguments.Count == 0
            && ConversionLattice.IsNumeric(numeric))
            return $"(({Common.ResolveType(type)})({ScalarRead(own, written)}))";
        return ConvertContainerValue(written, own, type, analysis, depth: 0) ?? written;
    }

    private string UnaryValue(CoreUnary unary)
    {
        if (unary.Operator == CoreUnaryOperator.Not)
            return $"!({Value(unary.Operand)})";
        if (LiteralDigits(unary) is { } digits)
        {
            var exact = BuiltInNameOf(unary.Type);
            var operandType = BuiltInNameOf(unary.Operand.Type);
            return exact is "Decimal" or "Rational" ? NumberAt(exact, digits)
                : operandType is "Decimal" or "Rational" ? $"-({NumberAt(operandType, Negated(digits))})"
                : WholeAtInteger(digits);
        }
        var operand = ScalarValue(unary.Operand);
        return BuiltInNameOf(unary.Type) == "Rational"
            ? $"-((global::Trulic.Runtime.Rational)({operand}))"
            : $"checked(-({operand}))";
    }

    private string RoundingValue(CoreRounding rounding)
    {
        var mode = $"{EmittedTypeNames.TrulicRounding}.{rounding.Mode}";
        var value = $"((global::Trulic.Runtime.Rational)({ScalarValue(rounding.Operand)}))";
        return rounding.Increment is { } increment
            ? $"{value}.Round(((global::Trulic.Runtime.Rational)({Value(increment)})), {mode})"
            : $"{EmittedTypeNames.TrulicMath}.Round({value}, {rounding.DecimalPlaces}, {mode})";
    }

    private string SetValue(CoreSetLiteral set)
    {
        var element = set.Type!.TypeArguments[0];
        var elements = string.Join(", ", set.Elements.Select(item => ElementAt(item, element)));
        return $"{EmittedTypeNames.TrulicSet}.Of<{Common.ResolveType(element)}>({elements})";
    }

    private string ListValue(CoreListLiteral list)
    {
        var built = BuiltInNameOf(list.Type) == "Bytes" ? BytesOf(list) : ListOf(list);
        return list.Type is { } type && _typeAnalysis?.ResolveBaseType(type) is { AliasHops: > 0 } resolved
            ? LandUpThePath(built, resolved)
            : built;
    }

    private string BytesOf(CoreListLiteral list) =>
        $"{EmittedTypeNames.TrulicBytes}.From(new byte[] {{ {string.Join(", ", list.Elements.Select(item => item is CoreBinary or CoreUnary { Operand: not CoreLiteral } ? $"checked((byte)({Value(item)}))" : Value(item)))} }})";

    private string ListOf(CoreListLiteral list)
    {
        var element = ListElementOf(list.Type);
        var elements = string.Join(", ", list.Elements.Select(item => ElementAt(item, element)));
        return element is null
            ? $"{EmittedTypeNames.TrulicList}.Of({elements})"
            : $"{EmittedTypeNames.TrulicList}.Of<{Common.ResolveType(element)}>({elements})";
    }

    /// <summary>An element of a list or an option built in place, at the element type of the container: a value of
    /// another type, which no conversion of its own takes there, converts as a container's contents do.</summary>
    private string ElementAt(CoreExpr item, BoundType? element)
    {
        if (element is not null && item is CoreConversion { Conversion: BoundConversionKind.Widen, Operand: { Type: { } from } operand }
            && LiteralDigits(operand) is null
            && NumericPayloadConversion(string.Empty, from, element) is not null)
            return NumericPayloadConversion(Value(operand), from, element)!;
        if (element is null || item.Type is not { } own || ModuleAnalysis.SameType(own, element) || _typeAnalysis is not { } analysis
            || item is CoreConversion or CoreLanding || Stripped(item) is CoreNone)
            return Value(item);
        if (LiteralDigits(item) is { } digits && BuiltInNameOf(element) is { } exact && exact is "Decimal" or "Rational")
            return NumberAt(exact, digits);
        if (ContainerLiteralAt(item, element) is { } nested)
            return nested;
        var written = Value(item);
        return NumericPayloadConversion(written, own, element)
            ?? ConvertContainerValue(written, own, element, analysis, depth: 0) ?? written;
    }

    private string MapValue(CoreMapLiteral map)
    {
        var built = new System.Text.StringBuilder($"new {(map.Type is { } type ? Spelled(BaseOf(type)!) : EmittedTypeNames.TrulicMap)}()");
        foreach (var entry in map.Entries)
            built.Append($".Set({Value(entry.Key)}, {Value(entry.Value)})");
        return built.ToString();
    }

    private string SomeValue(CoreSome some)
    {
        var element = some.Type is { } type && BaseOf(type) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            ? payload
            : some.Value.Type;
        var written = element is null
            ? $"{EmittedTypeNames.Option}.Some({Value(some.Value)})"
            : $"{EmittedTypeNames.Option}.Some<{Spelled(element)}>({ElementAt(some.Value, element)})";
        return some.Type is { } option && _typeAnalysis?.ResolveBaseType(option) is { AliasHops: > 0 } resolved
            ? LandUpThePath(written, resolved)
            : written;
    }

    private string NoneValue(CoreNone none) => NoneOf(none.Type);

    /// <summary>A value a branch gives, at the type the branching node joins its branches at.</summary>
    private string BranchAt(CoreExpr value, BoundType? join)
    {
        var written = Value(value);
        var given = value;
        while (given is CoreBlock { Statements.Length: 0, Result: { } result })
            given = result;
        if (join is null || given.Type is not { } own || ModuleAnalysis.SameType(own, join) || _typeAnalysis is not { } analysis
            || given is CoreConversion or CoreLanding or CoreBlock
            || Stripped(given) is CoreNone or CoreLiteral { Kind: LiteralKind.None })
            return written;
        return ConvertContainerValue(written, own, join, analysis, depth: 0) ?? written;
    }

    private string ConditionalValue(CoreConditional conditional)
    {
        if (!_emitBranchTracking)
            return $"({Value(conditional.Condition)} ? {BranchAt(conditional.Then, conditional.Type)} : {BranchAt(conditional.Else, conditional.Type)})";
        var branchId = NextBranchId();
        Branches.Record(new EmittedBranchSite(branchId, BranchSiteKind.If, conditional.DecisionLocation,
        [
            new BranchOutcome(1, conditional.Then.Origin.Location, conditional.Then.Origin.End),
            new BranchOutcome(0, conditional.Else.Origin.Location, conditional.Else.Origin.End),
        ]));
        var condition = CoreCondition(conditional.Condition);
        var then = RecordedOutcome(branchId, 1, conditional.Then, value => BranchAt(value, conditional.Type));
        var otherwise = RecordedOutcome(branchId, 0, conditional.Else, value => BranchAt(value, conditional.Type));
        return $"({condition} ? {then} : {otherwise})";
    }

    /// <summary><paramref name="value"/>, recording that the branch <paramref name="outcome"/> of
    /// <paramref name="branchId"/> was taken when branch tracking is on.</summary>
    private string RecordedOutcome(int branchId, int outcome, CoreExpr value, Func<CoreExpr, string>? write = null) =>
        RecordedOutcomeTaken(branchId, outcome, (write ?? Value)(value));

    private string LambdaValue(CoreLambda lambda)
    {
        _lambdaDepth++;
        try
        {
            // C# types every parameter of a lambda or none of them.
            var typed = lambda.Parameters.All(parameter => parameter.Type is not null);
            var parameters = string.Join(", ", lambda.Parameters.Select(parameter => typed
                ? $"{Common.ResolveType(parameter.Type!)} {NameOfLocal(parameter)}"
                : NameOfLocal(parameter)));
            return $"({parameters}) => {(lambda.BlockBody ? LambdaBlock(lambda) : Value(lambda.Body))}";
        }
        finally
        {
            _lambdaDepth--;
        }
    }

    /// <summary>The statement block of a lambda written <c>x =&gt; { … }</c>. Its <c>return</c> gives the lambda's value,
    /// so it builds no result of the function and records no exit of it.</summary>
    private string LambdaBlock(CoreLambda lambda)
    {
        var body = _coreBody ?? throw new InvalidOperationException("a lambda block outside a body");
        var writer = new IndentedCodeWriter(body.Writer.Level + 1);
        var returnType = lambda.ResultType is { } result ? Common.ResolveType(result) : null;
        var (exit, intents) = (_returnExitOpen, _intentsBagInScope);
        _returnExitOpen = null;
        _intentsBagInScope = false;
        try
        {
            WriteCoreBlock(body.ForLambdaBlock(writer), (CoreBlock)lambda.Body,
                new StatementFrame(returnType, errorType: null, rejectingFunctions: null));
        }
        finally
        {
            (_returnExitOpen, _intentsBagInScope) = (exit, intents);
        }
        return "{" + Environment.NewLine + writer + body.Writer.CurrentIndent + "}";
    }

    private string TransitionCallValue(CoreTransitionCall call) =>
        $"{TransitionsClassOf(call)}.{call.Name}({string.Join(", ", call.Arguments.Select(Value))})";

    /// <summary>The class that holds the transition <paramref name="call"/> names, spelled so that no member in scope hides it.</summary>
    internal string TransitionsClassOf(CoreTransitionCall call) =>
        call.Owner is { } owner && BaseOf(owner)?.Identity is BoundTypeIdentity.Declared declared
            ? Common.ResolveDeclaredTypeName(declared.ModuleName, EmittedTypeNames.ForTransitions(declared.Name))
            : throw new InvalidOperationException($"the transition `{call.Name}` names no owner");

    /// <summary>A case of a union or an error, built from its payload in declaration order.</summary>
    private string CaseValue(CoreCaseConstruct construct)
    {
        var owner = construct.Owner ?? construct.Type;
        var resolvedOwner = owner is null ? null : BaseOf(owner) ?? owner;
        var ownerUnion = resolvedOwner is null ? null : _typeAnalysis?.ResolvedDeclarationOf(resolvedOwner)?.Declaration as Syntax.Views.UnionDeclarationSyntax;
        var isGovernedUnion = ownerUnion?.Transitions is not null;

        if (isGovernedUnion && resolvedOwner?.Identity is BoundTypeIdentity.Declared declaredUnion)
        {
            var inOwnTransitions = _transitionOwner is { } to
                && string.Equals(to.Name, declaredUnion.Name, StringComparison.Ordinal)
                && (to.Module is null || string.Equals(to.Module, declaredUnion.ModuleName, StringComparison.Ordinal));
            var instance = construct.Type is { TypeArguments.Count: > 0 } typed && owner is not null
                && typed.Identity == resolvedOwner.Identity
                    ? BaseOf(typed) ?? typed
                    : owner;
            var isTypeCase = owner is not null && TypeCaseHolding(owner, construct.Case) is not null;
            var payloadArgs = isTypeCase
                ? construct.Payload.Select(field => Value(field.Value)).ToList()
                : PayloadArguments(owner, construct);
            var safeCase = EmittedTypeNames.SafeCaseMethodSuffix(construct.Case);
            if (inOwnTransitions)
                return $"__New_{safeCase}({string.Join(", ", payloadArgs)})";
            if (_row is not null)
            {
                var verifyArgs = payloadArgs.Count == 0
                    ? $"{EmittedTypeNames.VerificationContext}.RequireToken()"
                    : $"{EmittedTypeNames.VerificationContext}.RequireToken(), {string.Join(", ", payloadArgs)}";
                return $"{OwnerSpelling(instance)}.__VerifyCase_{safeCase}({verifyArgs})";
            }
        }

        if (owner is not null && TypeCaseHolding(owner, construct.Case) is { } union)
            return $"new {Spelled(union)}({string.Join(", ", construct.Payload.Select(field => Value(field.Value)))})";
        var defaultInstance = construct.Type is { TypeArguments.Count: > 0 } defaultTyped && owner is not null
            && defaultTyped.Identity == (BaseOf(owner) ?? owner).Identity
                ? BaseOf(defaultTyped) ?? defaultTyped
                : owner;
        var spelled = $"{OwnerSpelling(defaultInstance)}.{CSharpSpelling.EscapeCSharpIdentifier(construct.Case)}";
        if (construct.Payload.Length == 0 && !CaseTakesPayload(owner, construct.Case))
            return spelled;
        return $"{spelled}({string.Join(", ", PayloadArguments(owner, construct))})";
    }

    /// <summary>The union whose type case <paramref name="caseName"/> is, when the case wraps a type of its own.</summary>
    private BoundType? TypeCaseHolding(BoundType owner, string caseName)
    {
        if (_typeAnalysis is not { } analysis || analysis.ResolveBaseType(owner)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { } domain
            || domain.TypeCaseOf(caseName) is null)
            return null;
        return union;
    }

    private bool CaseTakesPayload(BoundType? owner, string caseName) =>
        owner is not null && _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(owner)?.Base is { } union
        && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.PayloadOf(caseName) is { Count: > 0 };

    /// <summary>The arguments of a case's factory for the payload of <paramref name="construct"/>. A payload written by
    /// name out of the declared order passes each value by its parameter name, so C# evaluates the values in the
    /// order the source writes them (ADR-0072).</summary>
    private List<string> PayloadArguments(BoundType? owner, CoreCaseConstruct construct)
    {
        if (construct.Payload.All(field => field.Field is null) || owner is null || _typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(owner)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.PayloadOf(construct.Case) is not { } declared)
            return construct.Payload.Select(field => Value(field.Value)).ToList();
        var byName = construct.Payload.Where(field => field.Field is not null).ToDictionary(field => field.Field!, StringComparer.Ordinal);
        foreach (var field in declared)
        {
            if (!byName.ContainsKey(field.Name))
                throw new InvalidOperationException($"the case `{construct.Case}` is built without `{field.Name}`");
        }
        if (declared.Select(field => field.Name).SequenceEqual(construct.Payload.Select(field => field.Field!), StringComparer.Ordinal))
            return construct.Payload.Select(field => Value(field.Value)).ToList();
        return construct.Payload
            .Select(field => $"{CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(field.Field!))}: {Value(field.Value)}")
            .ToList();
    }

    /// <summary>A shape or an entity, built through its constructor (unconstrained records), through
    /// <c>__Checked</c>/<c>__Land</c> (checked records, #1764), or through <c>Create</c>/<c>__CreateInitialChecked</c>/
    /// <c>__VerifyNew</c> (governed records, #1765).</summary>
    private string RecordValue(CoreRecord record)
    {
        if (record.Type is not { } type)
            throw new InvalidOperationException($"the record at {record.Origin.Location} has no type");
        var resolved = BaseOf(type) ?? type;
        var typeName = Spelled(resolved);
        var ctorType = record.Type.TypeArguments.Count > 0 || IsLocalSpelling(resolved)
            ? Common.ResolveType(resolved)
            : typeName;
        var (isClosedClass, isGoverned, decl) = RecordGovernanceOf(resolved);
        var assignments = record.Fields.Select(field => $"{CSharpSpelling.EscapeCSharpIdentifier(field.Field!)}: {Value(field.Value)}").ToList();

        string built;
        if (!isClosedClass)
        {
            if (record.Recheck.Failure == CoreCheckFailure.RejectsToCaller && _lambdaDepth == 0
                && AcceptedRecordPatterns(resolved) is { Count: > 0 } accepted)
            {
                assignments.Add($"__accepts: static (object __k) => __k is {string.Join(" or ", accepted)}");
                return $"{typeName}.__Land({string.Join(", ", assignments)})";
            }
            built = $"new {ctorType}({string.Join(", ", assignments)})";
        }
        else if (isGoverned)
        {
            if (_row is not null)
            {
                var verifyArgs = assignments.Count == 0
                    ? $"{EmittedTypeNames.VerificationContext}.RequireToken()"
                    : $"{EmittedTypeNames.VerificationContext}.RequireToken(), {string.Join(", ", assignments)}";
                built = $"{ctorType}.__VerifyNew({verifyArgs})";
            }
            else
            {
                var targetField = decl?.Transitions is { WholeRecord: false, InitRecord: null, InitState: not null, TargetField: { } tf }
                    ? tf
                    : null;
                var nonTarget = targetField is null
                    ? assignments
                    : record.Fields
                        .Where(f => !string.Equals(f.Field, targetField, StringComparison.Ordinal))
                        .Select(f => $"{CSharpSpelling.EscapeCSharpIdentifier(f.Field!)}: {Value(f.Value)}")
                        .ToList();
                var hasChecks = decl?.Checks.Count > 0;
                if (!hasChecks)
                {
                    built = $"{ctorType}.Create({string.Join(", ", nonTarget)})";
                }
                else if (record.Recheck.Failure == CoreCheckFailure.RejectsToCaller && _lambdaDepth == 0
                    && AcceptedRecordPatterns(resolved) is { Count: > 0 } accepted)
                {
                    nonTarget.Add($"__accepts: static (object __k) => __k is {string.Join(" or ", accepted)}");
                    return $"{ctorType}.__LandInitial({string.Join(", ", nonTarget)})";
                }
                else
                {
                    built = $"{ctorType}.__CreateInitialChecked({string.Join(", ", nonTarget)})";
                }
            }
        }
        else
        {
            // Tier 2: checked non-governed record.
            if (record.Recheck.Failure == CoreCheckFailure.RejectsToCaller && _lambdaDepth == 0
                && AcceptedRecordPatterns(resolved) is { Count: > 0 } accepted)
            {
                assignments.Add($"__accepts: static (object __k) => __k is {string.Join(" or ", accepted)}");
                return $"{ctorType}.__Land({string.Join(", ", assignments)})";
            }
            built = $"{ctorType}.__Checked({string.Join(", ", assignments)})";
        }

        return _typeAnalysis?.ResolveBaseType(type) is { AliasHops: > 0 } aliased ? LandUpThePath(built, aliased) : built;
    }

    private bool IsLocalSpelling(BoundType type) =>
        type.Identity is BoundTypeIdentity.Declared declared
        && string.Equals(declared.ModuleName, _typeAnalysis?.Module.Name, StringComparison.Ordinal);

    /// <summary>A call of a declared function, with the capabilities it takes after its arguments.</summary>
    private List<string> CallArguments(CoreCall call, int count)
    {
        var arguments = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var label = !call.Inputs.IsEmpty && call.Inputs[i].Label is { } name
                ? CSharpSpelling.EscapeCSharpIdentifier(name) + ": " : "";
            arguments.Add(label + Value(call.Arguments[call.SlotAt(i)]));
        }
        return arguments;
    }

    private string CallValue(CoreCall call)
    {
        if (call.Target is not { } target)
            throw new InvalidOperationException($"the call of `{call.Name}` names no function");
        if (_row is not null)
            return RowCallValue(call, target);
        var function = FunctionOf(target);
        var arguments = CallArguments(call, call.Arguments.Length);
        if (call.Callee is { Capabilities.Length: > 0 } callee)
            foreach (var capability in callee.Capabilities)
            {
                var value = CSharpSpelling.CapabilityReference(Analysis.Capabilities.Resolve(capability) ?? capability);
                arguments.Add(call.Inputs.IsEmpty ? value : $"{CSharpSpelling.ToCamelCase(capability)}: {value}");
            }
        var name = function is not null
            && !_session.IsExternalModule(target.Module)
            && WrapEntry(_typeAnalysis!.ParameterTypesOf(function), function.Capabilities)
            ? EntryBodyName(target.Name)
            : target.Name;
        return $"{FunctionTarget(target.Module, name)}({string.Join(", ", arguments)})";
    }

    /// <summary>The C# spelling of the function <paramref name="name"/> of <paramref name="module"/>: bare inside
    /// its own module's functions class, else through that class.</summary>
    private string FunctionTarget(string module, string name)
    {
        var escaped = CSharpSpelling.EscapeCSharpIdentifier(name);
        return _inFunctionsClass && string.Equals(module, _emittingModuleName ?? _typeAnalysis?.Module.Name, StringComparison.Ordinal)
            ? escaped
            : $"{FunctionsClassSpelling(module)}.{escaped}";
    }

    private string AliasCreateValue(CoreAliasCreate create)
    {
        var alias = AliasTypeOf(create.Alias) ?? create.Type
            ?? throw new InvalidOperationException($"the alias `{create.Alias.Alias}` has no type");
        var argument = Value(create.Argument);
        if (create.Failure == CoreCheckFailure.Handled)
            return $"{Spelled(alias)}.Create({argument})";
        return $"({LandAt(alias, argument)})";
    }

    private DeclaredFunction? FunctionOf(BoundDeclarationSymbol target) => _typeAnalysis?.FunctionIn(target.Module, target.Name);

    private BoundType? AliasTypeOf(CoreLandingAlias alias) =>
        _typeAnalysis?.BindTypeNamedIn(alias.Alias, alias.Module);
}
