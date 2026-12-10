using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ExpressionEmitSession
{
    /// <summary>A value an arm test reads, as C#, with the type the C# value holds.</summary>
    private readonly record struct Held(string Code, BoundType? Type);

    /// <summary>The scrutinees of one decision as C# names, each with the type its name holds, whether its subject
    /// emits events, so a success value is read through the outcome's result, and the nodes its written patterns hold by
    /// span, which write the constants a test compares with.</summary>
    private sealed class DecisionScope
    {
        private readonly Dictionary<CoreLocal, Held> _scrutinees = [];
        private readonly Dictionary<(SourceLocation, SourceLocation?), AstNode> _patternSyntax = [];

        public DecisionScope(CoreDecision decision, IReadOnlyList<Held> scrutinees, IEnumerable<AstNode> patterns)
        {
            var pending = new Stack<AstNode>(patterns);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (!_patternSyntax.ContainsKey((node.Location, node.End)))
                    _patternSyntax[(node.Location, node.End)] = node;
                foreach (var child in AstWalk.Children(node))
                    pending.Push(child);
            }
            if (scrutinees.Count != decision.Scrutinees.Length)
                throw new InvalidOperationException(
                    $"the decision at {decision.Origin.Location} binds {decision.Scrutinees.Length} values, not {scrutinees.Count}");
            for (var i = 0; i < scrutinees.Count; i++)
                _scrutinees[decision.Scrutinees[i].Local] = scrutinees[i];
            SubjectEmits = decision.Handling is { SubjectEmits: true };
        }

        /// <summary>A scope over values a transition's arm tests: the state, and the fact a fact's case takes.</summary>
        public DecisionScope(IEnumerable<KeyValuePair<CoreLocal, Held>> scrutinees)
        {
            foreach (var scrutinee in scrutinees)
                _scrutinees[scrutinee.Key] = scrutinee.Value;
            CoreValues = true;
        }

        public bool SubjectEmits { get; }

        /// <summary>Whether a pattern's value is written from its core IR rather than from its syntax.</summary>
        public bool CoreValues { get; init; }

        public Held Scrutinee(CoreLocal local) =>
            _scrutinees.TryGetValue(local, out var held)
                ? held
                : throw new InvalidOperationException($"{local} is no scrutinee of the decision being emitted");

        /// <summary>The written node of a pattern that <paramref name="lowered"/> lowers.</summary>
        public AstNode SyntaxOf(CoreExpr lowered) =>
            _patternSyntax.TryGetValue((lowered.Origin.Location, lowered.Origin.End), out var written)
                ? written
                : throw new InvalidOperationException($"the pattern value at {lowered.Origin.Location} has no written node");
    }

    /// <summary>The C# condition under which <paramref name="branch"/> takes a value: its test of the scrutinees, then
    /// each value it binds, then <paramref name="guard"/>. A test or a binding reads a case's payload, or a value a type
    /// case narrows, through the name its test gives the narrowed value.</summary>
    private string BranchCondition(CoreBranch branch, DecisionScope scope, AstNode? guard)
    {
        var tests = new BranchTests(this, scope, NarrowedReads(branch));
        var parts = new List<string>();
        tests.Add(branch.Test, parts);
        foreach (var binding in branch.Bindings)
        {
            if (binding.Local.SourceName == "_")
                continue;
            var name = LocalName(binding.Local.Declared ?? binding.Origin.Location, binding.Local.SourceName);
            parts.Add($"{tests.Read(binding.Value).Code} is var {name}");
        }
        if (guard is not null)
            parts.Add($"({EmitGuard(guard)})");
        return parts.Count == 0 ? "true" : string.Join(" && ", parts);
    }

    /// <summary>The pattern a direct <c>switch</c> over a Boolean scrutinee writes for <paramref name="branch"/>.</summary>
    private static string DirectPattern(CoreBranch branch) =>
        branch is { Test: CoreEqualsTest { Expected: CoreLiteral { Kind: LiteralKind.Boolean, Value: var value } }, Bindings.IsEmpty: true, Guard: null }
            ? value.ToLowerInvariant()
            : throw new InvalidOperationException($"the branch at {branch.Origin.Location} tests no Boolean literal");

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
                    var owner = member.Owner ?? value.Type
                        ?? throw new InvalidOperationException($"the enum test at {member.Origin.Location} names no enum");
                    into.Add($"{value.Code} is {emitter.Common.SpellBoundType(owner, emitter.BoundTypeNamespace)}.{CSharpSpelling.EscapeCSharpIdentifier(member.Member)}");
                    return;
                }
                case CoreOptionTest option:
                    into.Add($"{(option.IsSome ? "" : "!")}{Into(Read(option.Value)).Code}.IsSome");
                    return;
                case CoreResultTest result:
                    into.Add($"{(result.IsError ? "" : "!")}{Read(result.Value).Code}.IsError");
                    return;
                case CoreEqualsTest equals when scope.CoreValues:
                    into.Add(emitter.CoreEqualsCondition(Into(Read(equals.Value)), equals.Expected));
                    return;
                case CoreCompareTest compare when scope.CoreValues:
                    into.Add(emitter.CoreCompareCondition(Into(Read(compare.Value)), OperatorOf(compare.Operator), compare.Operand));
                    return;
                case CoreEqualsTest equals:
                    into.Add(emitter.EqualsCondition(Into(Read(equals.Value)), PatternValue(equals.Expected, scope)));
                    return;
                case CoreCompareTest compare:
                    into.Add(emitter.CompareCondition(Into(Read(compare.Value)), OperatorOf(compare.Operator), PatternValue(compare.Operand, scope)));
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
            value.Type is { } type && emitter._typeAnalysis?.ResolvedDeclarationOf(type)?.Declaration is UnionDecl { TypeCases.Count: > 0 }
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
            && _typeAnalysis.ResolvedDeclarationOf(alias.Base)?.Declaration is not (ShapeDecl or EntityDecl))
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

    /// <summary>The test that <paramref name="value"/> equals the literal or constant <paramref name="written"/>.</summary>
    private string EqualsCondition(Held value, AstNode written)
    {
        if (NumericCondition(value, "==", written) is { } numeric)
            return numeric;
        return written is LiteralExpr literal
            ? $"{value.Code} is {EmitLiteral(literal)}"
            : $"global::System.Object.Equals({value.Code}, {Emit(written)})";
    }

    /// <summary>The test that <paramref name="value"/> compares by <paramref name="op"/> with <paramref name="operand"/>.</summary>
    private string CompareCondition(Held value, string op, AstNode operand) =>
        NumericCondition(value, op, operand) ?? $"{value.Code} {op} {Emit(operand)}";

    /// <summary>A comparison of a number with a number a pattern writes: a whole number at an <c>Integer</c> compares
    /// as a <c>long</c>, and any other compares exactly as a <c>Rational</c>. Null when the value is no number.</summary>
    private string? NumericCondition(Held value, string op, AstNode operand)
    {
        if (PatternNumericType(value.Type) is not { } numericType)
            return null;
        var literal = Analysis.Binding.LiteralShapes.AsNumericLiteral(operand)
            ?? (operand is LiteralExpr { Kind: LiteralKind.HexByte } hex ? hex : null);
        if (literal is null)
        {
            return operand is BinaryExpr { Operator: "+" or "-" or "*" or "/" }
                ? $"((global::Trulic.Runtime.Rational)({value.Code})) {op} ((global::Trulic.Runtime.Rational)({Emit(operand)}))"
                : null;
        }
        var isWhole = Analysis.Binding.WholeNumberConstants.TryLiteral(operand, out var whole);
        if (numericType == "Integer" && isWhole && whole >= long.MinValue && whole <= long.MaxValue)
        {
            var constant = FormatLongPatternLiteral(whole);
            return op == "==" ? $"{value.Code} is {constant}" : $"{value.Code} {op} {constant}";
        }
        var digits = isWhole ? whole.ToString(System.Globalization.CultureInfo.InvariantCulture) : literal.RawValue;
        var sign = !isWhole && operand is UnaryExpr { Operator: "-" } ? "-" : "";
        return $"((global::Trulic.Runtime.Rational)({value.Code})) {op} global::Trulic.Runtime.Rational.ParseExact(\"{sign}{digits}\")";
    }

    /// <summary>The test that <paramref name="value"/> equals the pattern value <paramref name="expected"/>.</summary>
    private string CoreEqualsCondition(Held value, CoreExpr expected)
    {
        if (CorePatternLiteral(expected) is { } literal)
            return EqualsCondition(value, literal);
        return ComputedCondition(value, "==", expected)
            ?? $"global::System.Object.Equals({value.Code}, {Value(expected)})";
    }

    /// <summary>The test that <paramref name="value"/> compares by <paramref name="op"/> with the pattern value
    /// <paramref name="operand"/>.</summary>
    private string CoreCompareCondition(Held value, string op, CoreExpr operand)
    {
        if (CorePatternLiteral(operand) is { } literal)
            return CompareCondition(value, op, literal);
        return ComputedCondition(value, op, operand) ?? $"{value.Code} {op} {Value(operand)}";
    }

    /// <summary>A number tested against a number a pattern computes: both compare exactly as a <c>Rational</c>, the
    /// tested number read below its alias layers and the computed one before any conversion to the tested type. Null
    /// when either is no number.</summary>
    private string? ComputedCondition(Held value, string op, CoreExpr operand) =>
        PatternNumericType(value.Type) is not null && Stripped(operand) is CoreBinary computed
            ? $"((global::Trulic.Runtime.Rational)({ScalarRead(value.Type, value.Code)})) {op} ((global::Trulic.Runtime.Rational)({Value(computed)}))"
            : null;

    /// <summary>The literal, negated or not, a pattern value is below its conversions, or null.</summary>
    private static Ast.AstNode? CorePatternLiteral(CoreExpr lowered) => lowered switch
    {
        CoreConversion conversion => CorePatternLiteral(conversion.Operand),
        CoreLanding landing => CorePatternLiteral(landing.Operand),
        CoreLiteral literal => new LiteralExpr(literal.Kind, literal.Value, literal.Origin.Location) { End = literal.Origin.End },
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: var operand } negated
            when CorePatternLiteral(operand) is LiteralExpr literal =>
            new UnaryExpr("-", literal, negated.Origin.Location) { End = negated.Origin.End },
        _ => null,
    };

    /// <summary>The literal a pattern compares with, as the core IR lowers it below the conversion to the tested
    /// value's slot, or the written node of any other value.</summary>
    private static AstNode PatternValue(CoreExpr lowered, DecisionScope scope) => lowered switch
    {
        CoreConversion conversion => PatternValue(conversion.Operand, scope),
        CoreLanding landing => PatternValue(landing.Operand, scope),
        CoreLiteral literal => new LiteralExpr(literal.Kind, literal.Value, literal.Origin.Location) { End = literal.Origin.End },
        CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: var operand } negated
            when PatternValue(operand, scope) is LiteralExpr literal =>
            new UnaryExpr("-", literal, negated.Origin.Location) { End = negated.Origin.End },
        _ => scope.SyntaxOf(lowered),
    };
}
