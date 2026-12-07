using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen.TypeMappingPolicy;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

internal sealed record OrderabilityResult(bool IsOrderable, string? Reason)
{
    public static readonly OrderabilityResult Orderable = new(true, null);
}

internal static class Orderability
{
    public static OrderabilityResult Of(BoundType type, ModuleAnalysis analysis) =>
        Of(type, analysis, analysis.VariantInjectionScope(),
            new HashSet<string>(StringComparer.Ordinal), classifyArguments: false);

    private static OrderabilityResult Of(
        BoundType type, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope,
        HashSet<string> visiting, bool classifyArguments)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter unresolvedParameter)
            return new(false, $"type parameter `{unresolvedParameter.Name}` has no ordering constraint");
        var resolved = analysis.ResolveBaseType(type)?.Base;
        if (resolved is null)
            return new(false, $"`{type.Type.Format()}` cannot be resolved");
        if (resolved.Identity is BoundTypeIdentity.BuiltIn builtIn)
        {
            return TypeMappingPolicyFunctions.IsOrderable(builtIn.Name)
                ? OrderabilityResult.Orderable
                : new(false, builtIn.Name == MapEntry.TypeName
                    ? "an entry is not orderable"
                    : $"`{builtIn.Name}` is not orderable");
        }
        var visitKey = VisitKey(resolved, analysis, injectionScope, classifyArguments);
        if (!visiting.Add(visitKey))
            return OrderabilityResult.Orderable;
        var declaration = analysis.DeclarationOf(resolved);
        if (declaration is null)
            return new(false, $"`{resolved.Type.Format()}` cannot be resolved");
        var result = declaration.Declaration switch
        {
            ShapeDecl shape => Fields(shape.Fields, shape.TypeParams, "field", resolved, analysis, injectionScope, visiting, classifyArguments),
            UnionDecl or ErrorDecl => analysis.VariantDomainOf(resolved, injectionScope) is { } domain
                ? Variants(domain.EffectiveVariants, domain.TypeParameters, resolved, analysis, injectionScope, visiting, classifyArguments)
                : new(false, $"`{resolved.Type.Format()}` has no variant domain"),
            EnumDecl => new(false, $"enum `{resolved.Type.Format()}` is not orderable"),
            EntityDecl => new(false, $"entity `{resolved.Type.Format()}` is not orderable"),
            TraitDecl => new(false, $"trait `{resolved.Type.Format()}` is not orderable"),
            _ => new(false, $"`{resolved.Type.Format()}` is not orderable"),
        };
        visiting.Remove(visitKey);
        return result;
    }

    private static string VisitKey(
        BoundType type, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, bool classifyArguments)
    {
        var arguments = classifyArguments
            ? type.TypeArguments.Select(a => a.Identity.ToString())
            : type.TypeArguments.Select(a =>
                Of(a, analysis, injectionScope, new HashSet<string>(StringComparer.Ordinal), classifyArguments: true).IsOrderable
                    ? "orderable" : "unorderable");
        return $"{type.Identity}|{string.Join(",", arguments)}";
    }

    private static OrderabilityResult Variants(
        IReadOnlyList<UnionVariant> variants, IReadOnlyList<string> typeParameters, BoundType owner,
        ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, HashSet<string> visiting, bool classifyArguments)
    {
        foreach (var variant in variants)
        {
            var result = Fields(variant.Fields, typeParameters, $"variant `{variant.Name}` field", owner,
                analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable) return result;
        }
        return OrderabilityResult.Orderable;
    }

    private static OrderabilityResult Fields(
        IReadOnlyList<FieldDecl> fields, IReadOnlyList<string> typeParameters, string label, BoundType owner,
        ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, HashSet<string> visiting, bool classifyArguments)
    {
        var substitutions = typeParameters
            .Select((name, index) => (name, type: index < owner.TypeArguments.Count ? owner.TypeArguments[index] : null))
            .ToDictionary(pair => pair.name, pair => pair.type, StringComparer.Ordinal);
        foreach (var field in fields)
        {
            var bound = analysis.BindType(field.Type);
            if (bound is null)
                return new(false, $"{label} `{field.Name}` has unresolved type `{field.Type.Format()}`");
            bound = Substitute(bound, substitutions);
            var result = Of(bound, analysis, injectionScope, visiting, classifyArguments);
            if (!result.IsOrderable)
                return new(false, $"{label} `{field.Name}` has type `{bound.Type.Format()}`, and {result.Reason}");
        }
        return OrderabilityResult.Orderable;
    }

    private static BoundType Substitute(BoundType type, IReadOnlyDictionary<string, BoundType?> substitutions)
    {
        if (type.Identity is BoundTypeIdentity.TypeParameter parameter
            && substitutions.TryGetValue(parameter.Name, out var replacement) && replacement is not null)
            return replacement;
        if (type.TypeArguments.Count == 0) return type;
        var arguments = type.TypeArguments.Select(a => Substitute(a, substitutions)).ToList();
        return type with
        {
            Type = new TypeRef(type.Type.Name, arguments.Select(a => a.Type).ToList(), type.Type.Location),
            TypeArguments = arguments,
        };
    }
}

/// <summary>
/// Unified single-pass analyzer for arithmetic, temporal arithmetic, implicit rendering,
/// ordering/orderability, verify-row comparisons, and trait operand equality.
/// </summary>
internal static class OperatorAnalyzer
{
    private static readonly HashSet<string> ArithmeticAndOrderingOps =
        new(StringComparer.Ordinal) { "+", "-", "*", "/", "%", "<", "<=", ">", ">=" };

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable? table, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        CheckMapTypes(module, analysis, analysis.VariantInjectionScope(), diagnostics);
        CheckSorts(module, analysis, diagnostics);
        CheckExpressions(module, analysis, diagnostics);
        CheckClaimRowComparisons(module, analysis, diagnostics);
        if (table is not null)
            CheckTraitEquality(module, table, analysis, diagnostics);
        return diagnostics;
    }

    private static void CheckExpressions(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, IsOperatorCandidate))
            {
                switch (site.Node)
                {
                    case BinaryExpr binary:
                    {
                        var op = binary.Operator;
                        var (left, right) = ExpressionTypes.ArithmeticOperands(binary, site, analysis);
                        if (op == "+")
                            CheckImplicitRendering(binary, left, right, diagnostics);
                        CheckTemporalPair(binary, left, right, diagnostics);
                        CheckScalarPair(op, left, right, binary.Location, diagnostics);
                        if (ExpressionTypes.IsOrderingOperator(op)
                            && RelationRefusal(binary,
                                node => ExpressionTypes.Read(node, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders),
                                analysis) is { } refusal)
                        {
                            diagnostics.Add(refusal);
                        }
                        break;
                    }
                    case UnaryExpr unary:
                        CheckTemporalNegation(unary, site.Scope, analysis, diagnostics);
                        CheckScalarNegation(unary, site, analysis, diagnostics);
                        break;
                    case RoundedExpr rounded:
                        CheckTemporalRounded(rounded, site.Scope, analysis, diagnostics);
                        CheckScalarRounded(rounded, site, analysis, diagnostics);
                        break;
                }
            }
        }
    }

    private static bool IsOperatorCandidate(AstNode node) =>
        node is BinaryExpr binary && ArithmeticAndOrderingOps.Contains(binary.Operator)
        || node is UnaryExpr { Operator: "-" }
        || node is RoundedExpr;

    private static void CheckImplicitRendering(
        BinaryExpr node, string? left, string? right, List<Diagnostic> diagnostics)
    {
        if (left is null || right is null) return;
        var leftIsText = string.Equals(left, "String", StringComparison.Ordinal);
        var rightIsText = string.Equals(right, "String", StringComparison.Ordinal);
        if (leftIsText == rightIsText) return;
        var rendered = leftIsText ? right : left;
        var operation = MapEntry.DescribeName(rendered) is { } entry
            ? $"`+` over a `String` and {entry} renders it"
            : $"`String + {rendered}` renders the `{rendered}`";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ImplicitRendering,
            $"{operation} with a format the domain never chose. " +
            "The emitted concatenation calls the host's `ToString()` under the ambient culture, so " +
            "one value produces different text on different machines. Concatenate `String` with " +
            "`String`, and state the format where the text is built.",
            DiagnosticSeverity.Error,
            node.Location));
    }

    private static void CheckClaimRowComparisons(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var successType = ExternContracts.GetSuccessType(fn);
            var success = successType.Name;
            foreach (var block in fn.VerifyBlocks)
                CheckRows(block.Assertions, ClaimRowComparison.Scope(success, [], fn, forall: false),
                    ClaimRowComparison.Types(successType, [], fn, forall: false), analysis, diagnostics);
            foreach (var block in fn.ForallBlocks)
                CheckRows(block.Assertions, ClaimRowComparison.Scope(success, block.Bindings, fn, forall: true),
                    ClaimRowComparison.Types(successType, block.Bindings, fn, forall: true), analysis, diagnostics);
        }
    }

    private static void CheckRows(
        IReadOnlyList<VerifyAssertion> assertions, IReadOnlyDictionary<string, string> scope,
        IReadOnlyDictionary<string, TypeRef> types, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            if (!ExpressionTypes.IsOrderingOperator(assertion.Expected.ComparisonOp)) continue;
            if (assertion.Expected.EqualityValue is null) continue;
            var comparison = ClaimRowComparison.Lower(assertion);
            var (left, right) = ExpressionTypes.OperandBaseTypes(comparison, scope, analysis);
            CheckTemporalPair(comparison, left, right, diagnostics);
            CheckScalarPair(comparison.Operator, left, right, comparison.Location, diagnostics);
            if (RelationRefusal(comparison, node => ExpressionTypes.Read(node, scope, types, null, analysis), analysis) is { } refusal)
                diagnostics.Add(refusal);
        }
    }

    private static void CheckTraitEquality(
        ModuleDecl module, SymbolTable table, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in CodeRootEnumerator.Enumerate(module, analysis.BuiltOver))
        {
            foreach (var site in BoundSites.Collect(root, analysis, static n => n is BinaryExpr { Operator: "==" or "!=" }))
            {
                if (site.Node is not BinaryExpr b) continue;
                var trait = TypedTrait(b.Left, analysis) ?? TypedTrait(b.Right, analysis);
                if (trait is not null)
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitOperandEquality, TraitMessage(b.Operator, trait), DiagnosticSeverity.Error, b.Location));
            }
        }
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    var success = ExternContracts.GetSuccessType(func).Name;
                    if (table.ResolveType(success)?.Declaration is TraitDecl)
                    {
                        foreach (var block in func.VerifyBlocks) CheckTraitAssertions(success, block.Assertions, diagnostics);
                        foreach (var block in func.ForallBlocks) CheckTraitAssertions(success, block.Assertions, diagnostics);
                    }
                    break;
                case TypeAliasDecl alias:
                    if (table.ResolveType(alias.BaseType.Name)?.Declaration is TraitDecl)
                        foreach (var block in alias.VerifyBlocks) CheckTraitAssertions(alias.BaseType.Name, block.Assertions, diagnostics);
                    break;
            }
        }
    }

    private static void CheckTraitAssertions(string successType, IReadOnlyList<VerifyAssertion> assertions, List<Diagnostic> diagnostics)
    {
        foreach (var assertion in assertions)
        {
            var expected = assertion.Expected;
            if (expected.EqualityValue is null || expected.ComparisonOp is not ("==" or "!=")) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.TraitOperandEquality, TraitMessage(expected.ComparisonOp, successType), DiagnosticSeverity.Error, assertion.Location));
        }
    }

    private static string TraitMessage(string op, string trait) =>
        $"operator `{op}` is not defined on trait-typed operand (trait `{trait}`) — " +
        "a trait is a structural view with no declared equality, so `==`/`!=` would fall back to " +
        "reference equality. Compare the implementing declaration (the shape or entity) instead";

    private static string? TypedTrait(AstNode operand, ModuleAnalysis analysis) =>
        analysis.Typed.TypeOf(operand) is { } type
        && analysis.ResolvedDeclarationOf(type)?.Declaration is TraitDecl trait ? trait.Name : null;

    // Scalar arithmetic
    private static void CheckScalarPair(string op, string? left, string? right, SourceLocation location, List<Diagnostic> diagnostics)
    {
        if (ExpressionTypes.ClassifyScalarArithmetic(op, left, right) is { Governed: true, Result: null })
            diagnostics.Add(RefuseScalar(TypeProse.Operation(op, left!, right!), ScalarRemedy(op, left!, right!), location));
        if (!ExpressionTypes.IsOrderingOperator(op) || (left is not null && right is not null)) return;
        var known = left ?? right;
        if (known is not null && ExpressionTypes.ClassifyScalarArithmetic(op, known, known) is { Governed: true, Result: null })
            diagnostics.Add(RefuseScalar($"`{op}` over {MapEntry.DescribeName(known) ?? $"a `{known}`"}", ScalarRemedy(op, known, known), location));
    }

    private static void CheckScalarNegation(UnaryExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.ArithmeticOperand(node.Operand, site, analysis);
        if (!ExpressionTypes.IsGovernedNonNumeric(operand)) return;
        diagnostics.Add(RefuseScalar(
            TypeProse.Negation(operand!),
            ExpressionTypes.IsAggregateName(operand)
                ? $"`-` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                : $"{TypeProse.DescribeCapitalised(operand!)} is not a quantity, so it has no sign to flip",
            node.Location));
    }

    private static void CheckScalarRounded(RoundedExpr node, BoundSite site, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.ArithmeticOperand(node.Operand, site, analysis);
        if (ExpressionTypes.IsGovernedNonNumeric(operand)
            || (operand is not null && !ConversionLattice.IsNumeric(operand) && !Rounding.IsWholeNumberBase(operand)
                && !ExpressionTypes.IsTemporalBase(operand)))
        {
            diagnostics.Add(RefuseScalar(
                $"`{Rounding.Suffix(node)}` over {TypeProse.Describe(operand!)}",
                ExpressionTypes.IsAggregateName(operand)
                    ? $"`rounded` takes a scalar operand, and {MapEntry.SpellName(operand!)} is not one"
                    : $"{TypeProse.DescribeCapitalised(operand!)} is not a quantity, so it has no value to round",
                node.Location));
        }
    }

    private static Diagnostic RefuseScalar(string operation, string remedy, SourceLocation location) =>
        new(DiagnosticCodes.UndefinedScalarArithmetic, $"{operation} is not an operation this language defines. {remedy}.", DiagnosticSeverity.Error, location);

    private static string ScalarRemedy(string op, string left, string right)
    {
        if (ExpressionTypes.IsAggregateName(left) || ExpressionTypes.IsAggregateName(right))
            return $"`{op}` takes scalar operands, and {MapEntry.SpellName(ExpressionTypes.IsAggregateName(left) ? left : right)} is not one";
        var leftNumber = ConversionLattice.IsNumeric(left);
        var rightNumber = ConversionLattice.IsNumeric(right);
        if (left == "String" && right == "String")
            return $"Two `String` values join with `+` and order against each other; this language defines no `{op}` over them";
        if (leftNumber != rightNumber)
        {
            var (number, other) = leftNumber ? (left, right) : (right, left);
            return $"{TypeProse.DescribeCapitalised(other)} is not a quantity, so it does not combine with {TypeProse.Describe(number)}. {Carries(other)}";
        }
        return string.Equals(left, right, StringComparison.Ordinal)
            ? $"{TypeProse.DescribeCapitalised(left)} is not a quantity. {Carries(left)}"
            : $"{TypeProse.DescribeCapitalised(left)} and {TypeProse.Describe(right)} are not quantities, and this language defines no operator between them";
    }

    private static string Carries(string name) => name switch
    {
        "String" => "A `String` joins with another `String` through `+`, orders against one, and compares with `==` and `!=`",
        "Uuid" => "A `Uuid` is an identifier: it compares with `==` and `!=`, and an identifier has no order",
        _ => $"{TypeProse.DescribeCapitalised(name)} compares with `==` and `!=` and nothing else",
    };

    // Temporal arithmetic
    private static void CheckTemporalPair(BinaryExpr node, string? left, string? right, List<Diagnostic> diagnostics)
    {
        var fit = ExpressionTypes.ClassifyTemporalArithmetic(node.Operator, left, right);
        if (!fit.IsTemporal || fit.Result is not null)
        {
            if (!ExpressionTypes.IsOrderingOperator(node.Operator) || (left is not null && right is not null)) return;
            var known = left ?? right;
            if (known is not null && ExpressionTypes.ClassifyTemporalArithmetic(node.Operator, known, known) is { IsTemporal: true, Result: null })
                diagnostics.Add(RefuseTemporal($"`{node.Operator}` over {MapEntry.DescribeName(known) ?? $"a `{known}`"}", TemporalRemedy(node.Operator, known, known), node.Location));
            return;
        }
        diagnostics.Add(RefuseTemporal(TypeProse.Operation(node.Operator, left!, right!), TemporalRemedy(node.Operator, left!, right!), node.Location));
    }

    private static void CheckTemporalNegation(UnaryExpr node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.BaseTypeOf(node.Operand, scope, analysis);
        if (!ExpressionTypes.IsTemporalBase(operand)) return;
        var remedy = operand switch
        {
            "Instant" => "an instant has no negation. Subtract two instants for the window between them",
            "Duration" => "a window is not signed here. Subtract the shorter `Duration` from the longer one",
            "Date" => "a `Date` is a calendar label rather than a quantity, so it has no sign to flip. Count days between two `Date` values with `a.daysUntil(b)`",
            _ => $"a `{operand}` is a calendar label rather than a quantity, so it has no sign to flip. Subtract two `Instant` values for the window between two points on the timeline",
        };
        diagnostics.Add(RefuseTemporal($"`-{operand}`", remedy, node.Location));
    }

    private static void CheckTemporalRounded(RoundedExpr node, IReadOnlyDictionary<string, string> scope, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        var operand = ExpressionTypes.BaseTypeOf(node.Operand, scope, analysis);
        if (!ExpressionTypes.IsTemporalBase(operand)) return;
        diagnostics.Add(RefuseTemporal($"`{Rounding.Suffix(node)}` over a `{operand}`", $"a `{operand}` is not a number, so it has no decimal places to round", node.Location));
    }

    private static Diagnostic RefuseTemporal(string operation, string remedy, SourceLocation location) =>
        new(DiagnosticCodes.UndefinedTemporalArithmetic, $"{operation} is not an operation this language defines. {TypeProse.Capitalised(remedy)}.", DiagnosticSeverity.Error, location);

    private const string CalendarShiftAdvice =
        "a `CalendarDuration`, and it shifts through a member rather than an operator because "
        + "\"31 January plus one month\" is a policy: write `a.plus(span)` to refuse the day the "
        + "shifted month does not have, or `a.plusClamping(span)` to take it back to the last day it does";

    private static bool IsCivil(string baseType) => baseType is "Date" or "Time" or "LocalDateTime";

    private static string TemporalRemedy(string op, string left, string right) => (op, left, right) switch
    {
        ("+", "Duration", "Instant") => "An instant carries the window, not the other way round — write `Instant + Duration`",
        ("-", "Duration", "Instant") => "Subtracting an instant from a window denotes nothing — write `Instant - Duration` for the earlier instant, or `Instant - Instant` for the window between two",
        ("+" or "-", "Instant", "Instant") => "Two instants subtract to the `Duration` between them; they do not add",
        ("-", "Date", "Date") => "Two calendar days count the days between them — write `a.daysUntil(b)` for the count, which is total and exact",
        ("-", "Time", "Time") => "A `Time` is a clock reading with no date, so the window between two of them is not a fixed number of ticks. Subtract two `Instant` values for the window between them",
        ("-", "LocalDateTime", "LocalDateTime") => "A `LocalDateTime` carries no zone, so the window between two of them depends on a zone nobody wrote. Subtract two `Instant` values for the window between them",
        ("+" or "-", "Date" or "LocalDateTime", "CalendarDuration") => TypeProse.DescribeCapitalised(left) + " shifts by " + CalendarShiftAdvice,
        ("+" or "-", "CalendarDuration", "Date" or "LocalDateTime") => "The label carries the shift, not the other way round — a `" + right + "` shifts by " + CalendarShiftAdvice,
        ("<" or "<=" or ">" or ">=", "CalendarDuration", "CalendarDuration") => "One month and thirty days agree on no date, so two `CalendarDuration` values do not order. No comparison of two spans holds for every label they shift",
        ("+" or "-" or "*" or "/" or "%", _, _) when left is "CalendarDuration" || right is "CalendarDuration" => CalendarSpanRemedy(op, left, right),
        ("*" or "/" or "%", _, _) when IsCivil(left) || IsCivil(right) => $"{TypeProse.DescribeCapitalised(IsCivil(left) ? left : right)} is a position rather than a quantity, and a position does not scale. Scale a `Duration` by a whole count instead",
        ("+" or "-", _, _) when IsCivil(left) || IsCivil(right) => CivilShiftRemedy(IsCivil(left) ? left : right, IsCivil(left) ? right : left),
        ("*", "Duration", _) or ("*", _, "Duration") => "A window scales by a whole count — write `Duration * Integer`, or `Integer * Duration`",
        ("*" or "/" or "%", "Instant", _) or ("*" or "/" or "%", _, "Instant") => "An instant is a point on the timeline and it does not scale. Subtract two instants for the window between them",
        ("/" or "%", _, _) => "Dividing a window needs a rounding rule this language does not define. Multiply a window by a whole count instead",
        ("<" or "<=" or ">" or ">=", _, _) => TemporalComparisonRemedy(left, right),
        _ => "The defined operations are `Instant + Duration`, `Instant - Duration`, `Duration + Duration`, `Duration - Duration`, `Instant - Instant` and `Duration * Integer`",
    };

    private static string CalendarSpanRemedy(string op, string left, string right)
    {
        var other = string.Equals(left, "CalendarDuration", StringComparison.Ordinal) ? right : left;
        if (string.Equals(other, "Time", StringComparison.Ordinal))
            return "A `Time` is a clock reading with no calendar, so a `CalendarDuration` does not shift it. A `Date` and a `LocalDateTime` carry the calendar a span moves";
        if (op is "*" or "/" or "%")
            return "A calendar span does not scale, because a month is not a fixed number of days. State the span you mean with `CalendarDuration.Months(n)`, or with `CalendarDuration.Of(years, months, days)`";
        if (string.Equals(other, "CalendarDuration", StringComparison.Ordinal))
            return "Two calendar spans do not combine: one month and thirty days agree on no date. State the span you mean with `CalendarDuration.Of(years, months, days)`";
        return $"A `CalendarDuration` is a span of calendar months and days, and {TypeProse.Describe(other)} is not something it combines with. A span shifts a calendar label, through `a.plus(span)` or `a.plusClamping(span)`";
    }

    private static string CivilShiftRemedy(string civil, string other)
    {
        if (string.Equals(other, "Duration", StringComparison.Ordinal))
        {
            return civil switch
            {
                "LocalDateTime" => "A `LocalDateTime` is not on the timeline, so an exact window does not shift it. Convert the label with `.at(zone)` — or `.atEarlier(zone)` / `.atLater(zone)` — and add the `Duration` to that `Instant`. Month and day arithmetic is `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`",
                "Date" => "A `Date` is not on the timeline, so an exact window does not shift it. Add the `Duration` to an `Instant` instead — this language defines no conversion up from a `Date`. Month and day arithmetic is `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`",
                _ => $"{TypeProse.DescribeCapitalised(civil)} is not on the timeline, so an exact window does not shift it. Add the `Duration` to an `Instant` instead — this language defines no conversion up from a `{civil}`",
            };
        }
        if (IsCivil(other) || string.Equals(other, "Instant", StringComparison.Ordinal))
            return $"{TypeProse.DescribeCapitalised(civil)} and {TypeProse.Describe(other)} are positions rather than quantities, and this language defines no arithmetic over two of them. Subtract two `Instant` values for the window between two points on the timeline";
        if (ConversionLattice.IsNumeric(other))
        {
            return string.Equals(civil, "Date", StringComparison.Ordinal)
                ? "A `Date` does not shift by a bare number — \"31 January plus one month\" has no day count. Count days between two `Date` values with `a.daysUntil(b)`; shifting one is `a.plus(span)` or `a.plusClamping(span)` over a `CalendarDuration`"
                : $"{TypeProse.DescribeCapitalised(civil)} does not shift by a bare number, and this language defines no operation over the two";
        }
        return $"{TypeProse.DescribeCapitalised(civil)} is a calendar label and {TypeProse.Describe(other)} is not a quantity it shifts by. This language defines no operation over the two";
    }

    private static string TemporalComparisonRemedy(string left, string right)
    {
        var leftTemporal = ExpressionTypes.IsTemporalBase(left);
        if (leftTemporal && ExpressionTypes.IsTemporalBase(right))
            return $"{TypeProse.DescribeCapitalised(left)} and {TypeProse.Describe(right)} are not on one scale. Compare two `{left}` values, or two `{right}` values";
        var (temporal, other) = leftTemporal ? (left, right) : (right, left);
        return $"{TypeProse.DescribeCapitalised(temporal)} and {TypeProse.Describe(other)} are not on one scale. Compare two `{temporal}` values";
    }

    // Orderability
    private static Diagnostic? RelationRefusal(BinaryExpr comparison, Func<AstNode, BoundType?> typeOf, ModuleAnalysis analysis)
    {
        if (OptionOrdering.Judge(comparison.Left, comparison.Right, typeOf, analysis) is { } judgement)
        {
            return judgement.Reason is { } reason
                ? SpanDiag(DiagnosticCodes.NonScalarRelationalOperand,
                    $"`{comparison.Operator}` orders two `Option` values only when they hold one payload type that orders. {TypeProse.Capitalised(judgement.Left)} and {judgement.Right} do not: {reason}.",
                    comparison)
                : null;
        }
        var left = typeOf(comparison.Left);
        var right = typeOf(comparison.Right);
        if (left is null || right is null) return null;
        if (IsScalar(left, analysis) && IsScalar(right, analysis)) return null;
        return SpanDiag(DiagnosticCodes.NonScalarRelationalOperand,
            $"`{comparison.Operator}` requires scalar operands. {TypeProse.Capitalised(MapEntry.Spell(left))} and {MapEntry.Spell(right)} are not a scalar pair.",
            comparison);
    }

    private static void CheckMapTypes(
        ModuleDecl module, ModuleAnalysis analysis, VariantDomains.InjectionScope injectionScope, List<Diagnostic> diagnostics)
    {
        foreach (var type in DeclaredTypes(module, injectionScope))
            foreach (var nested in SelfAndArguments(type))
                Check(nested);
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
            foreach (var site in BoundSites.Collect(root, analysis, static node => node is ConstructExpr))
                foreach (var nested in SelfAndArguments(((ConstructExpr)site.Node).Type))
                    Check(nested);

        void Check(TypeRef nested)
        {
            if (nested.Name != "Map" || nested.TypeArgs.Count != 2) return;
            var key = analysis.BindType(nested.TypeArgs[0]);
            if (key is null) return;
            var result = Orderability.Of(key, analysis);
            if (result.IsOrderable) return;
            diagnostics.Add(SpanDiag(DiagnosticCodes.UnorderableKey,
                $"Map key `{nested.TypeArgs[0].Format()}` is not orderable: {result.Reason}.", nested.TypeArgs[0]));
        }
    }

    private static void CheckSorts(ModuleDecl module, ModuleAnalysis analysis, List<Diagnostic> diagnostics)
    {
        foreach (var root in ExpressionRootEnumerator.EmittedRoots(module, analysis.BuiltOver))
        foreach (var site in BoundSites.CollectMemberOperations(root, analysis, static node => node is CallExpr))
        {
            var attempt = IntrinsicOperations.Resolve(site, analysis);
            if (attempt?.Member.MemberName is not ("sort" or "min" or "max") || attempt.Arguments.Count != 1
                || attempt.Arguments[0] is not LambdaExpr selector
                || attempt.ResolvedCollectionReceiver?.Element is not { } element
                || ExpressionTypes.CollectionLambdaResult(selector, element, site, analysis) is not { } key)
                continue;
            var result = Orderability.Of(key, analysis);
            if (result.IsOrderable) continue;
            var label = attempt.Member.MemberName == "sort" ? "sort key" : $"`{attempt.Member.MemberName}` key";
            diagnostics.Add(SpanDiag(DiagnosticCodes.UnorderableKey,
                MapEntry.Describe(key) is { } entry
                    ? $"The {label} is {entry}, and {result.Reason}."
                    : attempt.Member.MemberName == "sort"
                        ? $"Sort key `{key.Type.Format()}` is not orderable: {result.Reason}."
                        : $"{label} `{key.Type.Format()}` is not orderable: {result.Reason}.",
                selector));
        }
    }

    private static bool IsScalar(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
        && !ExpressionTypes.IsAggregateBuiltIn(type, analysis)
        && builtIn.Name != "ExternFault";

    private static Diagnostic SpanDiag(string code, string message, AstNode node) =>
        new(code, message, DiagnosticSeverity.Error, node.Location)
        {
            Length = node.End is { } end && end.Line == node.Location.Line
                ? Math.Max(1, end.Column - node.Location.Column) : 1,
        };

    private static IEnumerable<TypeRef> SelfAndArguments(TypeRef type)
    {
        yield return type;
        foreach (var argument in type.TypeArgs)
            foreach (var nested in SelfAndArguments(argument))
                yield return nested;
    }

    private static IEnumerable<TypeRef> DeclaredTypes(ModuleDecl module, VariantDomains.InjectionScope injectionScope)
    {
        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case TypeAliasDecl alias:
                    yield return alias.BaseType;
                    break;
                case ShapeDecl shape:
                    foreach (var type in ShapeTypes(shape.Fields, shape.TraitImpls, shape.Transitions)) yield return type;
                    break;
                case EntityDecl entity:
                    foreach (var type in ShapeTypes(entity.Fields, entity.TraitImpls, entity.Transitions)) yield return type;
                    break;
                case UnionDecl union:
                    foreach (var field in VariantDomains.DomainOf(module.Name, union, injectionScope)!.EffectiveVariants.SelectMany(v => v.Fields))
                        yield return field.Type;
                    foreach (var type in ShapeTypes([], [], union.Transitions)) yield return type;
                    break;
                case ErrorDecl error:
                    foreach (var field in VariantDomains.DomainOf(module.Name, error, injectionScope)!.EffectiveVariants.SelectMany(v => v.Fields))
                        yield return field.Type;
                    break;
                case TraitDecl trait:
                    foreach (var field in trait.Fields) yield return field.Type;
                    break;
                case TagDecl tag:
                    foreach (var field in tag.Fields) yield return field.Type;
                    break;
                case FunctionDecl function:
                    foreach (var parameter in function.Params) yield return parameter.Type;
                    yield return function.ReturnType;
                    if (function.Rejects is not null) yield return function.Rejects;
                    foreach (var binding in function.ForallBlocks.SelectMany(b => b.Bindings))
                        if (binding.Type is not null) yield return binding.Type;
                    break;
            }
        }
    }

    private static IEnumerable<TypeRef> ShapeTypes(IReadOnlyList<FieldDecl> fields, IReadOnlyList<TypeRef> traits, TransitionsBlock? transitions)
    {
        foreach (var field in fields) yield return field.Type;
        foreach (var trait in traits) yield return trait;
        if (transitions is null) yield break;
        foreach (var parameter in transitions.Entries.SelectMany(entry => entry.Params))
            yield return parameter.Type;
    }
}
