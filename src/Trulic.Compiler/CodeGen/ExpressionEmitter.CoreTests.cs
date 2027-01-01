using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    /// <summary>A value an arm test reads, as C#, with the type the C# value holds.</summary>
    private readonly record struct Held(string Code, BoundType? Type);

    /// <summary>The scrutinees of one decision as C# names, each with the type its name holds, and whether its subject
    /// emits events, so a success value is read through the outcome's result.</summary>
    private sealed class DecisionScope
    {
        private readonly Dictionary<CoreLocal, Held> _scrutinees = [];

        public DecisionScope(CoreDecision decision, IReadOnlyList<Held> scrutinees)
        {
            if (scrutinees.Count != decision.Scrutinees.Length)
                throw new InvalidOperationException(
                    $"the decision at {decision.Origin.Location} binds {decision.Scrutinees.Length} values, not {scrutinees.Count}");
            for (var i = 0; i < scrutinees.Count; i++)
                _scrutinees[decision.Scrutinees[i].Local] = scrutinees[i];
            SubjectEmits = decision.Handled is { SubjectEmits: true };
        }

        /// <summary>A scope over values a transition's arm tests: the state, and the fact a fact's case takes.</summary>
        public DecisionScope(IEnumerable<KeyValuePair<CoreLocal, Held>> scrutinees)
        {
            foreach (var scrutinee in scrutinees)
                _scrutinees[scrutinee.Key] = scrutinee.Value;
        }

        public bool SubjectEmits { get; }

        public Held Scrutinee(CoreLocal local) =>
            _scrutinees.TryGetValue(local, out var held)
                ? held
                : throw new InvalidOperationException($"{local} is no scrutinee of the decision being emitted");
    }

    private sealed record SwitchCases(string[] Labels, bool NeedsDefault);

    private SwitchCases? CasesOf(CoreDecision decision, IReadOnlyList<CoreBranch> live)
    {
        if (decision.Handled is not null || decision.Scrutinees is not [var subject] || live.Count == 0
            || live[0].Test is not (CoreEqualsTest or CoreEnumTest) || BaseOf(subject.Local.Type) is not { } type)
            return null;

        var labels = new string[live.Count];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < live.Count; i++)
        {
            var branch = live[i];
            if (branch.Guard is not null || !branch.Bindings.IsEmpty)
                return null;
            var label = branch.Test switch
            {
                CoreTrue when i > 0 && i == live.Count - 1 => "_",
                CoreEnumTest { Value: CoreLocalRef local } member when local.Local == subject.Local =>
                    EnumLabel(member, type),
                CoreEqualsTest { Value: CoreLocalRef local } equals when local.Local == subject.Local
                    && type.Identity is BoundTypeIdentity.BuiltIn scalar && PatternLiteral(equals.Expected) is { } literal =>
                    SwitchConstant(scalar.Name, literal),
                _ => null,
            };
            if (label is null || !seen.Add(label))
                return null;
            labels[i] = label;
        }
        // C# rejects a discard after both Boolean values, but an enum can hold unnamed values.
        return new SwitchCases(labels, !seen.Contains("_") && !(seen.Contains("true") && seen.Contains("false")));
    }

    private string EnumLabel(CoreEnumTest member, BoundType? subject)
    {
        var owner = member.Owner ?? subject
            ?? throw new InvalidOperationException($"the enum test at {member.Origin.Location} names no enum");
        return $"{Spelled(owner)}.{CSharpSpelling.EscapeCSharpIdentifier(member.Member)}";
    }

    private static string? SwitchConstant(string type, PatternConstant literal)
    {
        if (!literal.Negated && (type, literal.Kind) is ("String", LiteralKind.String) or ("Boolean", LiteralKind.Boolean))
            return ConstantCode(literal);
        if (type is not ("Integer" or "Decimal"))
            return null;
        var whole = WholeNumber(literal);
        if (type == "Integer")
            return whole is { } n && n >= long.MinValue && n <= long.MaxValue ? FormatLongPatternLiteral(n) : null;

        // CSharpEmitter.Emit can receive a parsed module before TRULIC2101 rejects an inexact Decimal pattern.
        var digits = whole?.ToString(CultureInfo.InvariantCulture)
            ?? (literal.Kind == LiteralKind.Decimal ? (literal.Negated ? "-" : "") + literal.Raw : null);
        if (digits is null)
            return null;
        try
        {
            return Trulic.Runtime.Rational.ParseExact(digits).ToDecimalExact().ToString(CultureInfo.InvariantCulture) + "m";
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Each value a branch reads as a case's payload or as a narrowed value, keyed by the value tested and
    /// the case or type the test narrows it to.</summary>
    private static HashSet<(CoreExpr Value, string Narrowing)> NarrowedReads(CoreBranch branch)
    {
        var reads = new HashSet<(CoreExpr, string)>();
        IEnumerable<CoreNode> roots = [branch.Test, .. branch.Bindings];
        foreach (var node in roots.SelectMany(CoreWalk.DescendantsAndSelf))
        {
            switch (node)
            {
                case CorePayload payload:
                    reads.Add((payload.Value, CaseKey(payload.Case)));
                    break;
                case CoreNarrowed narrowed:
                    reads.Add((narrowed.Value, NarrowingKey(narrowed.Type)));
                    break;
            }
        }
        return reads;
    }

    private static string CaseKey(string caseName) => "case:" + caseName;

    private static string NarrowingKey(BoundType? type) => type?.Identity switch
    {
        BoundTypeIdentity.Case @case => CaseKey(@case.CaseName),
        _ => "type:" + TypeKey(type),
    };

    private static string TypeKey(BoundType? type) =>
        type is null ? "?" : $"{type.Identity}<{string.Join(",", type.TypeArguments.Select(TypeKey))}>";

    /// <summary>Writes the tests of one branch and the values they read.</summary>
    private sealed class BranchTests(ExpressionEmitSession emitter, DecisionScope scope, HashSet<(CoreExpr Value, string Narrowing)> narrowedReads)
    {
        private readonly Dictionary<(CoreExpr Value, string Narrowing), Held> _narrowed = [];

        /// <summary>Reads <paramref name="tested"/> narrowed to <paramref name="narrowedType"/> as <paramref name="code"/>,
        /// a value a pattern outside the tests already narrowed.</summary>
        public void Seed(CoreExpr tested, BoundType? narrowedType, string code)
        {
            _narrowed[(tested, NarrowingKey(narrowedType))] = new Held(code, narrowedType);
            if (narrowedType?.Identity is BoundTypeIdentity.Case @case)
                _narrowed[(tested, CaseKey(@case.CaseName))] = new Held(code, narrowedType);
        }

        public void Add(CoreTest test, List<string> into)
        {
            switch (test)
            {
                case CoreTrue:
                    return;
                case CoreAll all:
                    foreach (var each in all.Tests)
                        Add(each, into);
                    return;
                case CoreCaseTest @case:
                {
                    var value = Into(Read(@case.Value));
                    var (caseType, narrowedType) = emitter.CaseTypeOf(@case.Owner, @case.Case, value.Type);
                    into.Add(Narrow(
                        @case.Value, [CaseKey(@case.Case), NarrowingKey(narrowedType)], WrapperValue(value), caseType, narrowedType));
                    return;
                }
                case CoreTypeCaseTest typeCase:
                {
                    var value = Into(Read(typeCase.Value));
                    var caseType = typeCase.CaseType is { } type
                        ? emitter.Common.SpellBoundType(type, emitter.BoundTypeNamespace)
                        : throw new InvalidOperationException($"the type case at {typeCase.Origin.Location} names no type");
                    into.Add(Narrow(typeCase.Value, [NarrowingKey(typeCase.CaseType)], WrapperValue(value), caseType, typeCase.CaseType));
                    return;
                }
                case CoreEnumTest member:
                {
                    var value = Into(Read(member.Value));
                    into.Add($"{value.Code} is {emitter.EnumLabel(member, value.Type)}");
                    return;
                }
                case CoreOptionTest option:
                    into.Add($"{(option.IsSome ? "" : "!")}{Into(Read(option.Value)).Code}.IsSome");
                    return;
                case CoreResultTest result:
                    into.Add($"{(result.IsError ? "" : "!")}{Read(result.Value).Code}.IsError");
                    return;
                case CoreEqualsTest equals:
                    into.Add(emitter.CoreEqualsCondition(Into(Read(equals.Value)), equals.Expected));
                    return;
                case CoreCompareTest compare:
                    into.Add(emitter.CoreCompareCondition(Into(Read(compare.Value)), OperatorOf(compare.Operator), compare.Operand));
                    return;
                default:
                    throw new InvalidOperationException($"a {test.GetType().Name} is no test an arm writes");
            }
        }

        /// <summary>The test that <paramref name="value"/> is <paramref name="caseType"/>, naming the narrowed value
        /// when a later test or binding reads it under one of <paramref name="keys"/>.</summary>
        private string Narrow(CoreExpr tested, IReadOnlyList<string> keys, Held value, string caseType, BoundType? narrowedType)
        {
            var read = keys.Where(key => narrowedReads.Contains((tested, key))).ToList();
            if (read.Count == 0)
                return $"{value.Code} is {caseType}";
            var name = $"__m{emitter._scalarPatternCounter++}";
            foreach (var key in read)
                _narrowed[(tested, key)] = new Held(name, narrowedType);
            return $"{value.Code} is {caseType} {name}";
        }

        /// <summary><paramref name="value"/> as C# reads it.</summary>
        public Held Read(CoreExpr value)
        {
            switch (value)
            {
                case CoreLocalRef local:
                    return scope.Scrutinee(local.Local);
                case CorePayload payload:
                {
                    var narrowed = _narrowed.TryGetValue((payload.Value, CaseKey(payload.Case)), out var named)
                        ? named.Code
                        : throw new InvalidOperationException($"the payload at {payload.Origin.Location} is read before its case is tested");
                    var field = payload.Field
                        ?? throw new InvalidOperationException($"the payload at {payload.Origin.Location} names no field");
                    return new Held($"{narrowed}.{CSharpSpelling.EscapeCSharpIdentifier(field)}", payload.Type);
                }
                case CoreNarrowed narrowed:
                    return _narrowed.TryGetValue((narrowed.Value, NarrowingKey(narrowed.Type)), out var held)
                        ? held with { Type = narrowed.Type ?? held.Type }
                        : throw new InvalidOperationException($"the value at {narrowed.Origin.Location} is read before its type is tested");
                case CoreConversion { Conversion: Hir.BoundConversionKind.ToBase } conversion:
                    return emitter.UnwrapAliasesTo(Read(conversion.Operand), conversion.Type);
                case CoreOptionValue option:
                    return new Held($"{Into(Read(option.Option)).Code}.Value", option.Type);
                case CoreResultValue result:
                    return new Held($"{Read(result.Result).Code}.Value{(scope.SubjectEmits ? ".Result" : "")}", result.Type);
                case CoreResultError error:
                    return new Held($"{Read(error.Result).Code}.Error", emitter.Unaliased(error.Type));
                case CoreRejectionKind kind:
                    return new Held($"{Read(kind.Rejection).Code}.Kind", emitter.Unaliased(kind.Type));
                case CoreMember member:
                    return emitter.MemberRead(Read(member.Object), member.Member, member.Type);
                case CoreIntrinsicCall { Form: CoreCallForm.Property, Arguments: [var receiver] } read:
                    return emitter.MemberRead(Read(receiver), read.Name, read.Type);
                default:
                    throw new InvalidOperationException($"a {value.GetType().Name} is no value an arm test reads");
            }
        }

        /// <summary><paramref name="value"/> below the aliases its type wraps, so a test reads the value they hold.</summary>
        private Held Into(Held value) => emitter.BelowAliases(value);

        /// <summary>The value a union with a type case wraps; any other value as it is.</summary>
        private Held WrapperValue(Held value) =>
            value.Type is { } type && emitter._typeAnalysis?.ResolvedDeclarationOf(type)?.TypeCaseCount > 0
                ? new Held($"{value.Code}.Value", null)
                : value;
    }

    /// <summary><paramref name="type"/> unless it is an alias: a rejection of an alias's checks is the alias's group
    /// of kinds, which wraps no value.</summary>
    private BoundType? Unaliased(BoundType? type) =>
        type is not null && _typeAnalysis?.ResolveBaseType(type) is { AliasHops: > 0 } ? null : type;

    private Held BelowAliases(Held value) =>
        value.Type is { } type && _typeAnalysis?.ResolveBaseType(type) is { AliasHops: > 0 } resolved
            ? new Held(UnwrapAlias(value.Code, resolved.AliasHops), resolved.Base)
            : value;

    private Held UnwrapAliasesTo(Held value, BoundType? target)
    {
        if (value.Type is null || target is null || _typeAnalysis?.ResolveBaseType(value.Type) is not { AliasHops: > 0 } resolved)
            return value with { Type = target ?? value.Type };
        for (var i = 0; i < resolved.AliasPath.Count; i++)
            if (ModuleAnalysis.SameType(resolved.AliasPath[i], target))
                return i == 0 ? value : new Held(UnwrapAlias(value.Code, i), target);
        return BelowAliases(value);
    }

    /// <summary>The member <paramref name="member"/> of <paramref name="receiver"/>: the value an alias holds, a member
    /// of a built-in scalar, or a field of a record.</summary>
    private Held MemberRead(Held receiver, string member, BoundType? memberType)
    {
        if (member == "Value" && receiver.Type is { } aliasType
            && _typeAnalysis?.ResolveBaseType(aliasType) is { AliasHops: > 0 } alias
            && _typeAnalysis.ResolvedDeclarationOf(alias.Base)?.IsRecord != true)
            return new Held($"({receiver.Code}).Value", memberType);
        var below = BelowAliases(receiver);
        if (below.Type is { } scalar && _typeAnalysis is { } analysis && ScalarMemberPatterns.ScalarOf(scalar, analysis) is not null)
            return new Held(EmitScalarMember(below.Code, scalar, member), memberType);
        return new Held($"{below.Code}.{CSharpSpelling.EscapeCSharpIdentifier(member)}", memberType);
    }

    /// <summary>The C# type of the case <paramref name="caseName"/> of <paramref name="owner"/>, a union or an error,
    /// instantiated as <paramref name="tested"/> when the tested value is an instance of the same union, with the type a
    /// value of the case has: the case of the union, or the type a type case names.</summary>
    private (string Spelled, BoundType? Type) CaseTypeOf(BoundType? owner, string caseName, BoundType? tested)
    {
        var union = tested is not null && owner is not null && tested.Identity == owner.Identity ? tested : owner ?? tested
            ?? throw new InvalidOperationException($"the case `{caseName}` is tested with no union");
        var caseType = _typeAnalysis?.CaseTypeOf(union, caseName, _typeAnalysis.VariantInjectionScope());
        if (caseType is { Identity: not BoundTypeIdentity.Case })
            return (Common.SpellBoundType(caseType, BoundTypeNamespace), caseType);
        var spelled = union.Identity is BoundTypeIdentity.BuiltIn { Name: var builtIn }
            ? MapVariantOwner(builtIn)
            : Common.SpellBoundType(union, BoundTypeNamespace);
        return ($"{spelled}.Variants.{CSharpSpelling.EscapeCSharpIdentifier(caseName)}", caseType);
    }

    private static string OperatorOf(CoreBinaryOperator op) => op switch
    {
        CoreBinaryOperator.Less => "<",
        CoreBinaryOperator.LessOrEqual => "<=",
        CoreBinaryOperator.Greater => ">",
        CoreBinaryOperator.GreaterOrEqual => ">=",
        CoreBinaryOperator.Equal => "==",
        CoreBinaryOperator.NotEqual => "!=",
        _ => throw new InvalidOperationException($"`{op}` is no comparison a pattern makes"),
    };

    /// <summary>A literal a pattern compares with, below the conversions to the tested value's slot, and whether a
    /// minus sign negates it.</summary>
    private readonly record struct PatternConstant(LiteralKind Kind, string Raw, bool Negated);

    /// <summary>The literal, negated or not, a pattern value is below its conversions, or null.</summary>
    private static PatternConstant? PatternLiteral(CoreExpr lowered) => lowered switch
    {
        CoreConversion conversion => PatternLiteral(conversion.Operand),
        CoreLanding landing => PatternLiteral(landing.Operand),
        CoreLiteral literal => new PatternConstant(literal.Kind, literal.Value, Negated: false),
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: var operand } when PatternLiteral(operand) is { Negated: false } inner =>
            inner with { Negated = true },
        _ => null,
    };

    /// <summary>A pattern's literal as a C# constant.</summary>
    private static string ConstantCode(PatternConstant constant)
    {
        var code = constant.Kind switch
        {
            LiteralKind.String => $"\"{CSharpSpelling.EscapeStringLiteral(constant.Raw)}\"",
            LiteralKind.Integer => EmitIntegerLiteral(constant.Raw),
            LiteralKind.Decimal => $"global::Trulic.Runtime.Rational.ParseExact(\"{constant.Raw}\")",
            LiteralKind.Boolean => constant.Raw.ToLowerInvariant(),
            LiteralKind.None => "default",
            _ => constant.Raw,
        };
        return constant.Negated ? $"-{code}" : code;
    }

    /// <summary>The whole number a pattern's literal states, when it states one.</summary>
    private static System.Numerics.BigInteger? WholeNumber(PatternConstant constant)
    {
        System.Numerics.BigInteger value;
        switch (constant.Kind)
        {
            case LiteralKind.Integer when System.Numerics.BigInteger.TryParse(
                constant.Raw, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out value):
                break;
            case LiteralKind.HexByte when constant.Raw.TrimStart('+', '-') is { Length: >= 3 } magnitude
                && magnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && System.Numerics.BigInteger.TryParse(
                    "0" + magnitude.Substring(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out value):
                if (constant.Raw.StartsWith("-", StringComparison.Ordinal))
                    value = -value;
                break;
            default:
                return null;
        }
        return constant.Negated ? -value : value;
    }

    /// <summary>A comparison of a number with a number a pattern writes: a whole number at an <c>Integer</c> compares
    /// as a <c>long</c>, and any other compares exactly as a <c>Rational</c>. Null when the value is no number.</summary>
    private string? NumericCondition(Held value, string op, PatternConstant constant)
    {
        if (PatternNumericType(value.Type) is not { } numericType
            || constant.Kind is not (LiteralKind.Integer or LiteralKind.Decimal) && constant is not { Kind: LiteralKind.HexByte, Negated: false })
            return null;
        var whole = WholeNumber(constant);
        if (numericType == "Integer" && whole is { } exact && exact >= long.MinValue && exact <= long.MaxValue)
        {
            var literal = FormatLongPatternLiteral(exact);
            return op == "==" ? $"{value.Code} is {literal}" : $"{value.Code} {op} {literal}";
        }
        var digits = whole?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? constant.Raw;
        var sign = whole is null && constant.Negated ? "-" : "";
        return $"((global::Trulic.Runtime.Rational)({value.Code})) {op} global::Trulic.Runtime.Rational.ParseExact(\"{sign}{digits}\")";
    }

    /// <summary>The test that <paramref name="value"/> equals the pattern value <paramref name="expected"/>.</summary>
    private string CoreEqualsCondition(Held value, CoreExpr expected)
    {
        if (PatternLiteral(expected) is { } literal)
            return NumericCondition(value, "==", literal)
                ?? (literal.Negated
                    ? $"global::System.Object.Equals({value.Code}, {ConstantCode(literal)})"
                    : $"{value.Code} is {ConstantCode(literal)}");
        return ComputedCondition(value, "==", expected)
            ?? $"global::System.Object.Equals({value.Code}, {Value(expected)})";
    }

    /// <summary>The test that <paramref name="value"/> compares by <paramref name="op"/> with the pattern value
    /// <paramref name="operand"/>.</summary>
    private string CoreCompareCondition(Held value, string op, CoreExpr operand)
    {
        if (PatternLiteral(operand) is { } literal)
            return NumericCondition(value, op, literal) ?? $"{value.Code} {op} {ConstantCode(literal)}";
        return ComputedCondition(value, op, operand) ?? $"{value.Code} {op} {Value(operand)}";
    }

    /// <summary>A number tested against a number a pattern computes or a constant holds: both compare exactly as a
    /// <c>Rational</c>, each read below its alias layers and the operand before any conversion to the tested type, which
    /// its value need not pass. Null when the tested value is no number.</summary>
    private string? ComputedCondition(Held value, string op, CoreExpr operand) =>
        PatternNumericType(value.Type) is null
            ? null
            : $"((global::Trulic.Runtime.Rational)({ScalarRead(value.Type, value.Code)})) {op} ((global::Trulic.Runtime.Rational)({ScalarValue(Stripped(operand))}))";
}
